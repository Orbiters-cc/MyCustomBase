using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

public class McbLogicHealthTests
{
    private readonly List<Object> owned = new List<Object>();
    private readonly List<string> tempAssets = new List<string>();
    private TestUndoSandbox sandbox;

    [SetUp]
    public void SetUp() => sandbox = TestUndoSandbox.Begin();

    [TearDown]
    public void TearDown()
    {
        foreach (var obj in owned.AsEnumerable().Reverse())
            if (obj != null) Object.DestroyImmediate(obj);
        owned.Clear();
        foreach (string path in tempAssets)
            if (!string.IsNullOrEmpty(path)) AssetDatabase.DeleteAsset(path);
        tempAssets.Clear();
        sandbox.End();
    }

    [Test]
    public void MissingLogicRootStopsBuildWithGuidedMessageAndRefusalLeavesAvatarIntact()
    {
        bool shown = McbBuildSteps.ShowFailures;
        McbBuildSteps.ShowFailures = false;
        try
        {
            var (root, owner, _) = BuildAvatar("MissingLogicAvatar", includeLogic: false);
            var userProp = Child(root.transform, "UserCustomHat").gameObject;
            ModeService.Choice(owner);
            EnableModes(owner, "female");

            var report = McbLogicHealth.Inspect(owner, root.transform, enabledOnly: true);
            Assert.That(report.Kind, Is.EqualTo(LogicRootIssueKind.MissingRoot));
            Assert.That(report.CanAutoRestore, Is.True);
            Assert.That(report.IsAmbiguous, Is.False);
            Assert.That(report.AffectedModes, Contains.Item("Female"));

            // Refusal leaves the avatar untouched.
            int childrenBefore = root.transform.childCount;
            var refused = McbLogicHealth.RestoreMissingLogic(owner, MakeLogicPrefabAsset(), root.transform, allowRepair: false);
            Assert.That(refused.Refused, Is.True);
            Assert.That(refused.Repaired, Is.False);
            Assert.That(root.transform.childCount, Is.EqualTo(childrenBefore));
            Assert.That(root.transform.Find("mcb logic"), Is.Null);
            Assert.That(userProp.transform.parent, Is.SameAs(root.transform));

            // Build stops cleanly via AvatarProblemException (no MCB error log) and names the affected mode.
            LogAssert.Expect(LogType.Log, new System.Text.RegularExpressions.Regex("The build stopped while MCB was reading the custom base's settings.*mcb logic.*Female.*Restore MCB logic"));
            Assert.That(McbBuildSteps.Run(VersionCustomizationBuild.Capture, root), Is.False);
            LogAssert.NoUnexpectedReceived();
        }
        finally { McbBuildSteps.ShowFailures = shown; }
    }

    [Test]
    public void RenamedLogicRootIsAmbiguousNamesModeAndRefusesOverwrite()
    {
        bool shown = McbBuildSteps.ShowFailures;
        McbBuildSteps.ShowFailures = false;
        try
        {
            var (root, owner, logic) = BuildAvatar("RenamedLogicAvatar", includeLogic: true);
            logic.name = "My Renamed Logic";
            EnableModes(owner, "female");

            var report = McbLogicHealth.Inspect(owner, root.transform, enabledOnly: true);
            Assert.That(report.Kind, Is.EqualTo(LogicRootIssueKind.RenamedRoot));
            Assert.That(report.IsAmbiguous, Is.True);
            Assert.That(report.CanAutoRestore, Is.False);
            Assert.That(report.AffectedModes, Contains.Item("Female"));
            Assert.That(report.RenamedCandidates, Contains.Item("My Renamed Logic"));

            // Targeted repair refuses on ambiguity and leaves the renamed object intact.
            int childrenBefore = root.transform.childCount;
            var repair = McbLogicHealth.RestoreMissingLogic(owner, MakeLogicPrefabAsset(), root.transform, allowRepair: true);
            Assert.That(repair.Refused, Is.True);
            Assert.That(repair.Ambiguous, Is.True);
            Assert.That(repair.Repaired, Is.False);
            StringAssert.Contains("Female", repair.Message);
            Assert.That(root.transform.childCount, Is.EqualTo(childrenBefore));
            Assert.That(root.transform.Find("My Renamed Logic"), Is.SameAs(logic.transform));
            Assert.That(root.transform.Find("mcb logic"), Is.Null);

            // Build still stops cleanly with the affected mode named.
            LogAssert.Expect(LogType.Log, new System.Text.RegularExpressions.Regex("My Renamed Logic.*Female"));
            Assert.That(McbBuildSteps.Run(VersionCustomizationBuild.Capture, root), Is.False);
            LogAssert.NoUnexpectedReceived();
        }
        finally { McbBuildSteps.ShowFailures = shown; }
    }

