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
