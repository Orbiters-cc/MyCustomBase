using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

/// <summary>
/// What MCB now says and does for causes found in Orbiters' issue reports (December 2026): slider defaults with fewer
/// saved values than sliders, a rig the version's logic cannot follow, UltiPaw's objects next to MCB's, a material that
/// cannot take veins, a base model that is not the original.
/// </summary>
public sealed class ProductionIssueFixTests
{
    private const string Folder = "Assets/McbIssueTests";
    private readonly List<Object> owned = new List<Object>();

    [SetUp] public void Begin()
    {
        if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", "McbIssueTests");
    }

    [TearDown] public void End()
    {
        foreach (var o in owned) if (o != null) Object.DestroyImmediate(o);
        owned.Clear();
        AssetDatabase.DeleteAsset(Folder);
    }

    private T Own<T>(T o) where T : Object { owned.Add(o); return o; }

    // ---- 4. "Set to Default Values" with fewer saved values than sliders (NullReference / out of bounds) ----

    [Test] public void DefaultValuesGrowTheSavedValuesAndPassOverEmptyEntries()
    {
        var owner = Own(new GameObject("Avatar")).AddComponent<MyCustomBase>();
        var serialized = new SerializedObject(owner);
        var values = serialized.FindProperty("blendShapeValues");
        values.arraySize = 1;
        var entries = new[]
        {
            new CustomBlendshapeEntry { name = "Muscles", defaultValue = "40" },
            null,
            new CustomBlendshapeEntry { name = "Chest", defaultValue = "12.5" },
        };
        var applied = new List<string>();

        BlendshapeDrawer.WriteDefaultValues(values, entries, (name, value) => { applied.Add(name + "=" + value); return true; });

        Assert.AreEqual(3, values.arraySize);
        Assert.AreEqual(40f, values.GetArrayElementAtIndex(0).floatValue);
        Assert.AreEqual(12.5f, values.GetArrayElementAtIndex(2).floatValue);
        CollectionAssert.AreEqual(new[] { "Muscles=40", "Chest=12.5" }, applied);
        Assert.DoesNotThrow(() => BlendshapeDrawer.WriteDefaultValues(null, entries, (name, value) => true));
    }

    // ---- 7. A rig the version's logic cannot follow (raw VRCFury "Chest bone ... not humanoid") ----

    private GameObject Avatar(bool humanoid, bool chest)
    {
        var root = Own(new GameObject("Avatar"));
        var bones = new Dictionary<string, Transform>();
        void Add(string bone, string parent, Vector3 position)
        {
            var t = new GameObject(bone).transform;
            t.SetParent(parent == null ? root.transform : bones[parent], false);
            t.localPosition = position;
            bones[bone] = t;
        }
        Add("Armature", null, Vector3.zero);
        Add("Hips", "Armature", new Vector3(0, 1, 0)); Add("Spine", "Hips", new Vector3(0, .1f, 0)); Add("Chest", "Spine", new Vector3(0, .15f, 0));
        Add("Neck", "Chest", new Vector3(0, .24f, 0)); Add("Head", "Neck", new Vector3(0, .08f, 0));
        foreach (var side in new[] { "L", "R" })
        {
            float x = side == "L" ? -1 : 1;
            Add("Shoulder" + side, "Chest", new Vector3(.05f * x, .15f, 0));
            Add("UpperArm" + side, "Shoulder" + side, new Vector3(.1f * x, 0, 0)); Add("LowerArm" + side, "UpperArm" + side, new Vector3(.25f * x, 0, 0));
            Add("Hand" + side, "LowerArm" + side, new Vector3(.25f * x, 0, 0));
            Add("UpperLeg" + side, "Hips", new Vector3(.1f * x, -.05f, 0)); Add("LowerLeg" + side, "UpperLeg" + side, new Vector3(0, -.45f, 0));
            Add("Foot" + side, "LowerLeg" + side, new Vector3(0, -.45f, 0));
        }
        var animator = root.AddComponent<Animator>();
        if (!humanoid) return root;
        var map = new Dictionary<string, string>
        {
            ["Hips"] = "Hips", ["Spine"] = "Spine", ["Neck"] = "Neck", ["Head"] = "Head",
            ["LeftUpperArm"] = "UpperArmL", ["LeftLowerArm"] = "LowerArmL", ["LeftHand"] = "HandL",
            ["RightUpperArm"] = "UpperArmR", ["RightLowerArm"] = "LowerArmR", ["RightHand"] = "HandR",
            ["LeftUpperLeg"] = "UpperLegL", ["LeftLowerLeg"] = "LowerLegL", ["LeftFoot"] = "FootL",
            ["RightUpperLeg"] = "UpperLegR", ["RightLowerLeg"] = "LowerLegR", ["RightFoot"] = "FootR",
        };
        if (chest) map["Chest"] = "Chest";
        var description = new HumanDescription
        {
            human = map.Select(pair => new HumanBone { humanName = pair.Key, boneName = pair.Value, limit = new HumanLimit { useDefaultValues = true } }).ToArray(),
            skeleton = root.GetComponentsInChildren<Transform>(true).Select(t => new SkeletonBone { name = t.name, position = t.localPosition, rotation = t.localRotation, scale = t.localScale }).ToArray(),
            upperArmTwist = .5f, lowerArmTwist = .5f, upperLegTwist = .5f, lowerLegTwist = .5f, armStretch = .05f, legStretch = .05f,
        };
        animator.avatar = Own(AvatarBuilder.BuildHumanAvatar(root, description));
        Assert.IsTrue(animator.avatar.isHuman);
        return root;
    }