    [Test]
    public void DuplicateLogicRootIsAmbiguousNamesModeAndLeavesOriginalsIntact()
    {
        bool shown = McbBuildSteps.ShowFailures;
        McbBuildSteps.ShowFailures = false;
        try
        {
            var (root, owner, logic1) = BuildAvatar("DuplicateLogicAvatar", includeLogic: true);
            var logic2 = Child(root.transform, MCBLogicPrefabService.LogicRootName).gameObject;
            var userMarker = Child(logic2.transform, "UserMarker").gameObject;
            EnableModes(owner, "female");

            var report = McbLogicHealth.Inspect(owner, root.transform, enabledOnly: true);
            Assert.That(report.Kind, Is.EqualTo(LogicRootIssueKind.DuplicateRoot));
            Assert.That(report.IsAmbiguous, Is.True);
            Assert.That(report.CanAutoRestore, Is.False);
            Assert.That(report.AffectedModes, Contains.Item("Female"));

            var repair = McbLogicHealth.RestoreMissingLogic(owner, MakeLogicPrefabAsset(), root.transform, allowRepair: true);
            Assert.That(repair.Refused, Is.True);
            Assert.That(repair.Ambiguous, Is.True);
            Assert.That(repair.Repaired, Is.False);
            StringAssert.Contains("Female", repair.Message);
            Assert.That(McbLogicHealth.DirectLogicRoots(root.transform).Count, Is.EqualTo(2));
            Assert.That(logic1 != null && logic2 != null && userMarker != null, Is.True, "Original duplicate objects remain untouched.");

            LogAssert.Expect(LogType.Log, new System.Text.RegularExpressions.Regex("[Ff]ound 2 'mcb logic'.*Female"));
            Assert.That(McbBuildSteps.Run(VersionCustomizationBuild.Capture, root), Is.False);
            LogAssert.NoUnexpectedReceived();
        }
        finally { McbBuildSteps.ShowFailures = shown; }
    }

    [Test]
    public void DisabledOptionWithMissingLogicTargetDoesNotBlockBuildWhileEnabledOptionStillBlocks()
    {
        bool shown = McbBuildSteps.ShowFailures;
        McbBuildSteps.ShowFailures = false;
        try
        {
            // Male does not require mcb logic/Dynamics/BreastPhysics_female; Female (disabled) and OptionalTailPhysics (disabled) do.
            var (root, owner, _) = BuildAvatar("DisabledOptionAvatar", includeLogic: false, maleReferencesPhysics: false);
            var controller = Own(new AnimatorController());
            controller.AddLayer("Base");
            root.AddComponent<Animator>().runtimeAnimatorController = controller;
            EnableModes(owner, "male");

            Assert.That(McbBuildSteps.Run(VersionCustomizationBuild.Capture, root), Is.True,
                "Missing targets belonging only to disabled options must not block the build.");
            Assert.That(McbBuildSteps.Run(VersionCustomizationBuild.Lock, root), Is.True);
            LogAssert.NoUnexpectedReceived();

            // Enabling the optional mode whose logic target is missing MUST block validation (never silently ignored).
            var (root2, owner2, _) = BuildAvatar("EnabledOptionalAvatar", includeLogic: false, maleReferencesPhysics: false);
            EnableModes(owner2, "male", "tailphys");
            LogAssert.Expect(LogType.Log, new System.Text.RegularExpressions.Regex("mcb logic.*Tail physics"));
            Assert.That(McbBuildSteps.Run(VersionCustomizationBuild.Capture, root2), Is.False,
                "Missing targets on enabled modes must never be silently ignored.");
            LogAssert.NoUnexpectedReceived();
        }
        finally { McbBuildSteps.ShowFailures = shown; }
    }

