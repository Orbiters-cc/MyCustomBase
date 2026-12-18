using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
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

    private AnimatorController Controller(AnimationClip clip, string name, params string[] parameters)
    {
        var controller = Own(new AnimatorController { name = name });
        controller.AddLayer("Base");
        foreach (string parameter in parameters) controller.AddParameter(parameter, AnimatorControllerParameterType.Float);
        controller.layers[0].stateMachine.AddState("State").motion = clip;
        return controller;
    }

    // A controller whose Direct blend tree moves one shape on <paramref name="path"/> per parameter, read from it: how
    // face tracking templates (and what reacts to them) move the face.
    private AnimatorController Reading(string name, string path, params (string parameter, string shape)[] moves)
    {
        var controller = Own(new AnimatorController { name = name });
        controller.AddLayer("Base");
        var tree = Own(new BlendTree { name = "Face", blendType = BlendTreeType.Direct });
        foreach (var (parameter, shape) in moves)
        {
            if (!controller.parameters.Any(p => p.name == parameter)) controller.AddParameter(parameter, AnimatorControllerParameterType.Float);
            tree.AddChild(Clip(path, shape));
            var children = tree.children;
            children[children.Length - 1].directBlendParameter = parameter;
            tree.children = children;
        }
        controller.layers[0].stateMachine.AddState("Face").motion = tree;
        return controller;
    }

    private VRCExpressionParameters Parameters(params string[] names)
    {
        var asset = Own(ScriptableObject.CreateInstance<VRCExpressionParameters>());
        asset.parameters = names.Select(n => new VRCExpressionParameters.Parameter { name = n, valueType = VRCExpressionParameters.ValueType.Float }).ToArray();
        return asset;
    }

    // What brings face tracking: a VRCFury Full Controller declaring the tracked values (global, as templates keep them)
    // and merging a controller that reads them.
    private static void Bring(GameObject host, VRCExpressionParameters parameters, AnimatorController controller)
    {
        var api = Orbiters.Toolkit.Editor.VRChat.VrcFury.Find("com.vrcfury.api.FuryComponents");
        if (!Orbiters.Toolkit.Editor.VRChat.VrcFury.Installed || api == null) Assert.Ignore("VRCFury is not installed.");
        var full = api.GetMethod("CreateFullController").Invoke(null, new object[] { host });
        full.GetType().GetMethod("AddController").Invoke(full, new object[] { controller, VRCAvatarDescriptor.AnimLayerType.FX });
        full.GetType().GetMethod("AddParams").Invoke(full, new object[] { parameters });
        full.GetType().GetMethod("AddGlobalParam").Invoke(full, new object[] { "*" });
    }

    // The avatar's own FX moves "Smile"; a face tracking template (a VRCFury Full Controller on its own object, declaring
    // the tracked values its controller reads) moves JawOpen, MouthClosed, MouthPucker and TongueOut; the descriptor blinks
    // with "Blink".
    private (GameObject root, SkinnedMeshRenderer body) Avatar()
    {
        var root = Own(new GameObject("Rexouium 1.7"));
        var body = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
        body.transform.SetParent(root.transform);
        body.sharedMesh = Mesh("JawOpen", "MouthClosed", "MouthPucker", "TongueOut", "Smile", "Blink", "Unused");
        var descriptor = root.AddComponent<VRCAvatarDescriptor>();
        descriptor.baseAnimationLayers = new[]
        {
            new VRCAvatarDescriptor.CustomAnimLayer { type = VRCAvatarDescriptor.AnimLayerType.FX, isDefault = false, animatorController = Controller(Clip("Body", "Smile"), "FX") },
        };
        descriptor.customizeAnimationLayers = true;
        descriptor.enableEyeLook = true;
        var eyes = descriptor.customEyeLookSettings;
        eyes.eyelidType = VRCAvatarDescriptor.EyelidType.Blendshapes; eyes.eyelidsSkinnedMesh = body; eyes.eyelidsBlendshapes = new[] { 5, -1, -1 };
        descriptor.customEyeLookSettings = eyes;
        var template = new GameObject("Face Tracking template");
        template.transform.SetParent(root.transform);
        Bring(template, Parameters("FT/v2/JawOpen", "FT/v2/MouthClosed", "FT/v2/MouthPucker", "FT/v2/TongueOut", "LipTrackingActive"),
            Reading("FX - Face Tracking", "Body", ("FT/v2/JawOpen", "JawOpen"), ("FT/v2/MouthClosed", "MouthClosed"), ("FT/v2/MouthPucker", "MouthPucker"), ("FT/v2/TongueOut", "TongueOut")));
        return (root, body);
    }

    [Test] public void FaceTrackingShapesTheVersionsBodyLacksAreNamed()
    {
        var (root, body) = Avatar();
        var before = DrivenBlendShapes.Capture(root.transform);
        var driven = before.Single();
        Assert.That(driven.Shapes, Is.EquivalentTo(new[] { "JawOpen", "MouthClosed", "MouthPucker", "TongueOut", "Smile", "Blink" }), "Unused is moved by nothing");
        Assert.That(driven.FaceTracking, Is.EquivalentTo(new[] { "JawOpen", "MouthClosed", "MouthPucker", "TongueOut" }));

        // The version's body: Rexouium 1.6's face shapes, its own smile and blink.
        body.sharedMesh = Mesh("LipTrack_JawOpen", "Smile", "Blink");
        var lost = DrivenBlendShapes.Missing(root.transform, before).Single();
        Assert.That(lost.FaceTracking, Is.EqualTo(new[] { "JawOpen", "MouthClosed", "MouthPucker", "TongueOut" }));
        Assert.That(lost.Shapes, Is.EqualTo(new[] { "JawOpen", "MouthClosed", "MouthPucker", "TongueOut" }));
        Assert.That(DrivenBlendShapes.Notes(new[] { lost }, "Ultirex V5"), Is.Empty, "face tracking is said by its own card, from the verdict My Avatar shows");
        var fit = Orbiters.Toolkit.Editor.VRChat.FaceTrackingFit.Of(root.transform);
        Assert.That(fit.Setup.name, Is.EqualTo("Face Tracking template"), "the object holding it, as the person sees it");
        Assert.That((fit.MissingShapes, fit.Shapes, fit.ForAnotherBody), Is.EqualTo((4, 4, true)));
    }

    [Test] public void OtherMovedShapesAreNamedApartAndAKeptMeshSaysNothing()
    {
        var (root, body) = Avatar();
        var before = DrivenBlendShapes.Capture(root.transform);
        Assert.That(DrivenBlendShapes.Missing(root.transform, before), Is.Empty, "the same mesh: nothing replaced");

        body.sharedMesh = Mesh("JawOpen", "MouthClosed", "MouthPucker", "TongueOut");
        var lost = DrivenBlendShapes.Missing(root.transform, before).Single();
        Assert.That(lost.FaceTracking, Is.Empty);
        Assert.That(lost.Shapes, Is.EqualTo(new[] { "Blink", "Smile" }), "the descriptor's eyelid and the FX's smile");
        var note = DrivenBlendShapes.Notes(new[] { lost }, null).Single();
        Assert.That(note.message, Is.EqualTo("A few of your own animations move shapes this version's body doesn't have, so they no longer change “Body”: " +
                                                  "FX, Lip sync and blinking."), "said by what moves them");
        Assert.That(note.details, Is.EqualTo("Shapes not on this version's body: FX (Smile); Lip sync and blinking (Blink)."), "the shapes in the details");
    }

    // A version switch removes the previous version's logic before it installs: what only that logic moved is not lost.
    [Test] public void ShapesOnlyTheRemovedLogicMovedAreNotReported()
    {
        var (root, body) = Avatar();
        var logic = new GameObject("mcb logic"); logic.transform.SetParent(root.transform);
        logic.AddComponent<Animator>().runtimeAnimatorController = Controller(Clip("Body", "Unused"), "mcb logic");
        var before = DrivenBlendShapes.Capture(root.transform);
        Assert.That(before.Single().Shapes, Does.Contain("Unused"));
        Object.DestroyImmediate(logic);
        body.sharedMesh = Mesh("JawOpen", "MouthClosed", "MouthPucker", "TongueOut", "Smile", "Blink");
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

    // Face tracking left out of uploads (My Avatar's replace tags the old one EditorOnly) moves nothing: no warning.
    [Test] public void FaceTrackingLeftOutOfUploadsIsNotReported()
    {
        var (root, body) = Avatar();
        var before = DrivenBlendShapes.Capture(root.transform);
        body.sharedMesh = Mesh("LipTrack_JawOpen", "Smile", "Blink");
        Assert.That(DrivenBlendShapes.Missing(root.transform, before).Single().FaceTracking, Is.Not.Empty);
        root.transform.Find("Face Tracking template").gameObject.tag = "EditorOnly";
        Assert.That(DrivenBlendShapes.Missing(root.transform, before), Is.Empty);
    }

    // Another avatar under this one (its own descriptor) is its own: its face tracking and its meshes are not this avatar's.
    [Test] public void AnAvatarUnderTheAvatarIsNotPartOfIt()
    {
        var (root, body) = Avatar();
        var template = root.transform.Find("Face Tracking template");
        var inner = new GameObject("Inner avatar"); inner.transform.SetParent(root.transform);
        inner.AddComponent<VRCAvatarDescriptor>();
        template.SetParent(inner.transform);
        var innerBody = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
        innerBody.transform.SetParent(inner.transform);
        innerBody.sharedMesh = Mesh("JawOpen", "Smile");
        var before = DrivenBlendShapes.Capture(root.transform);
        Assert.That(before.Single().FaceTracking, Is.Empty, "the inner avatar's face tracking is not this one's");
        body.sharedMesh = Mesh("Smile", "Blink");
        Assert.That(DrivenBlendShapes.Missing(root.transform, before), Is.Empty);
    }

    // The descriptor's shapes the install pointed at the version's own (Viseme_AA → AA_V_AA) still move: not reported.
    [Test] public void DescriptorShapesTheInstallRemappedAreNotReported()
    {
        var (root, body) = Avatar();
        var descriptor = root.GetComponent<VRCAvatarDescriptor>();
        body.sharedMesh = Mesh("JawOpen", "MouthClosed", "Smile", "Blink", "Viseme_AA");
        descriptor.lipSync = VRCAvatarDescriptor.LipSyncStyle.VisemeBlendShape;
        descriptor.VisemeSkinnedMesh = body;
        descriptor.VisemeBlendShapes = new string[15];
        descriptor.VisemeBlendShapes[10] = "Viseme_AA";
        var owner = root.AddComponent<MyCustomBase>();
        var before = DrivenBlendShapes.Capture(root.transform);
        Assert.That(before.Single().Descriptor, Does.Contain("Viseme_AA"));
        DescriptorFaceShapes.Assign(body, Mesh("JawOpen", "MouthClosed", "Smile", "Blink", "AA_V_AA"));
        Assert.That(descriptor.VisemeBlendShapes[10], Is.EqualTo("AA_V_AA"));
        Assert.That(DrivenBlendShapes.Missing(root.transform, before), Is.Empty);
    }

    // Lip sync by the jaw bone doesn't use the viseme names left in the descriptor: a version without them loses nothing.
    [Test] public void VisemeNamesLipSyncDoesNotUseAreNotReported()
    {
        var (root, body) = Avatar();
        var descriptor = root.GetComponent<VRCAvatarDescriptor>();
        body.sharedMesh = Mesh("JawOpen", "MouthClosed", "MouthPucker", "TongueOut", "Smile", "Blink", "Viseme_AA");
        descriptor.lipSync = VRCAvatarDescriptor.LipSyncStyle.JawFlapBone;
        descriptor.VisemeSkinnedMesh = body;
        descriptor.VisemeBlendShapes = new string[15];
        descriptor.VisemeBlendShapes[10] = "Viseme_AA";
        var before = DrivenBlendShapes.Capture(root.transform);
        Assert.That(before.Single().Descriptor, Does.Not.Contain("Viseme_AA"));
        DescriptorFaceShapes.Assign(body, Mesh("JawOpen", "MouthClosed", "MouthPucker", "TongueOut", "Smile", "Blink"));
        Assert.That(descriptor.VisemeBlendShapes[10], Is.EqualTo("Viseme_AA"), "left exactly as it was");
        Assert.That(DrivenBlendShapes.Missing(root.transform, before), Is.Empty);
    }

    // Rexouium's cheek squish follows face tracking but moves two shapes of its own: one of the avatar's animations, not its face tracking.
    [Test] public void AControllerThatOnlyReactsToFaceTrackingIsAnAnimation()
    {
        var (root, body) = Avatar();
        var cheeks = new GameObject("VRCFury"); cheeks.transform.SetParent(root.transform);
        cheeks.AddComponent<Animator>().runtimeAnimatorController = Controller(Clip("Body", "Int_Cheek_L", "Int_Cheek_R"), "FX_Cheek_Interactions", "OSCm/Proxy/FT/v2/CheekPuffSuckLeft");
        body.sharedMesh = Mesh("JawOpen", "MouthClosed", "MouthPucker", "TongueOut", "Smile", "Blink", "Int_Cheek_L", "Int_Cheek_R");
        var before = DrivenBlendShapes.Capture(root.transform);
        Assert.That(before.Single().FaceTracking, Has.No.Member("Int_Cheek_L"));
        body.sharedMesh = Mesh("JawOpen", "MouthClosed", "MouthPucker", "TongueOut", "Smile", "Blink");
        var lost = DrivenBlendShapes.Missing(root.transform, before).Single();
        Assert.That(lost.FaceTracking, Is.Empty);
        Assert.That(DrivenBlendShapes.Notes(new[] { lost }, "Ultirex V5").Single().details, Does.Contain("FX_Cheek_Interactions (Int_Cheek_L, Int_Cheek_R)"));
    }

    // R3-2: a controller that reads whether tracking is on and moves many shapes (Novabeast's FX, Druffle's gestures and idle
    // blinking) brings no face tracking: what it moved goes to the calm note, never the face tracking warning.
    [Test] public void AControllerReadingTrackingStatesIsAnAnimation()
    {
        var (root, body) = Avatar();
        var descriptor = root.GetComponent<VRCAvatarDescriptor>();
        descriptor.customExpressions = true;
        descriptor.expressionParameters = Parameters("EyeTrackingActive", "LipTrackingActive", "GestureLeft");
        descriptor.baseAnimationLayers[0].animatorController = Reading("G_Gestures_FX", "Body", ("EyeTrackingActive", "Smile"), ("EyeTrackingActive", "Blink"),
            ("LipTrackingActive", "JawOpen"), ("LipTrackingActive", "MouthClosed"), ("GestureLeft", "MouthPucker"), ("GestureLeft", "Unused"));
        Object.DestroyImmediate(root.transform.Find("Face Tracking template").gameObject);
        var before = DrivenBlendShapes.Capture(root.transform);
        Assert.That(before.Single().FaceTracking, Is.Empty);
        body.sharedMesh = Mesh("Smile");
        var lost = DrivenBlendShapes.Missing(root.transform, before).Single();
        Assert.That(lost.FaceTracking, Is.Empty);
        var note = DrivenBlendShapes.Notes(new[] { lost }, "Ultirex V5").Single().message;
        Assert.That(note, Does.StartWith("A few of your own animations move shapes Ultirex V5's body doesn't have, so they no longer change “Body”: G_Gestures_FX"));
    }

    // Face tracking merged into the avatar's own FX, its tracked values declared in the avatar's parameters (Ultinova,
    // Rexouium 1.6): a setup, named by the avatar's controller.
    [Test] public void TheAvatarsOwnParametersReadByItsFxAreFaceTracking()
    {
        var (root, body) = Avatar();
        Object.DestroyImmediate(root.transform.Find("Face Tracking template").gameObject);
        var descriptor = root.GetComponent<VRCAvatarDescriptor>();
        descriptor.customExpressions = true;
        descriptor.expressionParameters = Parameters("JawOpenApe", "MouthApeShape", "MouthPout", "TongueRoll", "LipTrackingActive", "Hat");
        descriptor.baseAnimationLayers[0].animatorController = Reading("FX Full Face Tracking", "Body", ("JawOpenApe", "JawOpen"), ("MouthApeShape", "MouthClosed"),
            ("MouthPout", "MouthPucker"), ("TongueRoll", "TongueOut"), ("Hat", "Smile"));
        var before = DrivenBlendShapes.Capture(root.transform);
        Assert.That(before.Single().FaceTracking, Is.SupersetOf(new[] { "JawOpen", "MouthClosed", "MouthPucker", "TongueOut" }), "the controller that brings it");
        body.sharedMesh = Mesh("Smile", "Blink");
        var lost = DrivenBlendShapes.Missing(root.transform, before).Single();
        Assert.That(lost.FaceTracking, Is.EquivalentTo(new[] { "JawOpen", "MouthClosed", "MouthPucker", "TongueOut" }));
    }

    // R4-4: face tracking merged into the avatar's own FX (Ultinova V1, Rexouium 1.6 FT) is told per layer: a toggle's
    // shapes in the same controller are the avatar's own animations, and no face tracking warning comes when only they go.
    [Test] public void InTheAvatarsOwnFxOnlyTheLayersReadingTrackedValuesAreFaceTracking()
    {
        var (root, body) = Avatar();
        Object.DestroyImmediate(root.transform.Find("Face Tracking template").gameObject);
        var descriptor = root.GetComponent<VRCAvatarDescriptor>();
        descriptor.customExpressions = true;
        descriptor.expressionParameters = Parameters("JawOpenApe", "MouthApeShape", "MouthPout", "TongueRoll", "Hat");
        var fx = Reading("Ultinova FX", "Body", ("JawOpenApe", "JawOpen"), ("MouthApeShape", "MouthClosed"), ("MouthPout", "MouthPucker"), ("TongueRoll", "TongueOut"));
        var toggle = new AnimatorControllerLayer { name = "Hat", defaultWeight = 1, stateMachine = Own(new AnimatorStateMachine { name = "Hat" }) };
        fx.AddParameter("Hat", AnimatorControllerParameterType.Bool);
        var on = toggle.stateMachine.AddState("On"); on.motion = Clip("Body", "Smile");
        toggle.stateMachine.AddAnyStateTransition(on).AddCondition(AnimatorConditionMode.If, 0, "Hat");
        fx.AddLayer(toggle);
        descriptor.baseAnimationLayers[0].animatorController = fx;
        var before = DrivenBlendShapes.Capture(root.transform);
        Assert.That(before.Single().FaceTracking, Is.EquivalentTo(new[] { "JawOpen", "MouthClosed", "MouthPucker", "TongueOut" }), "the layer reading tracked values, not the toggle");

        body.sharedMesh = Mesh("JawOpen", "MouthClosed", "MouthPucker", "TongueOut", "Blink");
        var lost = DrivenBlendShapes.Missing(root.transform, before);
        Assert.That(lost.Single().Shapes, Is.EquivalentTo(new[] { "Smile" }));
        Assert.IsEmpty(lost.Single().FaceTracking);
        var notes = DrivenBlendShapes.Notes(lost, "Ultirex V5").ToList();
        StringAssert.StartsWith("A few of your own animations move shapes Ultirex V5's body doesn't have, so they no longer change “Body”: Ultinova FX.", notes.Single().message);
        StringAssert.Contains("Ultinova FX (Smile)", notes.Single().details);

        body.sharedMesh = Mesh("MouthClosed", "MouthPucker", "TongueOut", "Blink");
        lost = DrivenBlendShapes.Missing(root.transform, before);
        Assert.That(lost.Single().FaceTracking, Is.EquivalentTo(new[] { "JawOpen" }), "the toggle's Smile goes to the calm note");
        Assert.AreEqual(1, DrivenBlendShapes.Notes(lost, "Ultirex V5").Count(), "the toggle's note; face tracking has its own card");
    }
}