    // A version logic as UltiPaw's were made: a "Target Bones/chest" proxy linked to the avatar's humanoid Chest.
    private Transform Logic(Transform avatar, string name, bool humanoidLink, string path = "Armature/Hips/Spine/Chest")
    {
        var logic = new GameObject(name).transform; logic.SetParent(avatar, false);
        var targets = new GameObject(MCBLogicPrefabService.TargetBonesName).transform; targets.SetParent(logic, false);
        var proxy = new GameObject("chest"); proxy.transform.SetParent(targets, false);
        var component = VRCFuryService.Instance.AddArmatureLink(proxy, path);
        if (component == null) Assert.Ignore("VRCFury is not in this project.");
        if (humanoidLink)
        {
            var content = component.GetType().GetField("content").GetValue(component);
            var link = ((System.Collections.IList)content.GetType().GetField("linkTo").GetValue(content))[0];
            link.GetType().GetField("useBone").SetValue(link, true);
            link.GetType().GetField("bone").SetValue(link, HumanBodyBones.Chest);
        }
        return logic;
    }

    [Test] public void ARigThatIsNotHumanoidIsSaidBeforeTheBuildStops()
    {
        var avatar = Avatar(humanoid: false, chest: true);
        var logic = Logic(avatar.transform, McbAvatarChecks.OldLogicName, humanoidLink: true);

        var problems = McbAvatarChecks.RigProblems(avatar.transform, logic);

        Assert.AreEqual(1, problems.Count);
        StringAssert.Contains("not set to Humanoid", problems[0]);
        StringAssert.Contains("Rig > Animation Type to Humanoid", problems[0]);
        var thrown = Assert.Throws<AvatarProblemException>(() => McbAvatarChecks.CheckRig(avatar));
        StringAssert.Contains("Chest", thrown.Message);
        StringAssert.Contains("checking your avatar's rig", McbBuildSteps.Failure(nameof(McbAvatarChecks.CheckRig), thrown));
    }

    [Test] public void ARigToFixStopsTheBuildWithoutAnErrorReport()
    {
        var avatar = Avatar(humanoid: false, chest: true);
        Logic(avatar.transform, McbAvatarChecks.OldLogicName, humanoidLink: true);
        bool shown = McbBuildSteps.ShowFailures;
        McbBuildSteps.ShowFailures = false;
        try
        {
            // Said at Info level (the console and the report trail), never an exception or an error: only the expected line.
            LogAssert.Expect(LogType.Log, new System.Text.RegularExpressions.Regex("The build stopped while MCB was checking your avatar's rig.*Rig > Animation Type to Humanoid.*once the rig is fixed"));
            Assert.That(McbBuildSteps.Run(McbAvatarChecks.CheckRig, avatar), Is.False);
            LogAssert.NoUnexpectedReceived();
        }
        finally { McbBuildSteps.ShowFailures = shown; }
    }