    [Test]
    public void TargetedRepairRestoresMissingRootAndAllowsBuildWithIntendedPhysics()
    {
        var (root, owner, _) = BuildAvatar("RepairMissingRootAvatar", includeLogic: false);
        var userAccessory = Child(root.transform, "UserScarf").gameObject;
        var controller = Own(new AnimatorController());
        controller.AddLayer("Base");
        root.AddComponent<Animator>().runtimeAnimatorController = controller;
        EnableModes(owner, "female");

        var prefab = MakeLogicPrefabAsset();
        var repair = McbLogicHealth.RestoreMissingLogic(owner, prefab, root.transform, allowRepair: true);

        Assert.That(repair.Repaired, Is.True);
        Assert.That(repair.Refused, Is.False);
        Assert.That(userAccessory != null && userAccessory.transform.parent == root.transform, Is.True, "User avatar edits stay intact.");
        var physics = root.transform.Find("mcb logic/Dynamics/BreastPhysics_female");
        Assert.That(physics, Is.Not.Null);
        Assert.That(physics.gameObject.activeSelf, Is.True, "Female mode enables BreastPhysics_female right after repair.");

        // Full build now succeeds and locks BreastPhysics_female ON.
        Assert.That(McbBuildSteps.Run(VersionCustomizationBuild.Capture, root), Is.True);
        Assert.That(McbBuildSteps.Run(VersionCustomizationBuild.Lock, root), Is.True);
        Assert.That(McbBuildSteps.Run(VersionCustomizationBuild.Apply, root), Is.True);
        var built = (AnimatorController)root.GetComponent<Animator>().runtimeAnimatorController;
        var lockedClip = built.animationClips.Single(c => c.name == "MCB Modes");
        var curve = AnimationUtility.GetEditorCurve(lockedClip,
            EditorCurveBinding.FloatCurve("mcb logic/Dynamics/BreastPhysics_female", typeof(GameObject), "m_IsActive"));
        Assert.That(curve, Is.Not.Null);
        Assert.That(curve.Evaluate(0.5f), Is.EqualTo(1f).Within(1e-4));
        Assert.That(physics.gameObject.activeSelf, Is.True);
    }

    [Test]
    public void TargetedRepairRestoresOnlyMissingChildWhilePreservingUserEditsInsideLogicRoot()
    {
        var (root, owner, logic) = BuildAvatar("RepairMissingChildAvatar", includeLogic: true);
        var userNoteInsideLogic = Child(logic.transform, "UserCustomSettings").gameObject;
        var userColliderInsideDynamics = Child(logic.transform.Find("Dynamics"), "UserCustomCollider").gameObject;
        Object.DestroyImmediate(logic.transform.Find("Dynamics/BreastPhysics_female").gameObject);

        var controller = Own(new AnimatorController());
        controller.AddLayer("Base");
        root.AddComponent<Animator>().runtimeAnimatorController = controller;
        EnableModes(owner, "female");

        var report = McbLogicHealth.Inspect(owner, root.transform, enabledOnly: true);
        Assert.That(report.Kind, Is.EqualTo(LogicRootIssueKind.MissingTargets));
        Assert.That(report.CanAutoRestore, Is.True);
        Assert.That(report.MissingPaths, Contains.Item("mcb logic/Dynamics/BreastPhysics_female"));

        var repair = McbLogicHealth.RestoreMissingLogic(owner, MakeLogicPrefabAsset(), root.transform, allowRepair: true);
        Assert.That(repair.Repaired, Is.True);
        Assert.That(root.transform.Find("mcb logic/UserCustomSettings"), Is.SameAs(userNoteInsideLogic.transform),
            "Existing user objects under mcb logic must be preserved.");
        Assert.That(root.transform.Find("mcb logic/Dynamics/UserCustomCollider"), Is.SameAs(userColliderInsideDynamics.transform),
            "Existing user objects inside mcb logic/Dynamics must be preserved.");
        var restoredPhysics = root.transform.Find("mcb logic/Dynamics/BreastPhysics_female");
        Assert.That(restoredPhysics, Is.Not.Null);
        Assert.That(restoredPhysics.gameObject.activeSelf, Is.True);

        Assert.That(McbBuildSteps.Run(VersionCustomizationBuild.Capture, root), Is.True);
        Assert.That(McbBuildSteps.Run(VersionCustomizationBuild.Lock, root), Is.True);
        Assert.That(restoredPhysics.gameObject.activeSelf, Is.True);
    }

