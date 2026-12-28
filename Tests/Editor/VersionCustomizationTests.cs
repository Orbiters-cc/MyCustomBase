using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Orbiters.Toolkit.Editor.VRChat.BlendShapes;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

public class VersionCustomizationTests
{
    [Test] public void InvalidCustomizationCannotReachSceneMutation()
    {
        var config = new VersionCustomization { modes = null };
        Assert.Throws<ArgumentException>(() => config.Validate());
        config = new VersionCustomization();
        config.twistBones.Add(new TwistBoneConfiguration { bone = "Arm/Elbow", aim = "Arm/Elbow/Wrist", up = "Arm", upDirection = new TwistDirection { x = float.NaN } });
        Assert.Throws<ArgumentException>(() => config.Validate());
        config.twistBones.Clear();
        config.dynamicNormalBlendshapes.Add(new MeshBlendshapeSelection { mesh = "Body" });
        config.dynamicNormalBlendshapes.Add(new MeshBlendshapeSelection { mesh = "Body" });
        Assert.Throws<ArgumentException>(() => config.Validate());
        config = Configuration(); config.modes.options[1].enabledByDefault = true;
        Assert.Throws<ArgumentException>(() => config.Validate(), "An exclusive category needs exactly one default.");
        config = Configuration(); config.modes.options[0].category = "missing";
        Assert.Throws<ArgumentException>(() => config.Validate(), "A mode needs one of the version's categories.");
    }