    [Test] public void AHumanoidWithoutAChestIsSaidWithWhatToMap()
    {
        var avatar = Avatar(humanoid: true, chest: false);
        var logic = Logic(avatar.transform, MCBLogicPrefabService.LogicRootName, humanoidLink: true);
        // As with a VRCFury that has no bone fallbacks: there a missing Chest stops its build.
        var fallbacks = McbAvatarChecks.FallbacksMethod;
        McbAvatarChecks.FallbacksMethod = null;
        List<string> problems;
        try { problems = McbAvatarChecks.RigProblems(avatar.transform, logic); }
        finally { McbAvatarChecks.FallbacksMethod = fallbacks; }

        Assert.AreEqual(1, problems.Count);
        StringAssert.Contains("has no Chest bone", problems[0]);
        StringAssert.Contains("Rig > Configure", problems[0]);
    }

    [Test] public void AHumanoidWithoutAChestBuildsWhereVrcFuryFallsBackToTheSpine()
    {
        // VRCFury's Armature Link tries Spine, then Hips, when the rig has no Chest: MCB must not stop that build.
        if (McbAvatarChecks.FallbacksMethod == null) Assert.Ignore("This VRCFury has no bone fallbacks.");
        var avatar = Avatar(humanoid: true, chest: false);
        var logic = Logic(avatar.transform, MCBLogicPrefabService.LogicRootName, humanoidLink: true);
        // A plain humanoid link (no offset path under the bone): the one VRCFury gives fallbacks to.
        var component = logic.GetComponentsInChildren<Component>(true).First(c => c != null && c.GetType().FullName == "VF.Model.VRCFury");
        var content = component.GetType().GetField("content").GetValue(component);
        var link = ((System.Collections.IList)content.GetType().GetField("linkTo").GetValue(content))[0];
        link.GetType().GetField("offset").SetValue(link, "");

        CollectionAssert.IsEmpty(McbAvatarChecks.RigProblems(avatar.transform, logic));
        Assert.DoesNotThrow(() => McbAvatarChecks.CheckRig(avatar));
    }

    [Test] public void ALogicLeftOutOfBuildsIsNotChecked()
    {
        // VRCFury removes EditorOnly objects before it reads their links: an old logic tagged so never stops a build.
        var avatar = Avatar(humanoid: false, chest: true);
        var logic = Logic(avatar.transform, McbAvatarChecks.OldLogicName, humanoidLink: true);
        logic.gameObject.tag = "EditorOnly";

        Assert.DoesNotThrow(() => McbAvatarChecks.CheckRig(avatar));
    }

    [Test] public void ARigWithTheBonesTheLogicFollowsPasses()
    {
        var humanoid = Avatar(humanoid: true, chest: true);
        CollectionAssert.IsEmpty(McbAvatarChecks.RigProblems(humanoid.transform, Logic(humanoid.transform, MCBLogicPrefabService.LogicRootName, humanoidLink: true)));
        Assert.DoesNotThrow(() => McbAvatarChecks.CheckRig(humanoid));

        // MCB's own logic follows bone paths: a Generic rig that has them is fine.
        var generic = Avatar(humanoid: false, chest: true);
        CollectionAssert.IsEmpty(McbAvatarChecks.RigProblems(generic.transform, Logic(generic.transform, MCBLogicPrefabService.LogicRootName, humanoidLink: false)));
    }

    [Test] public void ABonePathTheAvatarLacksIsNamed()
    {
        var avatar = Avatar(humanoid: false, chest: true);
        var logic = Logic(avatar.transform, MCBLogicPrefabService.LogicRootName, humanoidLink: false, path: "Armature/Hips/Spine/ChestUp");

        var problems = McbAvatarChecks.RigProblems(avatar.transform, logic);

        Assert.AreEqual(1, problems.Count);
        StringAssert.Contains("'Armature/Hips/Spine/ChestUp'", problems[0]);
    }

