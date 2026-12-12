using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;

// Ultirex V5 (made on Rexouium 1.6) installed on a Rexouium 1.7: the 1.7 face tracking template moves Unified Expressions
// shapes (JawOpen, MouthClosed...) the V5 body does not have, so face tracking moved nothing in Play mode, Gesture Manager
// or Build & Test, and nothing said why. The install now names what the version's body lacks.
public class DrivenBlendShapesTests
{
    private readonly List<Object> owned = new List<Object>();
    private T Own<T>(T value) where T : Object { owned.Add(value); return value; }
    [TearDown] public void Cleanup() { foreach (var o in owned.AsEnumerable().Reverse()) if (o != null) Object.DestroyImmediate(o); owned.Clear(); }

    private Mesh Mesh(params string[] shapes)
    {
        var mesh = Own(new Mesh { vertices = new Vector3[3], triangles = new[] { 0, 1, 2 } });
        foreach (string shape in shapes) mesh.AddBlendShapeFrame(shape, 100, new Vector3[3], new Vector3[3], new Vector3[3]);
        return mesh;
    }

    private AnimationClip Clip(string path, params string[] shapes)
    {
        var clip = Own(new AnimationClip());
        foreach (string shape in shapes)
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, typeof(SkinnedMeshRenderer), "blendShape." + shape), AnimationCurve.Constant(0, 1, 100));
        return clip;
    }

    private AnimatorController Controller(AnimationClip clip, params string[] parameters)
    {
        var controller = Own(new AnimatorController());
        controller.AddLayer("Base");
        foreach (string parameter in parameters) controller.AddParameter(parameter, AnimatorControllerParameterType.Float);
        controller.layers[0].stateMachine.AddState("State").motion = clip;
        return controller;
    }

    // The avatar's own FX moves "Smile"; a face tracking template's controller (on its own object, as VRCFury's Full
    // Controller holds it until the build merges it) moves JawOpen and MouthClosed; the descriptor blinks with "Blink".
    private (GameObject root, SkinnedMeshRenderer body) Avatar()
    {
        var root = Own(new GameObject("Rexouium 1.7"));
        var body = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
        body.transform.SetParent(root.transform);
        body.sharedMesh = Mesh("JawOpen", "MouthClosed", "Smile", "Blink", "Unused");
        var descriptor = root.AddComponent<VRCAvatarDescriptor>();
        descriptor.baseAnimationLayers = new[]
        {
            new VRCAvatarDescriptor.CustomAnimLayer { type = VRCAvatarDescriptor.AnimLayerType.FX, isDefault = false, animatorController = Controller(Clip("Body", "Smile")) },
        };
        descriptor.customizeAnimationLayers = true;
        descriptor.enableEyeLook = true;
        var eyes = descriptor.customEyeLookSettings;
        eyes.eyelidType = VRCAvatarDescriptor.EyelidType.Blendshapes; eyes.eyelidsSkinnedMesh = body; eyes.eyelidsBlendshapes = new[] { 3, -1, -1 };
        descriptor.customEyeLookSettings = eyes;
        var template = new GameObject("Face Tracking template");
        template.transform.SetParent(root.transform);
        template.AddComponent<Animator>().runtimeAnimatorController = Controller(Clip("Body", "JawOpen", "MouthClosed"), "FT/v2/JawOpen", "LipTrackingActive");
        return (root, body);
    }

    [Test] public void FaceTrackingShapesTheVersionsBodyLacksAreNamed()
    {
        var (root, body) = Avatar();
        var before = DrivenBlendShapes.Capture(root.transform);
        var driven = before.Single();
        Assert.That(driven.Shapes, Is.EquivalentTo(new[] { "JawOpen", "MouthClosed", "Smile", "Blink" }), "Unused is moved by nothing");
        Assert.That(driven.FaceTracking, Is.EquivalentTo(new[] { "JawOpen", "MouthClosed" }));

        // The version's body: Rexouium 1.6's face shapes, its own smile and blink.
        body.sharedMesh = Mesh("LipTrack_JawOpen", "Smile", "Blink");
        var lost = DrivenBlendShapes.Missing(root.transform, before).Single();
        Assert.That(lost.FaceTracking, Is.EqualTo(new[] { "JawOpen", "MouthClosed" }));
        Assert.That(lost.Shapes, Is.EqualTo(new[] { "JawOpen", "MouthClosed" }));
        var messages = DrivenBlendShapes.Messages(new[] { lost }, "Ultirex V5").ToList();
        Assert.That(messages, Has.Count.EqualTo(1));
        Assert.That(messages[0], Does.StartWith("Face tracking: 2 of the 2 blendshapes your face tracking moves on “Body” are not on Ultirex V5's body (JawOpen, MouthClosed)"));
        Assert.That(messages[0], Does.Contain("set face tracking up again"));
    }

    [Test] public void OtherMovedShapesAreNamedApartAndAKeptMeshSaysNothing()
    {
        var (root, body) = Avatar();
        var before = DrivenBlendShapes.Capture(root.transform);
        Assert.That(DrivenBlendShapes.Missing(root.transform, before), Is.Empty, "the same mesh: nothing replaced");

        body.sharedMesh = Mesh("JawOpen", "MouthClosed");
        var lost = DrivenBlendShapes.Missing(root.transform, before).Single();
        Assert.That(lost.FaceTracking, Is.Empty);
        Assert.That(lost.Shapes, Is.EqualTo(new[] { "Blink", "Smile" }), "the descriptor's eyelid and the FX's smile");
        Assert.That(DrivenBlendShapes.Messages(new[] { lost }, null).Single(),
            Does.StartWith("2 blendshapes your avatar's animations or settings move on “Body” are not on this version's body (Blink, Smile)"));
    }

    // A version switch removes the previous version's logic before it installs: what only that logic moved is not lost.
    [Test] public void ShapesOnlyTheRemovedLogicMovedAreNotReported()
    {
        var (root, body) = Avatar();
        var logic = new GameObject("mcb logic"); logic.transform.SetParent(root.transform);
        logic.AddComponent<Animator>().runtimeAnimatorController = Controller(Clip("Body", "Unused"));
        var before = DrivenBlendShapes.Capture(root.transform);
        Assert.That(before.Single().Shapes, Does.Contain("Unused"));
        Object.DestroyImmediate(logic);
        body.sharedMesh = Mesh("JawOpen", "MouthClosed", "Smile", "Blink");
        Assert.That(DrivenBlendShapes.Missing(root.transform, before), Is.Empty);
    }

    // A component's own clips (VRCFury's toggles, legacy Animation) count, wherever their paths start.
    [Test] public void ClipsAComponentRefersToCountByTheRenderersName()
    {
        var (root, body) = Avatar();
        var prop = new GameObject("Toggle prop"); prop.transform.SetParent(root.transform);
        var animation = prop.AddComponent<Animation>();
        var clip = Clip("Armature/../Body", "Unused"); clip.legacy = true;
        animation.AddClip(clip, "toggle");
        Assert.That(DrivenBlendShapes.Capture(root.transform).Single().Shapes, Does.Contain("Unused"));
    }

    [TestCase("FT/v2/JawOpen", true)]
    [TestCase("v2/EyeLidLeft", true)]
    [TestCase("OSCm/Proxy/FT/v2/MouthClosed", true)]
    [TestCase("LipTrackingActive", true)]
    [TestCase("EyeTrackingActive", true)]
    [TestCase("Go/Locomotion", false)]
    [TestCase("VRCEmote", false)]
    [TestCase("Smile", false)]
    public void FaceTrackingParametersAreRecognised(string name, bool faceTracking) =>
        Assert.That(DrivenBlendShapes.IsFaceTrackingParameter(name), Is.EqualTo(faceTracking));
}