    [Test] public void CustomMeshBonesAreTrackedAndUndoRestoresOriginalSkeletonAndRenderer()
    {
        var root = Own(new GameObject("Custom skeleton")); var owner = root.AddComponent<MyCustomBase>();
        var arm = Child(root.transform, "Arm");
        var renderer = Child(root.transform, "Body").gameObject.AddComponent<SkinnedMeshRenderer>();
        var original = MakeMesh(); original.bindposes = new[] { Matrix4x4.identity };
        renderer.sharedMesh = original; renderer.bones = new[] { arm };
        var replacement = MakeMesh(); replacement.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };
        var payload = Own(ScriptableObject.CreateInstance<NativeMeshPayloadAsset>());
        payload.bones.Add(new NativeMeshPayloadBone { path = "Arm/Fluff", localPosition = Vector3.up, localRotation = Quaternion.identity, localScale = Vector3.one });
        payload.renderers.Add(new NativeMeshPayloadRenderer { avatarPath = "Body", mesh = replacement, rootBonePath = "Arm", localScale = Vector3.one, bonePaths = new List<string> { "Arm", "Arm/Fluff" } });
        Undo.IncrementCurrentGroup(); int group = Undo.GetCurrentGroup();
        try
        {
            typeof(NativeMeshPayloadService).GetMethod("ApplyPayloadToAvatar", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).Invoke(null, new object[] { root.transform, payload });
            Assert.That(owner.nativeMeshGeneratedBones.Count, Is.EqualTo(1));
            Assert.That(renderer.bones[1], Is.EqualTo(arm.Find("Fluff")));
            Assert.That(arm.Find("Fluff").localPosition, Is.EqualTo(Vector3.up));
            Undo.FlushUndoRecordObjects();
            Undo.RevertAllDownToGroup(group);
            Assert.That(arm.Find("Fluff"), Is.Null);
            Assert.That(renderer.sharedMesh, Is.SameAs(original));
            Assert.That(renderer.bones, Is.EqualTo(new[] { arm }));
            Assert.That(owner.nativeMeshGeneratedBones, Is.Empty);
        }
        finally { Undo.RevertAllDownToGroup(group); }
    }

    private readonly List<Object> owned = new List<Object>();

    // Rexouium 1.7 hangs the ears on "HeadGRP" (a child of the head its face tracking moves); a version made on 1.6 has them
    // on the head.
    [Test] public void ABoneOnAHolderTheVersionDoesNotKnowStaysThereWithTheVersionsPose()
    {
        var avatar = Own(new GameObject("Avatar")); var owner = avatar.AddComponent<MyCustomBase>();
        var head = Child(avatar.transform, "Head");
        var holder = Child(head, "HeadGRP"); holder.localPosition = new Vector3(0, .1f, 0); holder.localRotation = Quaternion.Euler(20, 0, 0); holder.localScale = Vector3.one * 2;
        var ear = Child(holder, "Ear"); var neck = Child(head, "Neck"); var extra = Child(neck, "Extra");
        var body = Child(avatar.transform, "Body").gameObject.AddComponent<SkinnedMeshRenderer>(); body.bones = new[] { head, holder, ear, neck, extra };
        var mesh = Own(new Mesh { vertices = new Vector3[3], triangles = new[] { 0, 1, 2 }, bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity } });
        var payload = Own(ScriptableObject.CreateInstance<NativeMeshPayloadAsset>());
        payload.renderers.Add(new NativeMeshPayloadRenderer { avatarPath = "Body", mesh = mesh, bonePaths = new List<string> { "Head/Ear", "Head/Extra" } });
        var pose = Quaternion.Euler(0, 0, 40); var place = new Vector3(.1f, .3f, 0);
        payload.bones.Add(new NativeMeshPayloadBone { path = "Head", localRotation = Quaternion.identity, localScale = Vector3.one });
        payload.bones.Add(new NativeMeshPayloadBone { path = "Head/Ear", localPosition = place, localRotation = pose, localScale = Vector3.one });
        payload.bones.Add(new NativeMeshPayloadBone { path = "Head/Neck", localRotation = Quaternion.identity, localScale = Vector3.one });
        payload.bones.Add(new NativeMeshPayloadBone { path = "Head/Extra", localRotation = Quaternion.identity, localScale = Vector3.one });
        Undo.IncrementCurrentGroup(); int group = Undo.GetCurrentGroup();
        try
        {
            NativeMeshPayloadService.ApplyPayloadToAvatar(avatar.transform, payload);
            Assert.That(ear.parent, Is.EqualTo(holder), "the avatar's own holder keeps the bone");
            Assert.That(Vector3.Distance(head.InverseTransformPoint(ear.position), place), Is.LessThan(1e-5f), "where the version has it on the head");
            Assert.That(Quaternion.Angle(Quaternion.Inverse(head.rotation) * ear.rotation, pose), Is.LessThan(.01f));
            Assert.That(ear.lossyScale.x, Is.EqualTo(1).Within(1e-5f));
            Assert.That(extra.parent, Is.EqualTo(head), "a bone under another of the version's bones goes where the version has it");
            Assert.That(owner.nativeMeshOriginalParents.Select(p => p.target), Is.EqualTo(new[] { extra }));
        }
        finally { Undo.RevertAllDownToGroup(group); }
    }

    // The avatar a version made for "Head/Ear/Tip" (with a tuft under the ear) is on: the ear on "HeadGRP", its tip on "TipGRP".
    private GameObject HeldAvatar(out Transform head, out Transform ear, out Transform tip, bool uneven = false)
    {
        var avatar = Own(new GameObject("Held avatar")); var owner = avatar.AddComponent<MyCustomBase>(); owner.appliedCustomBaseAssetId = 42;
        head = Child(avatar.transform, "Head");
        var holder = Child(head, "HeadGRP"); holder.localPosition = new Vector3(.01f, .1f, .02f); holder.localRotation = Quaternion.Euler(20, 35, -15); holder.localScale = uneven ? new Vector3(2, 1, 1) : Vector3.one * 2;
        // Turned by a right angle, uneven scales are on other axes of the ear, which a transform can still say exactly.
        if (uneven) holder.localRotation = Quaternion.Euler(0, 0, 90);
        ear = Child(holder, "Ear"); ear.localPosition = new Vector3(.1f, .05f, .02f); ear.localRotation = Quaternion.Euler(5, 10, 15);
        Child(ear, "Tuft");
        var tipHolder = Child(ear, "TipGRP"); tipHolder.localPosition = Vector3.up * .05f; tipHolder.localRotation = Quaternion.Euler(0, 90, 0);
        tip = Child(tipHolder, "Tip"); tip.localPosition = Vector3.up * .1f;
        var payload = ScriptableObject.CreateInstance<NativeMeshPayloadAsset>();
        var mesh = new Mesh { name = "Body", vertices = new Vector3[3], triangles = new[] { 0, 1, 2 }, bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity } };
        payload.renderers.Add(new NativeMeshPayloadRenderer { avatarPath = "Body", mesh = mesh, bonePaths = new List<string> { "Head/Ear", "Head/Ear/Tip" } });
        string path = "Assets/MCB Held Test " + Guid.NewGuid().ToString("N") + ".asset"; clips.Add(path);
        AssetDatabase.CreateAsset(payload, path); AssetDatabase.AddObjectToAsset(mesh, payload); AssetDatabase.SaveAssetIfDirty(payload);
        var body = Child(avatar.transform, "Body").gameObject.AddComponent<SkinnedMeshRenderer>(); body.sharedMesh = mesh; body.bones = new[] { ear, tip };
        return avatar;
    }

    // Read only where a bone is below the version's parent of it: what the version means, whatever holds it.
    private static void SamePlace(Transform parent, Transform bone, Transform expectedParent, Transform expected, string when)
    {
        Assert.That(Vector3.Distance(parent.InverseTransformPoint(bone.position), expectedParent.InverseTransformPoint(expected.position)), Is.LessThan(2e-5f), when + ": place");
        Assert.That(Quaternion.Angle(Quaternion.Inverse(parent.rotation) * bone.rotation, Quaternion.Inverse(expectedParent.rotation) * expected.rotation), Is.LessThan(.1f), when + ": turn");
    }

    [Test] public void TheVersionsPathsAreFoundOnTheAvatarsHoldersTheDeepestFirst()
    {
        var avatar = HeldAvatar(out _, out var ear, out var tip);
        var held = NativeMeshPayloadService.HeldBones(avatar.transform);
        Assert.That(held.Select(h => h.Bone), Is.EqualTo(new[] { tip, ear }));
        Assert.That(held.Select(h => h.Path), Is.EqualTo(new[] { "Head/HeadGRP/Ear/TipGRP/Tip", "Head/HeadGRP/Ear" }));
        Assert.That(NativeMeshPayloadService.OnAvatar(held, "Head/Ear/Tip/End"), Is.EqualTo("Head/HeadGRP/Ear/TipGRP/Tip/End"));
        Assert.That(NativeMeshPayloadService.OnAvatar(held, "Head/Ear/Tuft"), Is.EqualTo("Head/HeadGRP/Ear/Tuft"));
        Assert.That(NativeMeshPayloadService.OnAvatar(held, "Head/Earring"), Is.EqualTo("Head/Earring"));
    }

    [Test] public void TheVersionsAnimationsOfAHeldBoneKeepTheirPlaceTurnAndSize([Values] bool eulers)
    {
        var avatar = HeldAvatar(out var head, out var ear, out var tip);
        var version = Own(new GameObject("Version")); var versionHead = Child(version.transform, "Head"); var versionEar = Child(versionHead, "Ear"); var versionTip = Child(versionEar, "Tip");
        // At rest, both have the bones at the same place.
        void Rest()
        {
            versionEar.localPosition = head.InverseTransformPoint(ear.position); versionEar.localRotation = Quaternion.Inverse(head.rotation) * ear.rotation; versionEar.localScale = Vector3.one * 2;
            versionTip.localPosition = ear.InverseTransformPoint(tip.position); versionTip.localRotation = Quaternion.Inverse(ear.rotation) * tip.rotation;
        }
        Rest();
        var clip = Own(new AnimationClip { name = "Ears" });
        void Key(string bone, string property, params float[] values) => AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(bone, typeof(Transform), property),
            new AnimationCurve(values.Select((v, i) => new Keyframe(i * .5f, v)).ToArray()));
        // One axis only: Unity plays the others at 0.
        Key("Head/Ear", "m_LocalPosition.y", .1f, .4f, .2f);
        foreach (string axis in new[] { "x", "y", "z" }) Key("Head/Ear", "m_LocalScale." + axis, 2, 3, 2);
        if (eulers) { Key("Head/Ear", "localEulerAnglesRaw.x", 0, 40, 10); Key("Head/Ear", "localEulerAnglesRaw.y", 0, -20, 0); Key("Head/Ear", "localEulerAnglesRaw.z", 0, 5, 30); }
        else for (int c = 0; c < 4; c++) Key("Head/Ear", "m_LocalRotation." + "xyzw"[c], Quaternion.identity[c], Quaternion.Euler(40, -20, 5)[c], Quaternion.Euler(10, 0, 30)[c]);
        Key("Head/Ear/Tip", "m_LocalPosition.z", 0, .1f, -.1f);
        // The version's: one of its assets.
        string path = "Assets/MCB Held Clip " + Guid.NewGuid().ToString("N") + ".anim"; clips.Add(path); owned.Remove(clip); AssetDatabase.CreateAsset(clip, path);

        var held = NativeMeshPayloadService.HeldBones(avatar.transform);
        var curves = held.Select(h => new VersionUnitsBuild.HeldCurves(h)).ToList();
        var controller = Own(new UnityEditor.Animations.AnimatorController { name = "Ears" });
        controller.AddLayer("Base"); controller.layers[0].stateMachine.AddState("Ears").motion = clip;
        var animator = avatar.AddComponent<Animator>(); animator.runtimeAnimatorController = controller;
        var swap = new VersionUnitsBuild.Swap(avatar.transform, curves);
        var converted = Own((AnimationClip)swap.SwapOf(clip));
        Assert.That(converted, Is.Not.SameAs(clip));
        // The paths, as VRCFury rewrites them on the build.
        foreach (var binding in AnimationUtility.GetCurveBindings(converted))
        {
            var there = binding; there.path = NativeMeshPayloadService.OnAvatar(held, binding.path);
            var curve = AnimationUtility.GetEditorCurve(converted, binding);
            AnimationUtility.SetEditorCurve(converted, binding, null); AnimationUtility.SetEditorCurve(converted, there, curve);
        }
        for (float t = 0; t <= 1f; t += .125f)
        {
            clip.SampleAnimation(version, t); converted.SampleAnimation(avatar, t);
            SamePlace(head, ear, versionHead, versionEar, "ear at " + t); SamePlace(ear, tip, versionEar, versionTip, "tip at " + t);
            Assert.That(ear.lossyScale.x, Is.EqualTo(versionEar.lossyScale.x).Within(1e-4f), "size at " + t);
        }
        // One that only plays what no holder changes stays the version's own asset.
        var still = new AnimationClip { name = "Blink" };
        AnimationUtility.SetEditorCurve(still, EditorCurveBinding.FloatCurve("Body", typeof(SkinnedMeshRenderer), "blendShape.blink"), AnimationCurve.Constant(0, 1, 1));
        path = "Assets/MCB Held Clip " + Guid.NewGuid().ToString("N") + ".anim"; clips.Add(path); AssetDatabase.CreateAsset(still, path);
        Assert.That(swap.SwapOf(still), Is.SameAs(still));
    }

    private AnimationClip HeldClip(string name, params (string path, string property, AnimationCurve curve)[] curves)
    {
        var clip = new AnimationClip { name = name };
        foreach (var (path, property, curve) in curves) AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, typeof(Transform), property), curve);
        string asset = "Assets/MCB Held Clip " + Guid.NewGuid().ToString("N") + ".anim"; clips.Add(asset); AssetDatabase.CreateAsset(clip, asset);
        return clip;
    }

    // The clip converted for the avatar, at the paths VRCFury gives it on the build.
    private AnimationClip OnAvatar(GameObject avatar, AnimationClip clip)
    {
        var held = NativeMeshPayloadService.HeldBones(avatar.transform);
        var converted = Own((AnimationClip)new VersionUnitsBuild.Swap(avatar.transform, held.Select(h => new VersionUnitsBuild.HeldCurves(h)).ToList()).SwapOf(clip));
        Assert.That(converted, Is.Not.SameAs(clip));
        foreach (var binding in AnimationUtility.GetCurveBindings(converted))
        {
            var there = binding; there.path = NativeMeshPayloadService.OnAvatar(held, binding.path); var curve = AnimationUtility.GetEditorCurve(converted, binding);
            AnimationUtility.SetEditorCurve(converted, binding, null); AnimationUtility.SetEditorCurve(converted, there, curve);
        }
        return converted;
    }

    [Test] public void ATurnAloneUnderAnUnevenHolderKeepsTheBonesSize()
    {
        var avatar = HeldAvatar(out var head, out var ear, out _, uneven: true);
        ear.parent.localRotation = Quaternion.identity; ear.localRotation = Quaternion.identity; ear.localScale = new Vector3(.5f, 1, 1);
        var turned = Quaternion.Euler(0, 0, 90);
        OnAvatar(avatar, HeldClip("Turn", Enumerable.Range(0, 4).Select(c => ("Head/Ear", "m_LocalRotation." + "xyzw"[c], AnimationCurve.Constant(0, 1, turned[c]))).ToArray())).SampleAnimation(avatar, 0);
        foreach (var axis in new[] { Vector3.right, Vector3.up, Vector3.forward })
            Assert.That(Vector3.Distance(head.InverseTransformVector(ear.TransformVector(axis)), turned * axis), Is.LessThan(1e-4f), axis.ToString());
    }

    [Test] public void AStepStaysAStepBelowAHolder()
    {
        var avatar = HeldAvatar(out var head, out var ear, out _);
        var step = new AnimationCurve(new Keyframe(0, 0), new Keyframe(1, 90), new Keyframe(2, 90));
        for (int i = 0; i < 3; i++) { AnimationUtility.SetKeyLeftTangentMode(step, i, AnimationUtility.TangentMode.Constant); AnimationUtility.SetKeyRightTangentMode(step, i, AnimationUtility.TangentMode.Constant); }
        // One axis steps, another slides.
        var converted = OnAvatar(avatar, HeldClip("Step", ("Head/Ear", "localEulerAnglesRaw.x", AnimationCurve.Constant(0, 2, 0)), ("Head/Ear", "localEulerAnglesRaw.y", AnimationCurve.Linear(0, 0, 2, 40)), ("Head/Ear", "localEulerAnglesRaw.z", step)));
        foreach (float t in new[] { .5f, 239f / 240, .9995f, 1f, 1.5f })
        {
            converted.SampleAnimation(avatar, t);
            Assert.That(Quaternion.Angle(Quaternion.Inverse(head.rotation) * ear.rotation, Quaternion.Euler(0, 20 * t, t < 1 ? 0 : 90)), Is.LessThan(.1f), "at " + t);
        }
    }

    [Test] public void HeldBonesAreKnownOnceTheInstalledMeshWasReplacedByAnEditedCopy()
    {
        var avatar = HeldAvatar(out _, out var ear, out var tip); var body = avatar.transform.Find("Body").GetComponent<SkinnedMeshRenderer>();
        avatar.GetComponent<MyCustomBase>().appliedUnits = new AppliedUnits { renderers = new List<InstalledRenderer> { new InstalledRenderer { renderer = body, path = "Body", mesh = body.sharedMesh } } };
        body.sharedMesh = Own(Object.Instantiate(body.sharedMesh));
        Assert.That(NativeMeshPayloadService.HeldBones(avatar.transform).Select(h => h.Bone), Is.EqualTo(new[] { tip, ear }));
    }

    [Test] public void OffsetsOfHeldBonesTakeTheArmaturesUnitsFirst()
    {
        var avatar = HeldAvatar(out var head, out var ear, out _); var owner = avatar.GetComponent<MyCustomBase>();
        ear.parent.localRotation = Quaternion.identity; ear.parent.localScale = Vector3.one;
        owner.appliedUnits = new AppliedUnits { armature = head, armaturePath = "Head", factor = .01f, rotation = Quaternion.Euler(0, 0, 90) };
        var offsets = new Dictionary<string, Vector3> { ["Head/Ear"] = new Vector3(.1f, 0, 0), ["Head/Ear/Tuft"] = new Vector3(.005f, 0, 0) };
        NativeMeshPayloadService.OffsetsInAvatarUnits(avatar.transform, offsets);
        // Right under the version's armature: it takes the armature's turn, whatever holds it on the avatar.
        Assert.That(Vector3.Distance(offsets["Head/HeadGRP/Ear"], new Vector3(0, .001f, 0)), Is.LessThan(1e-7f));
        Assert.That(offsets["Head/HeadGRP/Ear/Tuft"].x, Is.EqualTo(.00005f).Within(1e-9f));
        var clip = HeldClip("Tuft", ("Head/HeadGRP/Ear/Tuft", "m_LocalPosition.x", AnimationCurve.Constant(0, 1, 0)));
        var variant = (AnimationClip)typeof(AnimationPositionOffsetService).GetMethod("TryCreateOffsetVariant", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Invoke(AnimationPositionOffsetService.Instance, new object[] { null, clip, offsets });
        Assert.That(variant != null, "5 mm of the version, .05 mm in the armature's numbers, is still an offset"); Own(variant);
        Assert.That(AnimationUtility.GetEditorCurve(variant, AnimationUtility.GetCurveBindings(variant).Single()).Evaluate(0), Is.EqualTo(.00005f).Within(1e-9f));
    }

    // Unity plays a scale axis a clip leaves out in its own way: the converted clip shows the same.
    [Test] public void AFlatOrSparseSizeUnderAnUnevenHolderLooksAsInTheVersion([Values] bool sparse)
    {
        var avatar = HeldAvatar(out var head, out var ear, out _, uneven: true);
        ear.parent.localRotation = Quaternion.identity; ear.localRotation = Quaternion.identity; ear.localScale = new Vector3(.5f, 1, 1);
        var version = Own(new GameObject("Version")); var versionEar = Child(Child(version.transform, "Head"), "Ear");
        var turned = Quaternion.Euler(0, 0, 90);
        var curves = Enumerable.Range(0, 4).Select(c => ("Head/Ear", "m_LocalRotation." + "xyzw"[c], AnimationCurve.Constant(0, 1, turned[c]))).ToList();
        curves.Add(("Head/Ear", "m_LocalScale.x", AnimationCurve.Constant(0, 1, 1)));
        if (!sparse) { curves.Add(("Head/Ear", "m_LocalScale.y", AnimationCurve.Constant(0, 1, 0))); curves.Add(("Head/Ear", "m_LocalScale.z", AnimationCurve.Constant(0, 1, 1))); }
        var clip = HeldClip("Flat", curves.ToArray());
        clip.SampleAnimation(version, 0); OnAvatar(avatar, clip).SampleAnimation(avatar, 0);
        foreach (var axis in new[] { Vector3.right, Vector3.up, Vector3.forward })
            Assert.That(Vector3.Distance(head.InverseTransformVector(ear.TransformVector(axis)), versionEar.parent.InverseTransformVector(versionEar.TransformVector(axis))), Is.LessThan(1e-4f), axis + " version scale " + versionEar.localScale);
    }

    // Whatever Unity makes of the axes a clip leaves out, the converted one shows the same.
    [Test] public void AxesAClipLeavesOutPlayAsInTheVersion([Values("m_LocalPosition.y", "m_LocalScale.y", "localEulerAnglesRaw.y", "m_LocalRotation.w")] string property, [Values] bool uneven)
    {
        var avatar = HeldAvatar(out var head, out var ear, out _, uneven);
        // Turned otherwise, the ear would be sheared under an uneven holder: no transform says that.
        if (uneven) ear.localRotation = Quaternion.identity;
        var version = Own(new GameObject("Version")); var versionEar = Child(Child(version.transform, "Head"), "Ear");
        var pose = NativeMeshPayloadService.HeldBones(avatar.transform).Single(h => h.Bone == ear).Holder.Above(ear.localPosition, ear.localRotation, ear.localScale);
        versionEar.localPosition = pose.position; versionEar.localRotation = pose.rotation; versionEar.localScale = pose.scale;
        var clip = HeldClip("Sparse", ("Head/Ear", property, AnimationCurve.Linear(0, 1, 1, property.EndsWith("w") ? 1 : 3)));
        var converted = OnAvatar(avatar, clip);
        foreach (float t in new[] { 0f, .5f, 1f })
        {
            clip.SampleAnimation(version, t); converted.SampleAnimation(avatar, t);
            Assert.That(Vector3.Distance(head.InverseTransformPoint(ear.position), versionEar.localPosition), Is.LessThan(1e-4f), "place at " + t);
            foreach (var axis in new[] { Vector3.right, Vector3.up, Vector3.forward })
            {
                Vector3 shown = head.InverseTransformVector(ear.TransformVector(axis)), meant = versionEar.localRotation * Vector3.Scale(versionEar.localScale, axis);
                if (uneven) Assert.That(shown.magnitude, Is.EqualTo(meant.magnitude).Within(1e-3f), axis + " length at " + t);
                else Assert.That(Vector3.Distance(shown, meant), Is.LessThan(1e-3f), axis + " at " + t + " " + versionEar.localEulerAngles + versionEar.localScale);
            }
        }
    }

    [Test] public void ACopyThatOnlyScalesAHeldBoneIsKnownOnAConvertedArmature()
    {
        var avatar = HeldAvatar(out var head, out _, out _);
        var held = NativeMeshPayloadService.HeldBones(avatar.transform).Select(h => new VersionUnitsBuild.HeldCurves(h)).ToList();
        var clip = HeldClip("Size", new[] { "x", "y", "z" }.Select(axis => ("Head/Ear", "m_LocalScale." + axis, AnimationCurve.Constant(0, 1, 3))).ToArray());
        var units = new NativeMeshPayloadUnits { armaturePath = "Head", factor = .01f, position = Vector3.zero, rotation = Quaternion.identity };
        var copy = Own(Object.Instantiate(clip));
        avatar.AddComponent<Animation>().clip = copy; copy.legacy = false;
        var swap = new VersionUnitsBuild.Swap(avatar.transform, head, units, a => a == clip, new[] { clip }, held);
        swap.Run();
        var converted = avatar.GetComponent<Animation>().clip;
        Assert.That(converted, Is.Not.SameAs(copy)); Own(converted);
        foreach (var binding in AnimationUtility.GetCurveBindings(converted)) Assert.That(AnimationUtility.GetEditorCurve(converted, binding).Evaluate(0), Is.EqualTo(1.5f).Within(1e-5f), "below a holder twice the size");
    }

    [Test] public void TheSameSizesAtTheVersionsPathAndTheAvatarsAreToldApart()
    {
        var avatar = HeldAvatar(out var head, out _, out _);
        var held = NativeMeshPayloadService.HeldBones(avatar.transform).Select(h => new VersionUnitsBuild.HeldCurves(h)).ToList();
        AnimationClip Sized(string name, string path) => HeldClip(name, new[] { "x", "y", "z" }.Select(axis => (path, "m_LocalScale." + axis, AnimationCurve.Constant(0, 1, 1))).ToArray());
        var version = Sized("Version", "Head/Ear"); var mine = Sized("Mine", "Head/HeadGRP/Ear");
        var units = new NativeMeshPayloadUnits { armaturePath = "Head", factor = .01f, position = Vector3.zero, rotation = Quaternion.identity };
        foreach (var (source, expected) in new[] { (version, .5f), (mine, 1f) })
        {
            var copy = Own(Object.Instantiate(source)); copy.legacy = false;
            avatar.AddComponent<Animation>().clip = copy;
            var controller = Own(new UnityEditor.Animations.AnimatorController()); controller.AddLayer("Base"); controller.layers[0].stateMachine.AddState("Mine").motion = mine;
            var main = avatar.AddComponent<Animator>(); main.runtimeAnimatorController = controller;
            new VersionUnitsBuild.Swap(avatar.transform, head, units, a => a == version, new[] { version }, held).Run();
            var result = avatar.GetComponent<Animation>().clip; if (result != copy) Own(result);
            foreach (var binding in AnimationUtility.GetCurveBindings(result)) Assert.That(AnimationUtility.GetEditorCurve(result, binding).Evaluate(0), Is.EqualTo(expected).Within(1e-5f), source.name);
            Object.DestroyImmediate(avatar.GetComponent<Animation>()); Object.DestroyImmediate(main);
        }
    }

    [Test] public void OneAngleOfAModeGivesTheTurnBackAfterASizeTookItOver()
    {
        var avatar = HeldAvatar(out _, out var ear, out _, uneven: true); var owner = avatar.GetComponent<MyCustomBase>();
        ear.localRotation = Quaternion.identity; var size = ear.localScale;
        ModeOption Option(string id, AnimationClip clip) => new ModeOption { id = id, label = id, category = "body", animations = new List<string> { AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(clip)) } };
        var angled = HeldClip("Turned", ("Head/Ear", "localEulerAnglesRaw.x", AnimationCurve.Constant(0, 1, 90)));
        var sized = HeldClip("Sized", new[] { "x", "y", "z" }.Select(axis => ("Head/Ear", "m_LocalScale." + axis, AnimationCurve.Constant(0, 1, 2))).ToArray());
        owner.appliedCustomization = new VersionCustomization { modes = new ModeConfiguration { categories = new List<ModeCategory> { ModeCategory.Body() }, options = new List<ModeOption> { Option("turn", angled), Option("size", sized) } } };
        foreach (var order in new[] { new[] { "turn", "size" }, new[] { "size", "turn" } })
        {
            ModeService.Set(owner, "turn", true); ModeService.Set(owner, "size", true);
            Assert.That(Quaternion.Angle(ear.localRotation, Quaternion.identity), Is.GreaterThan(1f), "the mode turns it");
            foreach (string id in order) ModeService.Set(owner, id, false);
            Assert.That(Quaternion.Angle(ear.localRotation, Quaternion.identity), Is.LessThan(.05f), order[0] + " off first"); Assert.That(Vector3.Distance(ear.localScale, size), Is.LessThan(1e-5f));
        }
    }

    [Test] public void AnglesAndSizesOfTwoModesGiveTheTurnBackInAnyOrder()
    {
        var avatar = HeldAvatar(out _, out var ear, out _, uneven: true); var owner = avatar.GetComponent<MyCustomBase>();
        var turn = ear.localRotation; var size = ear.localScale;
        ModeOption Option(string id, AnimationClip clip) => new ModeOption { id = id, label = id, category = "body", animations = new List<string> { AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(clip)) } };
        var angled = HeldClip("Turned", new[] { "x", "y", "z" }.Select((axis, i) => ("Head/Ear", "localEulerAnglesRaw." + axis, AnimationCurve.Constant(0, 1, 20 * i))).ToArray());
        var sized = HeldClip("Sized", new[] { "x", "y", "z" }.Select(axis => ("Head/Ear", "m_LocalScale." + axis, AnimationCurve.Constant(0, 1, 2))).ToArray());
        owner.appliedCustomization = new VersionCustomization { modes = new ModeConfiguration { categories = new List<ModeCategory> { ModeCategory.Body() }, options = new List<ModeOption> { Option("turn", angled), Option("size", sized) } } };
        foreach (var order in new[] { new[] { "turn", "size" }, new[] { "size", "turn" } })
        {
            ModeService.Set(owner, "turn", true); ModeService.Set(owner, "size", true);
            foreach (string id in order) ModeService.Set(owner, id, false);
            Assert.That(Quaternion.Angle(ear.localRotation, turn), Is.LessThan(.05f), order[0] + " off first"); Assert.That(Vector3.Distance(ear.localScale, size), Is.LessThan(1e-5f));
        }
    }

    [Test] public void AModeKeepsOnlyWhatItWroteOfAHeldBone()
    {
        var avatar = HeldAvatar(out _, out var ear, out _); var owner = avatar.GetComponent<MyCustomBase>();
        var move = HeldClip("Move", ("Head/Ear", "m_LocalPosition.y", AnimationCurve.Constant(0, 1, .7f)));
        ModeOption Option(string id, AnimationClip clip) => new ModeOption { id = id, label = id, category = "body", animations = clip == null ? new List<string>() : new List<string> { AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(clip)) } };
        owner.appliedCustomization = new VersionCustomization { modes = new ModeConfiguration { categories = new List<ModeCategory> { ModeCategory.Body() }, options = new List<ModeOption> { Option("ears", move), Option("other", null) } } };
        ModeService.Set(owner, "ears", true);
        Assert.That(owner.modeOriginalProperties.Select(p => p.property), Is.All.StartsWith("m_LocalPosition."));
        var mine = ear.localScale * 1.25f; var turn = Quaternion.Euler(3, 4, 5); ear.localScale = mine; ear.localRotation = turn;
        ModeService.Set(owner, "other", true);
        Assert.That(ear.localScale, Is.EqualTo(mine), "the person's own size"); Assert.That(Quaternion.Angle(ear.localRotation, turn), Is.LessThan(.05f));
        ModeService.Set(owner, "ears", false);
        // Off: the axes only the conversion wrote are the person's again.
        float x = ear.localPosition.x + .01f; ear.localPosition = new Vector3(x, ear.localPosition.y, ear.localPosition.z);
        ModeService.Set(owner, "other", false);
        Assert.That(ear.localPosition.x, Is.EqualTo(x).Within(1e-6f));
    }

    [Test] public void AHolderIsNoTurnOfTheBonesFrameAndTheAvatarsOwnAnimationsStay()
    {
        var avatar = HeldAvatar(out var head, out var ear, out _);
        var held = NativeMeshPayloadService.HeldBones(avatar.transform);
        // The version's rest of the ear is the avatar's: its later pass for re-exported bones has nothing to turn.
        var rest = new Dictionary<string, (Quaternion parent, Quaternion bone)> { ["Ear"] = (head.rotation, ear.rotation) };
        var frames = VersionCustomizationBuild.VersionFrames(VersionCustomizationBuild.ThroughHolders(rest, held), new Dictionary<string, (Quaternion, Quaternion)>(), avatar.transform, new List<Transform> { ear });
        Assert.That(frames, Is.Empty);
        // An animation written for the avatar's own path is the avatar's, whatever it holds.
        var own = Own(new AnimationClip { name = "Ears" });
        AnimationUtility.SetEditorCurve(own, EditorCurveBinding.FloatCurve("Head/HeadGRP/Ear", typeof(Transform), "m_LocalPosition.y"), AnimationCurve.Constant(0, 1, .1f));
        Assert.That(new VersionUnitsBuild.Swap(avatar.transform, held.Select(h => new VersionUnitsBuild.HeldCurves(h)).ToList()).SwapOf(own), Is.SameAs(own));
    }

    [Test] public void AnUnevenHolderTurnsAndSizesTheVersionsAnimationsAndModesAlike()
    {
        var avatar = HeldAvatar(out var head, out var ear, out _, uneven: true); var owner = avatar.GetComponent<MyCustomBase>();
        var held = NativeMeshPayloadService.HeldBones(avatar.transform);
        var clip = new AnimationClip { name = "Ears" };
        for (int c = 0; c < 4; c++) AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Head/Ear", typeof(Transform), "m_LocalRotation." + "xyzw"[c]), AnimationCurve.Constant(0, 1, Quaternion.identity[c]));
        foreach (string axis in new[] { "x", "y", "z" }) AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Head/Ear", typeof(Transform), "m_LocalScale." + axis), AnimationCurve.Constant(0, 1, 1));
        string path = "Assets/MCB Held Clip " + Guid.NewGuid().ToString("N") + ".anim"; clips.Add(path); AssetDatabase.CreateAsset(clip, path);
        void Check(string when)
        {
            foreach (var axis in new[] { Vector3.right, Vector3.up, Vector3.forward })
                Assert.That(Vector3.Distance(head.InverseTransformVector(ear.TransformVector(axis)), axis), Is.LessThan(1e-4f), when + " " + axis);
        }
        var turn = ear.localRotation; var size = ear.localScale;
        var converted = Own((AnimationClip)new VersionUnitsBuild.Swap(avatar.transform, held.Select(h => new VersionUnitsBuild.HeldCurves(h)).ToList()).SwapOf(clip));
        foreach (var binding in AnimationUtility.GetCurveBindings(converted))
        {
            var there = binding; there.path = NativeMeshPayloadService.OnAvatar(held, binding.path); var curve = AnimationUtility.GetEditorCurve(converted, binding);
            AnimationUtility.SetEditorCurve(converted, binding, null); AnimationUtility.SetEditorCurve(converted, there, curve);
        }
        converted.SampleAnimation(avatar, 0); Check("animation");
        ear.localRotation = turn; ear.localScale = size;
        owner.appliedCustomization = new VersionCustomization { modes = new ModeConfiguration { categories = new List<ModeCategory> { ModeCategory.Body() },
            options = new List<ModeOption> { new ModeOption { id = "ears", label = "Ears", category = "body", animations = new List<string> { AssetDatabase.AssetPathToGUID(path) } } } } };
        ModeService.Set(owner, "ears", true); Check("mode");
        ModeService.Set(owner, "ears", false);
        Assert.That(Quaternion.Angle(ear.localRotation, turn), Is.LessThan(.05f)); Assert.That(Vector3.Distance(ear.localScale, size), Is.LessThan(1e-6f));
    }

    [Test] public void InACentimetreArmatureWhatIsUnderAHeldBoneIsConvertedToo()
    {
        var avatar = HeldAvatar(out var head, out var ear, out _);
        var held = NativeMeshPayloadService.HeldBones(avatar.transform).Select(h => new VersionUnitsBuild.HeldCurves(h)).ToList();
        var clip = new AnimationClip { name = "Tuft" };
        AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Head/Ear/Tuft", typeof(Transform), "m_LocalPosition.y"), AnimationCurve.Constant(0, 1, .1f));
        string path = "Assets/MCB Held Clip " + Guid.NewGuid().ToString("N") + ".anim"; clips.Add(path); AssetDatabase.CreateAsset(clip, path);
        var units = new NativeMeshPayloadUnits { armaturePath = "Head", factor = .01f, position = Vector3.zero, rotation = Quaternion.identity };
        var converted = Own((AnimationClip)new VersionUnitsBuild.Swap(avatar.transform, head, units, a => a == clip, new[] { clip }, held).SwapOf(clip));
        Assert.That(AnimationUtility.GetEditorCurve(converted, AnimationUtility.GetCurveBindings(converted).Single()).Evaluate(0), Is.EqualTo(.001f).Within(1e-7f));
    }

    [Test] public void ModesReachTheBonesTheAvatarHoldsElsewhereAndGiveThemBack()
    {
        var avatar = HeldAvatar(out var head, out var ear, out _); var owner = avatar.GetComponent<MyCustomBase>(); var tuft = ear.Find("Tuft").gameObject;
        var place = ear.localPosition; var turn = ear.localRotation; var size = ear.localScale; float side = head.InverseTransformPoint(ear.position).x;
        var clip = new AnimationClip();
        AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Head/Ear", typeof(Transform), "m_LocalPosition.y"), AnimationCurve.Constant(0, 1, .7f));
        for (int c = 0; c < 4; c++) AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Head/Ear", typeof(Transform), "m_LocalRotation." + "xyzw"[c]), AnimationCurve.Constant(0, 1, Quaternion.Euler(0, 0, 50)[c]));
        foreach (string axis in new[] { "x", "y", "z" }) AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Head/Ear", typeof(Transform), "m_LocalScale." + axis), AnimationCurve.Constant(0, 1, 3));
        string path = "Assets/MCB Mode Test " + Guid.NewGuid().ToString("N") + ".anim"; clips.Add(path); AssetDatabase.CreateAsset(clip, path);
        owner.appliedCustomization = new VersionCustomization { modes = new ModeConfiguration { categories = new List<ModeCategory> { ModeCategory.Body() }, options = new List<ModeOption>
        {
            new ModeOption { id = "ears", label = "Big ears", category = "body", animations = new List<string> { AssetDatabase.AssetPathToGUID(path) },
                gameObjects = new List<ModeGameObject> { new ModeGameObject { path = "Head/Ear/Tuft", active = false } } },
        } } };
        ModeService.Set(owner, "ears", true);
        var at = head.InverseTransformPoint(ear.position);
        Assert.That(at.y, Is.EqualTo(.7f).Within(1e-5f)); Assert.That(at.x, Is.EqualTo(side).Within(1e-5f), "what the mode leaves alone stays the avatar's");
        Assert.That(Quaternion.Angle(Quaternion.Inverse(head.rotation) * ear.rotation, Quaternion.Euler(0, 0, 50)), Is.LessThan(.05f));
        Assert.That(ear.lossyScale.x, Is.EqualTo(3).Within(1e-4f)); Assert.That(tuft.activeSelf, Is.False);
        Assert.That(ModeService.BuildPlan(avatar.transform, owner.appliedCustomization.modes, ModeService.EnabledIds(owner)).LockedObjects, Is.EqualTo(new[] { "Head/HeadGRP/Ear/Tuft" }), "locked in the build where it is");
        ModeService.Set(owner, "ears", false);
        Assert.That(Vector3.Distance(ear.localPosition, place), Is.LessThan(1e-6f)); Assert.That(Quaternion.Angle(ear.localRotation, turn), Is.LessThan(.05f));
        Assert.That(ear.localScale, Is.EqualTo(size)); Assert.That(tuft.activeSelf);
    }

    [Test] public void AHolderScaledUnevenlyKeepsTheBonesPlaceAndItsAxesWhereTheyCanBe()
    {
        var above = Own(new GameObject("Above")).transform; var outer = Child(above, "Outer"); var inner = Child(outer, "Inner");
        outer.localPosition = Vector3.right; outer.localRotation = Quaternion.Euler(10, 40, 0); outer.localScale = new Vector3(1, 2, .5f);
        inner.localPosition = Vector3.up; inner.localRotation = Quaternion.Euler(0, 0, 30); inner.localScale = new Vector3(3, 1, 1);
        var holder = new NativeMeshPayloadService.Holder(above, inner); var bone = Child(inner, "Bone");
        var place = new Vector3(.3f, -.2f, .4f); var turn = Quaternion.Euler(15, 25, 35);
        var below = holder.Below(place, turn, Vector3.one);
        bone.localPosition = below.position; bone.localRotation = below.rotation; bone.localScale = below.scale;
        Assert.That(Vector3.Distance(above.InverseTransformPoint(bone.position), place), Is.LessThan(1e-5f));
        Assert.That(Vector3.Distance(holder.Above(below.position), place), Is.LessThan(1e-5f));
        Assert.That(Vector3.Distance(above.InverseTransformVector(bone.TransformVector(Vector3.forward)), turn * Vector3.forward), Is.LessThan(1e-4f), "its length runs where the version has it");
    }

    [Test] public void CustomHierarchyUnpacksPrefabAndRestoresItsOriginalParent()
    {
        string path = "Assets/MCBSkeletonTest-" + Guid.NewGuid().ToString("N") + ".prefab";
        var source = Own(new GameObject("Skeleton")); source.AddComponent<MyCustomBase>();
        var chest = Child(source.transform, "Chest"); var chestUp = Child(chest, "ChestUp"); var shoulder = Child(chest, "Shoulder");
        // The body skinned to the armature: what tells MCB which branch is the avatar's own skeleton (bones are never found by name alone).
        Child(source.transform, "Body").gameObject.AddComponent<SkinnedMeshRenderer>().bones = new[] { chest, chestUp, shoulder };
        var prefab = PrefabUtility.SaveAsPrefabAsset(source, path);
        var instance = Own((GameObject)PrefabUtility.InstantiatePrefab(prefab));
        var owner = instance.GetComponent<MyCustomBase>();
        var payload = Own(ScriptableObject.CreateInstance<NativeMeshPayloadAsset>());
        payload.renderers.Add(new NativeMeshPayloadRenderer { bonePaths = new List<string> { "Chest/ChestUp/Shoulder" } });
        Undo.IncrementCurrentGroup(); int group = Undo.GetCurrentGroup();
        try
        {
            var ensure = typeof(NativeMeshPayloadService).GetMethod("EnsurePayloadBones", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            ensure.Invoke(null, new object[] { instance.transform, payload });
            Assert.That(instance.transform.Find("Chest/ChestUp/Shoulder"), Is.Not.Null);
            Assert.That(owner.nativeMeshOriginalParents.Count, Is.EqualTo(1));
            NativeMeshPayloadService.RestoreOriginalBoneParents(owner);
            Assert.That(instance.transform.Find("Chest/Shoulder"), Is.Not.Null);
            Assert.That(owner.nativeMeshOriginalParents, Is.Empty);
            Undo.FlushUndoRecordObjects(); Undo.RevertAllDownToGroup(group);
            Assert.That(PrefabUtility.IsPartOfPrefabInstance(instance), Is.True);
        }
        finally { Undo.RevertAllDownToGroup(group); AssetDatabase.DeleteAsset(path); }
    }
    private T Own<T>(T value) where T : Object { owned.Add(value); return value; }
    private TestUndoSandbox sandbox;
    [SetUp] public void BeginSandbox() => sandbox = TestUndoSandbox.Begin();
    // One TearDown: NUnit runs several in no set order, and the sandbox reverts the test's Undo steps after the cleanup.
    [TearDown] public void Cleanup()
    {
        foreach (var obj in owned.AsEnumerable().Reverse()) if (obj != null) Object.DestroyImmediate(obj); owned.Clear();
        foreach (string path in clips) AssetDatabase.DeleteAsset(path); clips.Clear();
        sandbox.End();
    }

    [Test] public void TypedEntriesRoundTripWithoutLosingOtherKeysOrSharingMutableState()
    {
        var entries = new List<object> { "advancedMesh", JObject.Parse("{\"modes\":{\"categories\":[],\"options\":[]},\"unrelated\":{\"x\":[1,2]}}") };
        var config = Configuration();
        config.twistBones.Add(new TwistBoneConfiguration { bone = "Arm/Elbow", aim = "Arm/Elbow/Wrist", up = "Arm" });
        config.dynamicNormalBlendshapes.Add(new MeshBlendshapeSelection { mesh = "Body", names = new List<string> { "ulti female", "belly suck" } });
        config.Write(entries); config.modes.options[0].label = "Changed outside";
        var result = VersionCustomization.Read(JsonConvert.DeserializeObject<object[]>(JsonConvert.SerializeObject(entries)));
        result.Validate(); Assert.That(result.modes.options[0].label, Is.EqualTo("Male"));
        Assert.That(result.modes.options[2].animations, Is.EqualTo(new[] { "0123456789abcdef0123456789abcdef" }));
        Assert.That(ExtraCustomizationUtils.HasFlag(entries, "advancedMesh"));
        Assert.That(ExtraCustomizationUtils.GetObject<JObject>(entries, "unrelated")["x"].Count(), Is.EqualTo(2));
        result.twistBones[0].curve.keys[1].value = .7f;
        Assert.That(VersionCustomization.Read(entries).twistBones[0].curve.keys[1].value, Is.EqualTo(.3680387f));
    }

    [Test] public void FullCurveRoundTripPreservesEvaluationAndTangents()
    {
        var curve = TwistCurve.Ultirex().ToCurve(); var roundtrip = TwistCurve.FromCurve(curve);
        var copied = JsonConvert.DeserializeObject<TwistCurve>(JsonConvert.SerializeObject(roundtrip)).ToCurve();
        for (int i = 0; i <= 100; i++) Assert.That(copied.Evaluate(i / 100f), Is.EqualTo(curve.Evaluate(i / 100f)).Within(1e-6));
        Assert.That(copied.keys[1].outTangent, Is.EqualTo(.9305876f));
        Assert.That(copied.keys[1].outWeight, Is.EqualTo(.2487787f));
    }

    [TestCase("../Body")] [TestCase("/Body")] [TestCase("Armature//Elbow")] [TestCase("Armature\\Elbow")]
    public void PathsRejectAmbiguity(string path) => Assert.Throws<ArgumentException>(() => VersionCustomization.ValidatePath(path));

    [Test] public void ModesSwitchRestoreAndRememberChoicesPerAssetWithDefaultFallback()
    {
        var (root, owner, renderer, physics, ears) = ModeAvatar("Mode test");
        ModeService.Set(owner, "female", true); Assert.That(renderer.GetBlendShapeWeight(0), Is.EqualTo(100)); Assert.That(physics.activeSelf);
        ModeService.Set(owner, "male", true); Assert.That(renderer.GetBlendShapeWeight(0), Is.Zero); Assert.That(physics.activeSelf, Is.False);
        ModeService.Set(owner, "male", false);
        Assert.That(ModeService.EnabledIds(owner), Is.EqualTo(new[] { "male" }), "An exclusive category always keeps one mode on.");

        // Combinable modes add up: the animation poses a bone and sets a blendshape; turning it off restores the pose.
        ModeService.Set(owner, "female", true); ModeService.Set(owner, "dogears", true);
        Assert.That(ModeService.EnabledIds(owner), Is.EqualTo(new[] { "female", "dogears" }));
        Assert.That(ears.localPosition.y, Is.EqualTo(.3f).Within(1e-5)); Assert.That(renderer.GetBlendShapeWeight(1), Is.EqualTo(100));
        ModeService.Set(owner, "dogears", false);
        Assert.That(ears.localPosition.y, Is.EqualTo(.1f).Within(1e-5)); Assert.That(renderer.GetBlendShapeWeight(1), Is.Zero);
        ModeService.Set(owner, "dogears", true); ModeService.Restore(owner);
        Assert.That(renderer.GetBlendShapeWeight(0), Is.Zero); Assert.That(physics.activeSelf, Is.False); Assert.That(ears.localPosition.y, Is.EqualTo(.1f).Within(1e-5));

        string earsClip = owner.appliedCustomization.modes.options[2].animations[0];
        var data = new List<object>(); Configuration(earsClip).Write(data);
        ModeService.Install(owner, new CustomBaseVersion { extraCustomization = data.ToArray() });
        Assert.That(ModeService.EnabledIds(owner), Is.EqualTo(new[] { "female", "dogears" }), "Choices persist across versions.");
        var replacement = Configuration(earsClip); replacement.modes.options.RemoveAt(1); replacement.modes.options.Add(new ModeOption { id = "tail", label = "Tail", category = "body", enabledByDefault = true });
        data.Clear(); replacement.Write(data);
        ModeService.Restore(owner); ModeService.Install(owner, new CustomBaseVersion { extraCustomization = data.ToArray() });
        Assert.That(ModeService.EnabledIds(owner), Is.EqualTo(new[] { "male", "dogears", "tail" }), "A missing genre falls back to the default; new modes start with theirs.");
    }

    [Test] public void ToggleOffKeepsThePersonsOwnShapeValue()
    {
        // A person's own ear size (an Ultirex V4 "EarsSmall" kept through a migration) stays while the dog ears toggle,
        // which also sets it, is off; on, the mode's value; off again, theirs.
        var (root, owner, renderer, physics, ears) = ModeAvatar("Mode own value test");
        renderer.SetBlendShapeWeight(1, 54.8f);
        ModeService.Set(owner, "female", true);
        Assert.That(renderer.GetBlendShapeWeight(1), Is.EqualTo(54.8f).Within(1e-4));
        ModeService.Set(owner, "dogears", true); Assert.That(renderer.GetBlendShapeWeight(1), Is.EqualTo(100));
        ModeService.Set(owner, "dogears", false); Assert.That(renderer.GetBlendShapeWeight(1), Is.EqualTo(54.8f).Within(1e-4));
    }

    [Test] public void ModeLockRewritesPrivateControllerAndSurvivesPosingAnimation()
    {
        var (root, owner, renderer, physics, ears) = ModeAvatar("Mode build test");
        var controller = Own(new AnimatorController()); controller.AddLayer("PosingMode");
        var clip = Own(new AnimationClip()); var binding = EditorCurveBinding.FloatCurve("Body", typeof(SkinnedMeshRenderer), "blendShape.ulti female");
        var earsBinding = EditorCurveBinding.FloatCurve("Head/Ears", typeof(Transform), "m_LocalPosition.y");
        AnimationUtility.SetEditorCurve(clip, binding, AnimationCurve.Constant(0, 1, 0));
        AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Physics", typeof(GameObject), "m_IsActive"), AnimationCurve.Constant(0, 1, 0));
        AnimationUtility.SetEditorCurve(clip, earsBinding, AnimationCurve.Constant(0, 1, .5f));
        controller.layers[0].stateMachine.AddState("Off").motion = clip; root.AddComponent<Animator>().runtimeAnimatorController = controller;
        ModeService.Set(owner, "female", true); ModeService.Set(owner, "dogears", true);
        VersionCustomizationBuild.Capture(root); VersionCustomizationBuild.Apply(root); VersionCustomizationBuild.Apply(root);
        var built = root.GetComponent<Animator>().runtimeAnimatorController.animationClips.Single(c => c.name == "MCB Modes"); built.SampleAnimation(root, .5f);
        Assert.That(renderer.GetBlendShapeWeight(0), Is.EqualTo(100)); Assert.That(renderer.GetBlendShapeWeight(1), Is.EqualTo(100)); Assert.That(physics.activeSelf);
        Assert.That(AnimationUtility.GetEditorCurve(built, earsBinding), Is.Null, "Bone poses stay in the scene; other ear animations keep working.");
        Assert.That(AnimationUtility.GetEditorCurve(clip, binding).Evaluate(.5f), Is.Zero, "The authored clip must never be mutated.");
    }

    // The clothing links copy body curves: the modes must be locked before they run, so clothing follows the locked values.
    [Test] public void ModeLocksRunAfterCorrectivesAndBeforeEveryClothingLink()
    {
        int Order(string name)
        {
            var type = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name.StartsWith("mcb") || a.GetName().Name.StartsWith("Orbiters"))
                .SelectMany(a => a.GetTypes()).Single(t => t.Name == name && t.GetProperty("callbackOrder") != null);
            return (int)type.GetProperty("callbackOrder").GetValue(Activator.CreateInstance(type, true));
        }
        int survey = Order("VersionCustomizationSurveyHook"), locks = Order("VersionCustomizationLockHook"), apply = Order("VersionCustomizationApplyHook");
        Assert.That(survey, Is.GreaterThan(-10000).And.LessThan(-9010), "After VRCFury, before face tracking renames its curves.");
        Assert.That(locks, Is.GreaterThan(Order("BlendShapeLinkPostVrcfuryHook")));
        foreach (string link in new[] { "RefitLinkHook", "SurfaceFollowHook", "AttachmentFinishHook" })
            Assert.That(locks, Is.LessThan(Order(link)), link + " copies body curves: it must see the locked ones.");
        // The apply has the phase after the accessories'.
        Assert.That(apply, Is.GreaterThanOrEqualTo(Order("AttachmentFinishHook")), "Pruning stays after every animation-adding step.");
        var steps = Orbiters.Toolkit.Editor.VRChat.Build.AvatarBuildPipeline.Steps.Select(s => s.GetType().Name).ToList();
        foreach (string before in new[] { "SurfaceFollowHook", "AttachmentFinishHook" })
            Assert.That(steps.IndexOf("VersionCustomizationApplyHook"), Is.GreaterThan(steps.IndexOf(before)), "Pruning runs after " + before + ".");
    }

    // MCB's steps sit in Orbiters' build where their SDK callbacks ran: each in its phase, on the same side of the
    // Toolkit's steps as before.
    [Test] public void McbBuildStepsKeepTheirPlaceAmongTheToolkitsSteps()
    {
        var steps = Orbiters.Toolkit.Editor.VRChat.Build.AvatarBuildPipeline.Steps.Select(s => s.GetType()).ToList();
        int At(Type t) => steps.IndexOf(t);
        int Toolkits(string name)
        {
            int at = steps.FindIndex(t => t.Name == name);
            Assert.That(at, Is.GreaterThanOrEqualTo(0), "the Toolkit has no build step " + name + " any more: check MCB's phases against what replaced it");
            return at;
        }
        Assert.That(At(typeof(VersionCustomizationCaptureHook)), Is.GreaterThanOrEqualTo(0).And.LessThan(Toolkits("AttachmentBuildHook")), "an earlier phase than the attachment copies");
        Assert.That(At(typeof(VersionCustomizationSurveyHook)), Is.GreaterThan(Toolkits("VrcFuryBuiltAnimationsHook")));
        Assert.That(At(typeof(VersionCustomizationApplyHook)), Is.GreaterThan(Toolkits("SurfaceFollowHook")).And.GreaterThan(Toolkits("AttachmentFinishHook")));
        int Order(Type t) => Orbiters.Toolkit.Editor.VRChat.Build.BuildPhases.Order(Orbiters.Toolkit.Editor.VRChat.Build.AvatarBuildPipeline.Steps.Single(s => s.GetType() == t).Phase);
        // Against the other tools' callbacks, as at -10105 (where the SDK ran it before ReFit's kept fits, which shared the
        // number, and after ReFit's capture at -10110), -9500 and -8800.
        Assert.That(Order(typeof(VersionCustomizationCaptureHook)), Is.GreaterThan(-10110).And.LessThan(-10105));
        Assert.That(Order(typeof(VersionCustomizationSurveyHook)), Is.GreaterThan(-10000).And.LessThan(-9010));
        Assert.That(Order(typeof(VersionCustomizationApplyHook)), Is.GreaterThan(-8956).And.LessThan(-1100));
    }

    // Lock runs as an SDK callback between the phases: it finds the plan the capture step put in the build's context, and
    // a second build of an object already built changes nothing more.
    [Test] public void TheLockFindsTheBuildsPlanAndARebuildDoesNothing()
    {
        var (root, owner, renderer, _, _) = ModeAvatar("Mode rebuild test");
        ModeService.Set(owner, "female", true); ModeService.Set(owner, "dogears", true);
        VersionCustomizationBuild.Capture(root);
        Assert.That(Orbiters.Toolkit.Editor.VRChat.Build.BuildContext.Of(root), Is.Not.Null, "the capture opened a build");
        renderer.SetBlendShapeWeight(0, 0);
        new VersionCustomizationLockHook().OnPreprocessAvatar(root);
        Assert.That(renderer.GetBlendShapeWeight(0), Is.EqualTo(100), "the lock read the captured plan");
        VersionCustomizationBuild.Apply(root);
        renderer.SetBlendShapeWeight(0, 0);
        VersionCustomizationBuild.Capture(root);
        VersionCustomizationBuild.Lock(root);
        Assert.That(renderer.GetBlendShapeWeight(0), Is.Zero, "an applied object is not captured again");
    }

    // A buyer's VRCFury toggles (Write Defaults on: the off state is empty) turned on and never off once a version with
    // modes was installed: the lock's always playing state had Write Defaults off. It takes the controller's setting.
    [Test] public void ModeLockKeepsWriteDefaultsOnTogglesSwitchingOff()
    {
        var (root, owner, _, _, _) = ModeAvatar("Mode toggle test");
        var glasses = Child(root.transform, "Glasses").gameObject; glasses.SetActive(false);
        var controller = Own(new AnimatorController()); controller.AddParameter("Glasses", AnimatorControllerParameterType.Bool); controller.AddLayer("Toggle");
        var on = Own(new AnimationClip { name = "Glasses on" });
        AnimationUtility.SetEditorCurve(on, EditorCurveBinding.FloatCurve("Glasses", typeof(GameObject), "m_IsActive"), AnimationCurve.Constant(0, 1, 1));
        var machine = controller.layers[0].stateMachine;
        var offState = machine.AddState("Off"); var onState = machine.AddState("On"); onState.motion = on; machine.defaultState = offState;
        offState.AddTransition(onState).AddCondition(AnimatorConditionMode.If, 0, "Glasses");
        onState.AddTransition(offState).AddCondition(AnimatorConditionMode.IfNot, 0, "Glasses");
        var animator = root.AddComponent<Animator>(); animator.runtimeAnimatorController = controller;
        VersionCustomizationBuild.Capture(root); VersionCustomizationBuild.Lock(root);

        var built = (AnimatorController)animator.runtimeAnimatorController;
        Assert.That(built.layers.Single(l => l.name == "MCB Modes").stateMachine.defaultState.writeDefaultValues, Is.True, "the avatar's states use Write Defaults on");
        animator.Rebind();
        void Run() { for (int i = 0; i < 6; i++) animator.Update(.1f); }
        Run(); Assert.That(glasses.activeSelf, Is.False);
        animator.SetBool("Glasses", true); Run(); Assert.That(glasses.activeSelf, Is.True, "the toggle turns on");
        animator.SetBool("Glasses", false); Run(); Assert.That(glasses.activeSelf, Is.False, "the toggle turns off again");

        // An avatar whose states use Write Defaults off keeps a Write Defaults off lock.
        var (other, _, _, _, _) = ModeAvatar("Mode toggle WD off test");
        var offController = Own(new AnimatorController()); offController.AddLayer("Toggle");
        foreach (string name in new[] { "Off", "On" }) offController.layers[0].stateMachine.AddState(name).writeDefaultValues = false;
        other.AddComponent<Animator>().runtimeAnimatorController = offController;
        VersionCustomizationBuild.Capture(other); VersionCustomizationBuild.Lock(other);
        var offBuilt = (AnimatorController)other.GetComponent<Animator>().runtimeAnimatorController;
        Assert.That(offBuilt.layers.Single(l => l.name == "MCB Modes").stateMachine.defaultState.writeDefaultValues, Is.False);
    }

    [Test] public void ClothingLinksCopyTheLockedModeValuesAndOtherStepsAreReported()
    {
        var (root, owner, renderer, _, _) = ModeAvatar("Mode clothing test");
        var jacketMesh = Own(Object.Instantiate(renderer.sharedMesh));
        var jacket = Child(root.transform, "Jacket").gameObject.AddComponent<SkinnedMeshRenderer>(); jacket.sharedMesh = jacketMesh;
        var controller = Own(new AnimatorController()); controller.AddLayer("Gestures");
        var own = Own(new AnimationClip { name = "Own" });
        var female = EditorCurveBinding.FloatCurve("Body", typeof(SkinnedMeshRenderer), "blendShape.ulti female");
        AnimationUtility.SetEditorCurve(own, female, AnimationCurve.Constant(0, 1, 0));
        controller.layers[0].stateMachine.AddState("Own").motion = own;
        root.AddComponent<Animator>().runtimeAnimatorController = controller;
        ModeService.Set(owner, "female", true); ModeService.Set(owner, "dogears", true);

        VersionCustomizationBuild.Capture(root);
        VersionCustomizationBuild.Survey(root);
        // The build works on its own copy of the avatar's controller.
        var built = (AnimatorController)root.GetComponent<Animator>().runtimeAnimatorController;
        Assert.That(built, Is.Not.SameAs(controller));
        // A later build step (face tracking) animates a locked shape the avatar's own animations did not.
        var added = Own(new AnimationClip { name = "Face tracking" });
        AnimationUtility.SetEditorCurve(added, EditorCurveBinding.FloatCurve("Body", typeof(SkinnedMeshRenderer), "blendShape.dynamic dog ears"), AnimationCurve.Constant(0, 1, 30));
        built.AddLayer("Face tracking"); built.layers[built.layers.Length - 1].stateMachine.AddState("Track").motion = added;
        LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("dynamic dog ears.*overrides those animations"));
        VersionCustomizationBuild.Lock(root);
        // As ReFit's link hook does, after the lock.
        BlendShapeSync.Apply(root, new[] { new BlendShapeCopy { Source = renderer, SourceShape = "ulti female", Destination = jacket, DestinationShape = "ulti female" } }, "Test");

        Assert.That(jacket.GetBlendShapeWeight(0), Is.EqualTo(100), "Clothing takes the locked weight.");
        Assert.That(AnimationUtility.GetEditorCurve(own, female).Evaluate(.5f), Is.Zero, "The authored clip must never be mutated.");
        var locked = (AnimationClip)built.layers.Single(l => l.name == "MCB Modes").stateMachine.defaultState.motion;
        locked.SampleAnimation(root, .5f);
        Assert.That(renderer.GetBlendShapeWeight(0), Is.EqualTo(100));
        Assert.That(jacket.GetBlendShapeWeight(0), Is.EqualTo(100), "The locked value is copied onto the clothing shape.");
        var jacketFemale = EditorCurveBinding.FloatCurve("Jacket", typeof(SkinnedMeshRenderer), "blendShape.ulti female");
        Assert.That(built.animationClips.Where(c => c != locked).Any(c => AnimationUtility.GetEditorCurve(c, jacketFemale) != null), Is.False,
            "No unlocked body curve reaches the clothing.");
    }

    // Ultirex: 380 of the body's 488 blendshapes are never used and took 448 MB, over VRChat's upload limits.
    [Test] public void BuildRemovesTheCustomBaseUnusedBlendshapesAndBakesStaticOnes()
    {
        var (root, owner, renderer, _, _) = ModeAvatar("Blendshape pruning test");
        var source = renderer.sharedMesh;
        Vector3[] Offset(float y) => new[] { new Vector3(0, y, 0), Vector3.zero, Vector3.zero };
        source.AddBlendShapeFrame("old sculpt", 100, Offset(1), new Vector3[3], new Vector3[3]);
        source.AddBlendShapeFrame("jawline", 100, Offset(2), new Vector3[3], new Vector3[3]);
        renderer.SetBlendShapeWeight(3, 50);
        owner.nativeGeneratedRenderers.Add(renderer.gameObject);
        var jacketMesh = Own(Object.Instantiate(source));
        var jacket = Child(root.transform, "Jacket").gameObject.AddComponent<SkinnedMeshRenderer>(); jacket.sharedMesh = jacketMesh;
        var controller = Own(new AnimatorController()); controller.AddLayer("Base");
        root.AddComponent<Animator>().runtimeAnimatorController = controller;
        ModeService.Set(owner, "female", true); ModeService.Set(owner, "dogears", true);

        VersionCustomizationBuild.Capture(root); VersionCustomizationBuild.Apply(root);

        var built = Own(renderer.sharedMesh);
        Assert.That(built, Is.Not.SameAs(source));
        Assert.That(Enumerable.Range(0, built.blendShapeCount).Select(built.GetBlendShapeName), Is.EqualTo(new[] { "ulti female", "dynamic dog ears" }),
            "Shapes the modes lock stay; the unused and the static ones leave.");
        Assert.That(renderer.GetBlendShapeWeight(0), Is.EqualTo(100));
        Assert.That(built.vertices[0].y - source.vertices[0].y, Is.EqualTo(1).Within(1e-5), "The static shape is baked at its weight (50% of 2).");
        Assert.That(source.blendShapeCount, Is.EqualTo(4), "The source mesh is never changed.");
        Assert.That(jacket.sharedMesh, Is.SameAs(jacketMesh), "Clothing is not part of the custom base.");
    }

    private (GameObject root, MyCustomBase owner, SkinnedMeshRenderer renderer, GameObject physics, Transform ears) ModeAvatar(string name)
    {
        var root = Own(new GameObject(name)); var owner = root.AddComponent<MyCustomBase>();
        var mesh = MakeMesh();
        mesh.AddBlendShapeFrame("ulti female", 100, new Vector3[3], new Vector3[3], new Vector3[3]);
        mesh.AddBlendShapeFrame("dynamic dog ears", 100, new Vector3[3], new Vector3[3], new Vector3[3]);
        var body = new GameObject("Body"); body.transform.SetParent(root.transform); var renderer = body.AddComponent<SkinnedMeshRenderer>(); renderer.sharedMesh = mesh;
        var physics = new GameObject("Physics"); physics.transform.SetParent(root.transform); physics.SetActive(false);
        var ears = Child(Child(root.transform, "Head"), "Ears"); ears.localPosition = new Vector3(0, .1f, 0);
        var clip = Own(new AnimationClip { name = "dog ears" });
        AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Head/Ears", typeof(Transform), "m_LocalPosition.y"), AnimationCurve.Constant(0, 1, .3f));
        AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Body", typeof(SkinnedMeshRenderer), "blendShape.dynamic dog ears"), AnimationCurve.Constant(0, 1, 100));
        string path = "Assets/MCB Mode Test " + Guid.NewGuid().ToString("N") + ".anim";
        AssetDatabase.CreateAsset(Object.Instantiate(clip), path);
        clips.Add(path);
        owner.appliedCustomBaseAssetId = 42; owner.appliedCustomization = Configuration(AssetDatabase.AssetPathToGUID(path));
        return (root, owner, renderer, physics, ears);
    }
    private readonly List<string> clips = new List<string>();

    [Test] public void TwistSplitsWeightsForBodyAndClothingWithDifferentBoneArraysAndKeepsSources()
    {
        var root = Own(new GameObject("Twist test")); var upper = Child(root.transform, "Arm"); var lower = Child(upper, "Elbow"); lower.localPosition = Vector3.up;
        var tip = Child(lower, "Wrist"); tip.localPosition = Vector3.up;
        var mesh = MakeMesh(); mesh.vertices = new[] { Vector3.up, Vector3.up * 1.5f, Vector3.up * 2 };
        mesh.bindposes = new[] { lower.worldToLocalMatrix, tip.worldToLocalMatrix };
        mesh.boneWeights = Enumerable.Repeat(new BoneWeight { boneIndex0 = 0, weight0 = 1 }, 3).ToArray();
        var body = Child(root.transform, "Body").gameObject.AddComponent<SkinnedMeshRenderer>(); body.sharedMesh = mesh; body.bones = new[] { lower, tip };
        var clothingMesh = Own(Object.Instantiate(mesh)); clothingMesh.bindposes = new[] { tip.worldToLocalMatrix, lower.worldToLocalMatrix };
        clothingMesh.boneWeights = Enumerable.Repeat(new BoneWeight { boneIndex0 = 1, weight0 = 1 }, 3).ToArray();
        var clothing = Child(root.transform, "Jacket").gameObject.AddComponent<SkinnedMeshRenderer>(); clothing.sharedMesh = clothingMesh; clothing.bones = new[] { tip, lower };
        var config = new TwistBoneConfiguration { bone = "Arm/Elbow", aim = "Arm/Elbow/Wrist", up = "Arm" };
        Assert.That(TwistBoneService.Generate(root, new[] { TwistBoneService.Resolve(root.transform, config) }), Is.EqualTo(2));
        Own(body.sharedMesh); Own(clothing.sharedMesh);
        foreach (var renderer in new[] { body, clothing })
        {
            Assert.That(renderer.bones.Length, Is.EqualTo(3)); Assert.That(renderer.sharedMesh.bindposes.Length, Is.EqualTo(3));
            var weights = renderer.sharedMesh.boneWeights;
            Assert.That(weights[0].boneIndex0, Is.EqualTo(2)); Assert.That(weights[0].weight0, Is.EqualTo(1));
            Assert.That(weights[1].weight0 + weights[1].weight1, Is.EqualTo(1).Within(1e-6));
            Assert.That(weights[2].boneIndex0, Is.EqualTo(Array.IndexOf(renderer.bones, lower)));
            var baked = Own(new Mesh()); renderer.BakeMesh(baked);
            for (int i = 0; i < 3; i++) Assert.That(Vector3.Distance(baked.vertices[i], mesh.vertices[i]), Is.LessThan(.00001f), "Rest pose must not move.");
        }
        Assert.That(mesh.bindposes.Length, Is.EqualTo(2)); Assert.That(mesh.boneWeights.All(w => w.weight0 == 1));
    }

    // Rexouium OneMesh: every renderer lists every bone. Only meshes weighted to a twist are copied, once for all twists.
    [Test] public void TwistCopiesOnlyWeightedRenderersOnceForAllTwists()
    {
        var root = Own(new GameObject("Twist test"));
        var head = Child(root.transform, "Head"); head.localPosition = Vector3.up * 3;
        Transform Arm(string side, float x)
        {
            var arm = Child(root.transform, side + " arm"); arm.localPosition = new Vector3(x, 0, 0);
            var elbow = Child(arm, side + " elbow"); elbow.localPosition = Vector3.up;
            Child(elbow, side + " wrist").localPosition = Vector3.up;
            return elbow;
        }
        var left = Arm("Left", -1); var right = Arm("Right", 1);
        var bones = new[] { left, right, head };
        Mesh Skin(params BoneWeight[] weights)
        {
            var mesh = MakeMesh(); mesh.vertices = weights.Select(w => bones[w.boneIndex0].position + Vector3.up * .5f).ToArray();
            mesh.bindposes = bones.Select(b => b.worldToLocalMatrix).ToArray(); mesh.boneWeights = weights;
            return mesh;
        }
        var bodyMesh = Skin(new BoneWeight { boneIndex0 = 0, weight0 = 1 }, new BoneWeight { boneIndex0 = 1, weight0 = 1 }, new BoneWeight { boneIndex0 = 2, weight0 = 1 });
        var featherMesh = Skin(new BoneWeight { boneIndex0 = 2, weight0 = 1 }, new BoneWeight { boneIndex0 = 2, weight0 = 1 }, new BoneWeight { boneIndex0 = 2, weight0 = 1 });
        var body = Child(root.transform, "Body").gameObject.AddComponent<SkinnedMeshRenderer>(); body.sharedMesh = bodyMesh; body.bones = bones;
        var feathers = Child(root.transform, "Feathers").gameObject.AddComponent<SkinnedMeshRenderer>(); feathers.sharedMesh = featherMesh; feathers.bones = bones;
        var targets = new[] { "Left", "Right" }.Select(side => TwistBoneService.Resolve(root.transform, new TwistBoneConfiguration
            { bone = side + " arm/" + side + " elbow", aim = side + " arm/" + side + " elbow/" + side + " wrist", up = side + " arm" })).ToArray();

        Assert.That(TwistBoneService.Generate(root, targets), Is.EqualTo(1));
        Own(body.sharedMesh);
        Assert.That(feathers.sharedMesh, Is.SameAs(featherMesh)); Assert.That(feathers.bones.Length, Is.EqualTo(3));
        Assert.That(body.sharedMesh, Is.Not.SameAs(bodyMesh)); Assert.That(body.sharedMesh.name, Is.EqualTo(bodyMesh.name + " (MCB Twist)"));
        Assert.That(body.bones.Length, Is.EqualTo(5)); Assert.That(body.sharedMesh.bindposes.Length, Is.EqualTo(5));
        Assert.That(body.bones.Skip(3).Select(b => b.name), Is.EqualTo(new[] { "ZMCB_Left elbow_Twist", "ZMCB_Right elbow_Twist" }));
        var baked = Own(new Mesh()); body.BakeMesh(baked);
        for (int i = 0; i < 3; i++) Assert.That(Vector3.Distance(baked.vertices[i], bodyMesh.vertices[i]), Is.LessThan(.00001f), "Rest pose must not move.");
    }
    // Ultirex's elbows: a twist on a vertex with four influences gives it a fifth. Unity narrows the skin channels to
    // 16 bits then, and logged "Unsupported conversion of vertex data" converting the old float weights.
    [Test] public void TwistsPastFourInfluencesKeepTheRestOfTheMeshAndLogNothing()
    {
        var root = Own(new GameObject("Twist test"));
        Transform Arm(string side, float x)
        {
            var arm = Child(root.transform, side + " arm"); arm.localPosition = new Vector3(x, 0, 0);
            var elbow = Child(arm, side + " elbow"); elbow.localPosition = Vector3.up;
            Child(elbow, side + " wrist").localPosition = Vector3.up;
            return elbow;
        }
        var left = Arm("Left", -1); var right = Arm("Right", 1);
        var spine = Child(root.transform, "Spine"); var head = Child(spine, "Head"); head.localPosition = Vector3.up * 3;
        var bones = new[] { left, right, spine, head };
        var mesh = MakeMesh();
        mesh.vertices = new[] { left.position + Vector3.up * .5f, right.position + Vector3.up * .5f, head.position };
        mesh.uv2 = new[] { Vector2.one, Vector2.up, Vector2.right };
        mesh.colors = new[] { Color.red, Color.green, Color.blue };
        mesh.bindposes = bones.Select(b => b.worldToLocalMatrix).ToArray();
        mesh.boneWeights = new[]
        {
            new BoneWeight { boneIndex0 = 0, weight0 = .4f, boneIndex1 = 1, weight1 = .3f, boneIndex2 = 2, weight2 = .2f, boneIndex3 = 3, weight3 = .1f },
            new BoneWeight { boneIndex0 = 1, weight0 = .4f, boneIndex1 = 0, weight1 = .3f, boneIndex2 = 2, weight2 = .2f, boneIndex3 = 3, weight3 = .1f },
            new BoneWeight { boneIndex0 = 3, weight0 = .4f, boneIndex1 = 2, weight1 = .3f, boneIndex2 = 0, weight2 = .2f, boneIndex3 = 1, weight3 = .1f },
        };
        var smile = new[] { Vector3.up, Vector3.zero, Vector3.right };
        mesh.AddBlendShapeFrame("smile", 100, smile, new Vector3[3], new Vector3[3]);
        var body = Child(root.transform, "Body").gameObject.AddComponent<SkinnedMeshRenderer>(); body.sharedMesh = mesh; body.bones = bones;
        var targets = new[] { "Left", "Right" }.Select(side => TwistBoneService.Resolve(root.transform, new TwistBoneConfiguration
            { bone = side + " arm/" + side + " elbow", aim = side + " arm/" + side + " elbow/" + side + " wrist", up = side + " arm" })).ToArray();

        var conversions = new List<string>();
        void Watch(string condition, string stack, LogType type) { if (condition.Contains("vertex data")) conversions.Add(condition); }
        Application.logMessageReceived += Watch;
        try { Assert.That(TwistBoneService.Generate(root, targets), Is.EqualTo(1)); }
        finally { Application.logMessageReceived -= Watch; }
        var twisted = Own(body.sharedMesh);
        Assert.That(conversions, Is.Empty);
        Assert.That(twisted.GetBonesPerVertex().ToArray(), Is.EqualTo(new byte[] { 6, 6, 4 }), "Each elbow vertex takes both twists.");
        var weights = twisted.GetAllBoneWeights().ToArray();
        foreach (int twist in new[] { 4, 5 }) Assert.That(weights.Where(w => w.boneIndex == twist).Sum(w => w.weight), Is.GreaterThan(.1f));
        var top = twisted.boneWeights[0];
        Assert.That(new[] { top.boneIndex0, top.boneIndex1 }, Is.EqualTo(new[] { 4, 5 }), "Both twists are among the four skinned influences.");
        Assert.That(twisted.uv2, Is.EqualTo(mesh.uv2)); Assert.That(twisted.colors, Is.EqualTo(mesh.colors));
        Assert.That(twisted.triangles, Is.EqualTo(mesh.triangles)); Assert.That(twisted.bindposes.Length, Is.EqualTo(6));
        var deltas = new Vector3[3]; twisted.GetBlendShapeFrameVertices(0, 0, deltas, null, null);
        Assert.That(twisted.blendShapeCount, Is.EqualTo(1)); Assert.That(deltas, Is.EqualTo(smile));
        var baked = Own(new Mesh()); body.BakeMesh(baked);
        for (int i = 0; i < 3; i++) Assert.That(Vector3.Distance(baked.vertices[i], mesh.vertices[i]), Is.LessThan(.0001f), "Rest pose must not move.");
    }
    // VRCFury's Blendshape Optimizer (in Rexouium 1.7's scenes) runs at -10000 and bakes every shape no animation moves yet,
    // the modes' "ulti female" included, before MCB locks the modes at -8970: the lock threw, its SDK callback reported a
    // failure and every build stopped with "Preprocess Callback Failed ... 'VersionCustomizationLockHook'".
    private static void BakeAway(GameObject root, SkinnedMeshRenderer renderer, string shape)
    {
        var mesh = renderer.sharedMesh;
        var keep = Enumerable.Range(0, mesh.blendShapeCount).Select(mesh.GetBlendShapeName).Where(n => n != shape).ToList();
        Assert.That(BlendShapePruning.Prune(root, renderer, keep), Is.Not.Null);
        Assert.That(renderer.sharedMesh.GetBlendShapeIndex(shape), Is.LessThan(0));
    }

    [Test] public void ALockedShapeAnOptimizerBakedAtTheModesValueLetsTheBuildGoOn()
    {
        var (root, owner, renderer, physics, _) = ModeAvatar("Mode baked test");
        ModeService.Set(owner, "female", true); ModeService.Set(owner, "dogears", true);
        var controller = Own(new AnimatorController()); controller.AddLayer("Base");
        root.AddComponent<Animator>().runtimeAnimatorController = controller;
        VersionCustomizationBuild.Capture(root);
        BakeAway(root, renderer, "ulti female");
        Own(renderer.sharedMesh);
        physics.SetActive(false);

        Assert.That(new VersionCustomizationLockHook().OnPreprocessAvatar(root), Is.True, "a shape baked at the mode's own value stops nothing");
        LogAssert.NoUnexpectedReceived();
        Assert.That(physics.activeSelf, Is.True, "the modes' other values are still locked");
        var built = (AnimatorController)root.GetComponent<Animator>().runtimeAnimatorController;
        var locked = (AnimationClip)built.layers.Single(l => l.name == "MCB Modes").stateMachine.defaultState.motion;
        Assert.That(AnimationUtility.GetCurveBindings(locked).Select(b => b.propertyName), Has.None.EqualTo("blendShape.ulti female"));
        Assert.That(AnimationUtility.GetCurveBindings(locked).Select(b => b.propertyName), Has.Some.EqualTo("blendShape.dynamic dog ears"));
    }

    // The scene's weight is not the mode's (30, picked by hand after the modes): the build copy takes the mode's 100 before
    // an optimizer bakes the shape, so the mesh uploads at 100. It was baked at 30 with a Console warning.
    [Test] public void ALockedShapeIsBakedAtTheModesValueWhateverTheScenesWeight()
    {
        var (root, owner, renderer, _, _) = ModeAvatar("Mode baked other value test");
        ModeService.Set(owner, "female", true);
        var mesh = MakeMesh();
        var up = new[] { Vector3.up, Vector3.up, Vector3.up };
        mesh.AddBlendShapeFrame("ulti female", 100, up, new Vector3[3], new Vector3[3]);
        mesh.AddBlendShapeFrame("dynamic dog ears", 100, new Vector3[3], new Vector3[3], new Vector3[3]);
        renderer.sharedMesh = mesh;
        renderer.SetBlendShapeWeight(0, 30);
        VersionCustomizationBuild.Capture(root);
        Assert.That(renderer.GetBlendShapeWeight(0), Is.EqualTo(100f), "the build copy has the mode's weight before any optimizer");
        renderer.SetBlendShapeWeight(0, 30); // a step between the capture and VRCFury
        VersionCustomizationBuild.Settle(root);
        BakeAway(root, renderer, "ulti female");
        Own(renderer.sharedMesh);
        foreach (var vertex in renderer.sharedMesh.vertices) Assert.That(vertex.y, Is.EqualTo(1f).Within(.0001f), "baked at the mode's 100");

        Assert.That(new VersionCustomizationLockHook().OnPreprocessAvatar(root), Is.True);
        LogAssert.NoUnexpectedReceived();
    }

    // A shape a step between MCB's capture and VRCFury baked (an optimizer of its own) after another step changed its
    // weight: MCB cannot tell at which weight it went, so the avatar could upload with a value nobody chose. The build
    // stops and says which shape and what to do.
    [Test] public void AShapeBakedBeforeMcbSetItStopsTheBuildSayingWhy()
    {
        bool shown = McbBuildSteps.ShowFailures;
        McbBuildSteps.ShowFailures = false;
        try
        {
            var (root, owner, renderer, _, _) = ModeAvatar("Mode baked early test");
            ModeService.Set(owner, "female", true);
            VersionCustomizationBuild.Capture(root);
            renderer.SetBlendShapeWeight(0, 30);
            BakeAway(root, renderer, "ulti female");
            Own(renderer.sharedMesh);
            VersionCustomizationBuild.Settle(root);
            LogAssert.Expect(LogType.Log, new System.Text.RegularExpressions.Regex(
                "The build stopped while MCB was locking the version's modes.*'ulti female' of 'Body' was baked into the mesh at a weight MCB did not set instead of the mode's 100.*Nothing was uploaded"));
            Assert.That(new VersionCustomizationLockHook().OnPreprocessAvatar(root), Is.False);
            LogAssert.NoUnexpectedReceived();
        }
        finally { McbBuildSteps.ShowFailures = shown; }
    }

    [Test] public void AMergedMeshIsSaidAndAnObjectTheModesTurnOnStopsTheBuildOnceRemoved()
    {
        bool shown = McbBuildSteps.ShowFailures;
        McbBuildSteps.ShowFailures = false;
        try
        {
            var (root, owner, renderer, physics, _) = ModeAvatar("Mode removed test");
            ModeService.Set(owner, "female", true);
            VersionCustomizationBuild.Capture(root);
            Object.DestroyImmediate(renderer.gameObject);
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("blendshape 'ulti female' was not applied: another build step removed or merged mesh 'Body'"));
            Assert.That(new VersionCustomizationLockHook().OnPreprocessAvatar(root), Is.True, "the mesh had the mode's weight when it went");

            (root, owner, _, physics, _) = ModeAvatar("Mode object removed test");
            ModeService.Set(owner, "female", true);
            VersionCustomizationBuild.Capture(root);
            Object.DestroyImmediate(physics);
            LogAssert.Expect(LogType.Log, new System.Text.RegularExpressions.Regex("nother build step removed object 'Physics', which the enabled modes turn on.*would upload without it"));
            Assert.That(new VersionCustomizationLockHook().OnPreprocessAvatar(root), Is.False);

            (root, owner, _, physics, _) = ModeAvatar("Mode object off removed test");
            VersionCustomizationBuild.Capture(root);
            Object.DestroyImmediate(physics);
            Assert.That(new VersionCustomizationLockHook().OnPreprocessAvatar(root), Is.True, "the modes turn it off: gone is the same");
            LogAssert.NoUnexpectedReceived();
        }
        finally { McbBuildSteps.ShowFailures = shown; }
    }

    [Test] public void AStepThatStillFailsSaysWhatFailedWhyAndWhatToDo()
    {
        bool shown = McbBuildSteps.ShowFailures;
        McbBuildSteps.ShowFailures = false;
        try
        {
            var avatar = Own(new GameObject("Failing step test"));
            LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex("controller is read-only"));
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex(
                "The build stopped while MCB was locking the version's modes[^:]*: the controller is read-only.*Nothing was uploaded.*pick the modes again in MCB"));
            Assert.That(McbBuildSteps.Run(Lock, avatar), Is.False);
        }
        finally { McbBuildSteps.ShowFailures = shown; }
    }

    // Ultirex V5 on Rexouium 1.7: its toes rest as the 1.7's, its toe animations were written for the 1.6's, rolled 180°.
    [Test] public void AnimationsOfTheModelAVersionWasMadeOnAreTurnedOnAnotherOriginal()
    {
        var root = Own(new GameObject("Turned toes")).transform; var ankle = Child(root, "Ankle"); var toe = Child(ankle, "Toe"); var tail = Child(root, "Tail");
        var bones = new List<Transform> { ankle, toe, tail }; var still = Quaternion.identity; var rolled = Quaternion.Euler(0, 180, 0); var tailBefore = Quaternion.Euler(60, 0, 0);
        var madeOn = new Dictionary<string, (Quaternion parent, Quaternion bone)> { ["Ankle"] = (still, still), ["Toe"] = (still, rolled), ["Tail"] = (still, tailBefore) };
        var other = new Dictionary<string, (Quaternion parent, Quaternion bone)> { ["Ankle"] = (still, still), ["Toe"] = (still, still), ["Tail"] = (still, tailBefore) };

        // The tail rests the same on both originals: turned once already, for the avatar's own.
        var frames = VersionCustomizationBuild.VersionFrames(madeOn, other, root, bones);
        Assert.That(frames.Keys, Is.EquivalentTo(new[] { toe }));
        var curl = Quaternion.AngleAxis(30f, Vector3.right);
        Assert.That(Quaternion.Angle(frames[toe].Convert(rolled * curl), Quaternion.Inverse(curl)), Is.LessThan(.1f), "the same curl in the avatar's space");
        Assert.That(VersionCustomizationBuild.VersionFrames(madeOn, madeOn, root, bones), Is.Empty, "on the original it was made on");
    }

    [Test] public void ABuiltVersionRecalculatesTheNormalsOfTheHalvesItsAnimationsMove()
    {
        const int count = 40; var vertices = new Vector3[count]; for (int i = 0; i < count; i++) vertices[i] = new Vector3(i, i % 2, 0);
        var mesh = Own(new Mesh { vertices = vertices, normals = Enumerable.Repeat(Vector3.up, count).ToArray(), triangles = new[] { 0, 1, 2 } });
        var moved = new Vector3[count]; moved[0] = Vector3.up; var stray = Enumerable.Repeat(Vector3.right, count).ToArray(); var own = new Vector3[count]; own[0] = Vector3.right;
        mesh.AddBlendShapeFrame("lats flex", 100, moved, own, null); mesh.AddBlendShapeFrame("lats flex left", 100, moved, stray, null);
        mesh.AddBlendShapeFrame("smile", 100, moved, stray, null); mesh.AddBlendShapeFrame("unused flex right", 100, moved, stray, null);
        var model = Own(new GameObject("Version model")); Child(model.transform, "Body").gameObject.AddComponent<SkinnedMeshRenderer>().sharedMesh = mesh;
        var clip = Own(new AnimationClip()); foreach (string shape in new[] { "lats flex left", "smile" }) clip.SetCurve("Body", typeof(SkinnedMeshRenderer), "blendShape." + shape, AnimationCurve.Constant(0, 1, 100));
        var controller = Own(new UnityEditor.Animations.AnimatorController()); controller.AddLayer("Flex"); controller.AddMotion(clip);
        var logic = Own(new GameObject("mcb logic")); logic.AddComponent<Animator>().runtimeAnimatorController = controller;
        var chosen = new List<MeshBlendshapeSelection> { new MeshBlendshapeSelection { mesh = "Body", names = new List<string> { "lats flex" } } };

        // "smile" ships without normals, whatever the model gives it: it shades as the body does.
        Assert.That(DynamicNormalsService.WithAnimated(chosen, logic, model, null).Single().names, Is.EqualTo(new[] { "lats flex", "lats flex left" }));
        Assert.That(chosen[0].names, Is.EqualTo(new[] { "lats flex" }), "the creator's own selection stays");
        Assert.That(DynamicNormalsService.WithAnimated(null, logic, model, null), Is.Empty, "a version without recalculated normals keeps its own");
    }
    private static void Lock(GameObject avatar) => throw new InvalidOperationException("The controller is read-only.");

    private Mesh MakeMesh() => Own(new Mesh { vertices = new Vector3[3], triangles = new[] { 0, 1, 2 } });
    private static Transform Child(Transform parent, string name) { var t = new GameObject(name).transform; t.SetParent(parent, false); return t; }
    private static VersionCustomization Configuration(string earsClip = "0123456789abcdef0123456789abcdef") => new VersionCustomization { modes = new ModeConfiguration
    {
        categories = new List<ModeCategory> { ModeCategory.Genre(), ModeCategory.Body() },
        options = new List<ModeOption>
        {
            new ModeOption { id = "male", label = "Male", category = "genre", enabledByDefault = true, gameObjects = new List<ModeGameObject> { new ModeGameObject { path = "Physics", active = false } } },
            new ModeOption { id = "female", label = "Female", category = "genre", blendshapes = new List<ModeBlendshape> { new ModeBlendshape { mesh = "Body", name = "ulti female", value = 100 } },
                gameObjects = new List<ModeGameObject> { new ModeGameObject { path = "Physics", active = true } } },
            new ModeOption { id = "dogears", label = "Dog ears", category = "body", animations = new List<string> { earsClip } },
        }
    } };
}