    // A version whose own skeleton adds a weighted bone (or moves a joint) and whose logic follows it: before the install the
    // avatar has not got it, the version brings it. Only a bone nothing brings stops the install.
    [Test] public void ABoneTheVersionBringsIsNoProblemBeforeItsInstall()
    {
        var avatar = Avatar(humanoid: false, chest: true);
        var added = Logic(avatar.transform, MCBLogicPrefabService.LogicRootName, humanoidLink: false, path: "Armature/Hips/Spine/Chest/ChestJiggle");
        var payload = Own(ScriptableObject.CreateInstance<NativeMeshPayloadAsset>());
        payload.renderers.Add(new NativeMeshPayloadRenderer
        {
            avatarPath = "Body", rootBonePath = "Armature/Hips",
            bonePaths = new List<string> { "Armature/Hips/Spine/Chest/ChestJiggle", "Armature/Hips/Spine/Tail" }
        });
        var brought = NativeMeshPayloadService.BonePathsOf(payload);
        CollectionAssert.IsSubsetOf(new[] { "Armature/Hips/Spine/Chest/ChestJiggle", "Armature/Hips/Spine/Tail", "Armature/Hips/Spine", "Armature" }, brought,
            "the bones it weights and every parent");

        CollectionAssert.IsNotEmpty(McbAvatarChecks.RigProblems(avatar.transform, added), "without the version, the bone is missing");
        CollectionAssert.IsEmpty(McbAvatarChecks.RigProblems(avatar.transform, added, brought), "an added bone");

        // A joint the version moves: "Tail" under the Hips on the avatar, under the Spine once the version is on.
        new GameObject("Tail").transform.SetParent(avatar.transform.Find("Armature/Hips"), false);
        var moved = Logic(avatar.transform, MCBLogicPrefabService.LogicRootName, humanoidLink: false, path: "Armature/Hips/Spine/Tail");
        CollectionAssert.IsEmpty(McbAvatarChecks.RigProblems(avatar.transform, moved, brought), "a moved joint");

        var absent = Logic(avatar.transform, MCBLogicPrefabService.LogicRootName, humanoidLink: false, path: "Armature/Hips/Spine/Wing");
        var problems = McbAvatarChecks.RigProblems(avatar.transform, absent, brought);
        Assert.AreEqual(1, problems.Count, "a bone neither the avatar nor the version has");
        StringAssert.Contains("'Armature/Hips/Spine/Wing'", problems[0]);
    }

    // An optional part of the logic left out of builds (tagged EditorOnly under an ordinary logic) never stops anything; a
    // genuine problem beside it still does.
    [Test] public void ALinkLeftOutOfBuildsInsideTheLogicIsNotChecked()
    {
        var avatar = Avatar(humanoid: false, chest: true);
        var logic = Logic(avatar.transform, MCBLogicPrefabService.LogicRootName, humanoidLink: false, path: "Armature/Hips/Spine/Chest");
        var targets = logic.Find(MCBLogicPrefabService.TargetBonesName);
        var optional = new GameObject("optional proxy"); optional.transform.SetParent(targets, false);
        optional.tag = "EditorOnly";
        var inner = new GameObject("ear"); inner.transform.SetParent(optional.transform, false);
        VRCFuryService.Instance.AddArmatureLink(inner, "Armature/Hips/Spine/Chest/Neck/Head/EarLeft");

        CollectionAssert.IsEmpty(McbAvatarChecks.RigProblems(avatar.transform, logic), "the left-out link is never applied");
        Assert.DoesNotThrow(() => McbAvatarChecks.CheckRig(avatar));

        var genuine = new GameObject("tail"); genuine.transform.SetParent(targets, false);
        VRCFuryService.Instance.AddArmatureLink(genuine, "Armature/Hips/Tail");
        var problems = McbAvatarChecks.RigProblems(avatar.transform, logic);
        Assert.AreEqual(1, problems.Count);
        StringAssert.Contains("'Armature/Hips/Tail'", problems[0]);
        StringAssert.DoesNotContain("EarLeft", problems[0]);
        Assert.Throws<AvatarProblemException>(() => McbAvatarChecks.CheckRig(avatar));
    }