    private (GameObject root, MyCustomBase owner, GameObject logic) BuildAvatar(string name, bool includeLogic, bool maleReferencesPhysics = true)
    {
        var root = Own(new GameObject(name));
        var owner = root.AddComponent<MyCustomBase>();
        var mesh = Own(new Mesh { vertices = new Vector3[3], triangles = new[] { 0, 1, 2 } });
        mesh.AddBlendShapeFrame("ulti female", 100, new Vector3[3], new Vector3[3], new Vector3[3]);
        var body = Child(root.transform, "Body").gameObject.AddComponent<SkinnedMeshRenderer>();
        body.sharedMesh = mesh;

        GameObject logic = null;
        if (includeLogic)
        {
            logic = Child(root.transform, MCBLogicPrefabService.LogicRootName).gameObject;
            var dynamics = Child(logic.transform, "Dynamics");
            Child(dynamics, "BreastPhysics_female").gameObject.SetActive(false);
            Child(dynamics, "TailPhysics").gameObject.SetActive(false);
            Child(logic.transform, MCBLogicPrefabService.TargetBonesName);
        }

        var male = new ModeOption { id = "male", label = "Male", category = "genre", enabledByDefault = true };
        if (maleReferencesPhysics)
            male.gameObjects.Add(new ModeGameObject { path = "mcb logic/Dynamics/BreastPhysics_female", active = false });
        var female = new ModeOption
        {
            id = "female", label = "Female", category = "genre",
            blendshapes = new List<ModeBlendshape> { new ModeBlendshape { mesh = "Body", name = "ulti female", value = 100 } },
            gameObjects = new List<ModeGameObject> { new ModeGameObject { path = "mcb logic/Dynamics/BreastPhysics_female", active = true } },
        };
        var tailPhys = new ModeOption
        {
            id = "tailphys", label = "Tail physics", category = "body",
            gameObjects = new List<ModeGameObject> { new ModeGameObject { path = "mcb logic/Dynamics/TailPhysics", active = true } },
        };

        owner.appliedCustomBaseAssetId = 77;
        owner.appliedCustomBaseVersionString = "1.0.0";
        owner.appliedCustomization = new VersionCustomization
        {
            modes = new ModeConfiguration
            {
                categories = new List<ModeCategory> { ModeCategory.Genre(), ModeCategory.Body() },
                options = new List<ModeOption> { male, female, tailPhys },
            }
        };
        return (root, owner, logic);
    }

    private GameObject MakeLogicPrefabAsset()
    {
        var temp = new GameObject(MCBLogicPrefabService.LogicRootName);
        var dynamics = Child(temp.transform, "Dynamics");
        Child(dynamics, "BreastPhysics_female").gameObject.SetActive(false);
        Child(dynamics, "TailPhysics").gameObject.SetActive(false);
        Child(temp.transform, MCBLogicPrefabService.TargetBonesName);
        string path = "Assets/MCBLogicHealthTest_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".prefab";
        var prefab = PrefabUtility.SaveAsPrefabAsset(temp, path);
        Object.DestroyImmediate(temp);
        tempAssets.Add(path);
        return prefab;
    }

    private static void EnableModes(MyCustomBase owner, params string[] ids)
    {
        owner.modeChoices.Clear();
        owner.modeChoices.Add(new ModeChoice
        {
            assetId = owner.appliedCustomBaseAssetId,
            enabled = ids.ToList(),
            known = owner.appliedCustomization.modes.options.Select(o => o.id).ToList(),
        });
    }

    private T Own<T>(T value) where T : Object { owned.Add(value); return value; }
    private static Transform Child(Transform parent, string name) { var t = new GameObject(name).transform; t.SetParent(parent, false); return t; }
}