    // An install stopped before anything changed for a bone the avatar lacks: shown to the person, never an error report
    // carrying their bone names (the outer install handler logged it as an unexpected error).
    [Test] public void AnInstallStoppedForTheRigIsNoErrorReport()
    {
        var logged = new List<LogType>();
        void Logged(string message, string stack, LogType type) => logged.Add(type);
        MCBLogger.IssueLogged += Logged;
        int level = MCBLogger.IssueMinLevel;
        MCBLogger.IssueMinLevel = 1;
        try
        {
            VersionActions.LogApplyOrResetFailure("Apply", "1.0.0", false, new AvatarProblemException("This version's logic follows 'Armature/Hips/Wing', which is not on your avatar."));
            CollectionAssert.DoesNotContain(logged, LogType.Error, "a rig to fix is not MCB's error");
            CollectionAssert.DoesNotContain(logged, LogType.Exception);
            logged.Clear();
            LogAssert.ignoreFailingMessages = true;
            VersionActions.LogApplyOrResetFailure("Apply", "1.0.0", false, new InvalidOperationException("broken"));
            CollectionAssert.Contains(logged, LogType.Error, "MCB's own failure stays a report");
        }
        finally
        {
            LogAssert.ignoreFailingMessages = false;
            MCBLogger.IssueLogged -= Logged;
            MCBLogger.IssueMinLevel = level;
        }
    }

    // ---- 8. UltiPaw's objects next to MCB's ("ultipaw sliders" + "mcb sliders": VRCFury refuses the upload) ----

    private static GameObject Child(GameObject parent, string name)
    {
        var child = new GameObject(name); child.transform.SetParent(parent.transform, false); return child;
    }

    [Test] public void UltiPawObjectsNextToMcbsOwnAreLeftOutOfTheBuildAndSaid()
    {
        var avatar = Own(new GameObject("Avatar"));
        Child(avatar, "ultipaw sliders"); Child(avatar, VRCFuryService.SLIDERS_GAMEOBJECT_NAME);
        Child(avatar, "ultipaw logic"); Child(avatar, MCBLogicPrefabService.LogicRootName);
        var said = new List<string>();
        void Listen(string message, string stack, LogType type) { if (type == LogType.Warning) said.Add(message); }
        int level = MCBLogger.IssueMinLevel;
        MCBLogger.IssueMinLevel = 1;
        MCBLogger.IssueLogged += Listen;
        try { McbAvatarChecks.LeaveOutUltiPawLeftovers(avatar); }
        finally { MCBLogger.IssueLogged -= Listen; MCBLogger.IssueMinLevel = level; }

        CollectionAssert.AreEquivalent(new[] { VRCFuryService.SLIDERS_GAMEOBJECT_NAME, MCBLogicPrefabService.LogicRootName },
            avatar.transform.Cast<Transform>().Select(t => t.name).ToArray());
        Assert.AreEqual(1, said.Count);
        StringAssert.Contains("“ultipaw logic” and “ultipaw sliders”", said[0]);
    }

    [Test] public void AnUltiPawInstallWithoutMcbsOwnIsLeftAlone()
    {
        var avatar = Own(new GameObject("Avatar"));
        Child(avatar, "ultipaw sliders"); Child(avatar, "ultipaw logic");

        CollectionAssert.IsEmpty(McbAvatarChecks.UltiPawLeftovers(avatar.transform), "Still the avatar's install: nothing to leave out.");
        Assert.AreEqual(2, McbAvatarChecks.UltiPawLeftovers(avatar.transform, all: true).Count, "An install that brings MCB's own replaces them.");
    }

    [Test] public void TheWindowsRemoveButtonTakesThemOffWithUndo()
    {
        var avatar = Own(new GameObject("Avatar"));
        Child(avatar, "UltiPaw Sliders"); Child(avatar, VRCFuryService.SLIDERS_GAMEOBJECT_NAME);
        var leftovers = McbAvatarChecks.UltiPawLeftovers(avatar.transform);
        StringAssert.Contains("from UltiPaw, MCB's earlier version", McbAvatarChecks.LeftoversNotice(leftovers));

        Undo.IncrementCurrentGroup();
        Assert.AreEqual(1, McbAvatarChecks.RemoveUltiPawLeftovers(avatar.transform));
        Assert.IsNull(avatar.transform.Find("UltiPaw Sliders"));
        Undo.PerformUndo();
        Assert.IsNotNull(avatar.transform.Find("UltiPaw Sliders"), "Undo brings it back.");
    }

    [Test] public void UltiPawObjectsInsideTheAvatarsPrefabAreLeftOutNotDeleted()
    {
        // Unity cannot delete an object that is part of a prefab instance: the install and the window's button threw.
        var source = new GameObject("Avatar");
        Child(source, "ultipaw sliders"); Child(source, VRCFuryService.SLIDERS_GAMEOBJECT_NAME);
        var prefab = PrefabUtility.SaveAsPrefabAsset(source, Folder + "/avatar.prefab");
        Object.DestroyImmediate(source);
        var avatar = Own((GameObject)PrefabUtility.InstantiatePrefab(prefab));
        var old = avatar.transform.Find("ultipaw sliders").gameObject;

        Undo.IncrementCurrentGroup();
        Assert.AreEqual(1, McbAvatarChecks.RemoveUltiPawLeftovers(avatar.transform));

        Assert.AreEqual("EditorOnly", old.tag, "left out of every build");
        Assert.IsFalse(old.activeSelf);
        CollectionAssert.IsEmpty(McbAvatarChecks.UltiPawLeftovers(avatar.transform), "the window's card goes away");
        Undo.PerformUndo();
        Assert.AreEqual("Untagged", old.tag, "Undo brings it back");
        Assert.IsTrue(old.activeSelf);
    }

    // ---- 3. What MCB's window says when a material cannot take veins ----

    [Test] public void ALockedMaterialSaysToUnlock()
    {
        ProductionIssueRegressionTests.TestShader(ProductionIssueRegressionTests.PoiyomiLike, "poiyomi-like.shader");
        var locked = new Material(ProductionIssueRegressionTests.TestShader(ProductionIssueRegressionTests.LockedPoiyomiLike, "poiyomi-like-locked.shader")) { name = "Body" };
        locked.SetOverrideTag("OriginalShader", ProductionIssueRegressionTests.PoiyomiLike);
        Own(locked);
        var service = new MaterialService(Own(new GameObject("Avatar")).transform);

        StringAssert.Contains("is locked", service.WhyNoVeins(locked));
        StringAssert.Contains("Unlock and re-apply", service.WhyNoVeins(locked));
        var unlocked = Own(new Material(Shader.Find(ProductionIssueRegressionTests.PoiyomiLike)));
        Assert.IsNull(service.WhyNoVeins(unlocked));
        var other = Own(new Material(Shader.Find("Unlit/Color")) { name = "Hair" });
        StringAssert.Contains("cannot put veins on", service.WhyNoVeins(other));
    }

    // ---- 2. A base model that is not the original, and no copy of it ----

    [Test] public void TheMissingOriginalMessageNamesTheFilesAndWhatToDo()
    {
        string message = VersionActions.MissingOriginalModelMessage("Assets/Creator/Novabeast.FBX", "Assets/Mine/Novabeast.FBX");

        StringAssert.Contains("'Novabeast.FBX'", message);
        StringAssert.Contains("Import the base's original package from its creator", message);
        StringAssert.DoesNotContain(".originalbase", message);
        StringAssert.DoesNotContain("Apply failed", message);
    }

    // ---- 19. "Ultirex V5's body" still in the panel after moving to V5.1 ----

    [Test] public void AnotherVersionGoingOnTakesThePreviousBodysWarningsAway()
    {
        var warnings = new WarningsModule();
        warnings.AddWarning("12 of the 35 blendshapes … are not on Ultirex V5's body …", MessageType.Warning, "Face tracking");
        warnings.AddWarning("A few of your own animations move shapes Ultirex V5's body doesn't have …", MessageType.Info, "Animations on the new body");
        warnings.AddWarning("Something else MCB said.", MessageType.Warning, "Left over from UltiPaw");

        VersionActions.ForgetBodyWarnings(warnings);

        CollectionAssert.AreEqual(new[] { "Left over from UltiPaw" }, warnings.Entries.Select(w => w.title).ToArray());
    }

    // The face tracking card is about the avatar: the window's own clearing (another asset, a version list refresh) leaves
    // it; it goes once it no longer holds.
    [Test] public void AWarningThatChecksItselfStaysUntilItNoLongerHolds()
    {
        var warnings = new WarningsModule();
        bool holds = true;
        warnings.Add(new WarningsModule.WarningEntry { title = "Face tracking", message = "Made for the previous body.", type = MessageType.Warning, stillApplies = () => holds });
        warnings.AddWarning("No compatible versions found.", MessageType.Warning);

        warnings.Clear();
        CollectionAssert.AreEqual(new[] { "Face tracking" }, warnings.Entries.Select(w => w.title).ToArray());
        warnings.Recheck();
        Assert.AreEqual(1, warnings.Entries.Count);
        holds = false;
        warnings.Recheck();
        Assert.IsEmpty(warnings.Entries);
    }

    // R3-6: the same card said again while it is hidden (it stopped holding) shows again, checking itself with what it was
    // given this time; said again while shown, it stays one card.
    [Test] public void AHiddenWarningSaidAgainShows()
    {
        var warnings = new WarningsModule();
        bool first = true, second = true;
        int changed = 0;
        warnings.Changed += () => changed++;
        warnings.Add(new WarningsModule.WarningEntry { title = "Face tracking", message = "Made for the previous body.", type = MessageType.Warning, stillApplies = () => first });
        first = false;
        warnings.Recheck();
        Assert.IsEmpty(warnings.Entries, "hidden while it doesn't hold");

        changed = 0;
        warnings.Add(new WarningsModule.WarningEntry { title = "Face tracking", message = "Made for the previous body.", type = MessageType.Warning, stillApplies = () => second });
        Assert.AreEqual(new[] { "Face tracking" }, warnings.Entries.Select(w => w.title).ToArray(), "said again: shown");
        Assert.AreEqual(1, changed, "the window redraws");
        warnings.Recheck();
        Assert.AreEqual(1, warnings.Entries.Count, "checked with the new entry's own test");

        warnings.Add(new WarningsModule.WarningEntry { title = "Face tracking", message = "Made for the previous body.", type = MessageType.Warning, stillApplies = () => second });
        Assert.AreEqual(1, warnings.Entries.Count, "said again while shown: still one card");
        warnings.Stop();
    }

    // The face tracking card is checked once after a change under its avatar (not after changes elsewhere), comes back when
    // it holds again (Remove brought the old setup back), goes for good on OK or the next version, and nothing is watched
    // once no such card is left.
    [Test] public void AWarningThatChecksItselfComesBackAndIsWatchedOnlyWhileItIsThere()
    {
        var avatar = new GameObject("Avatar");
        var child = new GameObject("Face tracking"); child.transform.SetParent(avatar.transform);
        var elsewhere = new GameObject("Elsewhere");
        try
        {
            var warnings = new WarningsModule();
            bool holds = true;
            WarningsModule.WarningEntry Card() => new WarningsModule.WarningEntry { title = "Face tracking", message = "Made for the previous body.", stillApplies = () => holds, watches = avatar };
            var card = Card();
            warnings.Add(card);
            Assert.IsTrue(warnings.Watching);
            Assert.IsTrue(warnings.Concerns(child), "a change under the avatar");
            var clip = new AnimationClip();
            Assert.IsTrue(warnings.Concerns(clip), "an animation it may play");
            Object.DestroyImmediate(clip);
            Assert.IsFalse(warnings.Concerns(elsewhere), "a change elsewhere in the scene");

            holds = false;
            warnings.Recheck();
            Assert.IsEmpty(warnings.Entries, "hidden while it doesn't hold");
            Assert.IsTrue(warnings.Watching, "still watched");
            holds = true;
            warnings.Recheck();
            Assert.AreEqual(new[] { "Face tracking" }, warnings.Entries.Select(w => w.title).ToArray(), "back once it holds again");

            warnings.Dismiss(card);
            Assert.IsEmpty(warnings.Entries);
            Assert.IsFalse(warnings.Watching, "OK: nothing left to watch");
            warnings.Add(Card());
            VersionActions.ForgetBodyWarnings(warnings);
            Assert.IsFalse(warnings.Watching, "the next version took it");
            warnings.Add(Card());
            warnings.Stop();
            Assert.IsFalse(warnings.Watching, "the window closed");
            warnings.Resume();
            Assert.IsTrue(warnings.Watching);
            Object.DestroyImmediate(avatar);
            warnings.Recheck();
            Assert.IsEmpty(warnings.Entries, "its avatar is gone");
            Assert.IsFalse(warnings.Watching);
            warnings.Stop();
        }
        finally
        {
            if (avatar != null) Object.DestroyImmediate(avatar);
            Object.DestroyImmediate(elsewhere);
        }
    }
}
