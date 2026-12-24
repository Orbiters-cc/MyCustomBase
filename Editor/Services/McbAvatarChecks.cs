#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Orbiters.Toolkit.Editor.VRChat.Build;

/// <summary>
/// What MCB checks on an avatar before a version goes on and before a build, so that a build does not stop later with
/// another tool's raw error:
/// - the bones a version's logic follows (VRCFury Armature Links from its "Target Bones"), which a rig that is not
///   Humanoid, or a Humanoid without a Chest, does not have;
/// - objects left by UltiPaw (MCB's earlier version) next to MCB's own, which set the same blendshapes twice: VRCFury
///   refuses to build such an avatar.
/// </summary>
/// <summary>
/// Something on the person's avatar or in their project that they change themselves (its rig, the base's original model that
/// is missing), not a fault of MCB: said to them in words and
/// recorded as an event, never sent as an error report.
/// </summary>
internal sealed class AvatarProblemException : InvalidOperationException
{
    public AvatarProblemException(string message) : base(message) { }
}

internal static class McbAvatarChecks
{
    /// <summary>UltiPaw's names for what MCB now calls "mcb logic" and "mcb sliders" (MCB 1.5.1 and before).</summary>
    internal const string OldLogicName = "ultipaw logic", OldSlidersName = "ultipaw sliders";

    private static readonly (string old, string now)[] Generations =
    {
        (OldLogicName, MCBLogicPrefabService.LogicRootName),
        (OldSlidersName, VRCFuryService.SLIDERS_GAMEOBJECT_NAME),
    };

    // ---- The rig a version's logic needs ----

    /// <summary>One place an Armature Link merges into: a humanoid bone, an object, or a path from the avatar's root.</summary>
    internal struct LinkTarget
    {
        public bool humanoid;
        public HumanBodyBones bone;
        public bool byObject;
        public string path;
    }

    /// <summary>
    /// The Armature Links (VRCFury) under <paramref name="logicRoot"/>, each with the places it tries in order. A link on an
    /// object left out of builds (it, a parent or the logic itself tagged EditorOnly) is never applied and is not listed.
    /// </summary>
    internal static List<List<LinkTarget>> ArmatureLinks(Transform logicRoot)
    {
        var result = new List<List<LinkTarget>>();
        if (logicRoot == null) return result;
        foreach (var component in logicRoot.GetComponentsInChildren<Component>(true))
        {
            if (component == null || component.GetType().FullName != "VF.Model.VRCFury") continue;
            if (LeftOutUpTo(component.transform, logicRoot)) continue;
            var content = component.GetType().GetField("content")?.GetValue(component);
            if (content == null || content.GetType().Name != "ArmatureLink") continue;
            var type = content.GetType();
            var targets = new List<LinkTarget>();
            if (type.GetField("linkTo")?.GetValue(content) is IList links)
            {
                foreach (var link in links)
                {
                    if (link == null) continue;
                    var linkType = link.GetType();
                    bool useBone = linkType.GetField("useBone")?.GetValue(link) is bool b && b;
                    bool useObj = linkType.GetField("useObj")?.GetValue(link) is bool o && o;
                    targets.Add(new LinkTarget
                    {
                        humanoid = useBone,
                        bone = linkType.GetField("bone")?.GetValue(link) is HumanBodyBones bone ? bone : HumanBodyBones.Hips,
                        byObject = !useBone && useObj,
                        path = linkType.GetField("offset")?.GetValue(link) as string ?? string.Empty,
                    });
                }
            }
            else
            {
                // VRCFury before its link list: one humanoid bone with fallbacks, or one path.
                string path = type.GetField("bonePathOnAvatar")?.GetValue(content) as string;
                if (!string.IsNullOrWhiteSpace(path)) targets.Add(new LinkTarget { path = path });
                else if (type.GetField("boneOnAvatar")?.GetValue(content) is HumanBodyBones bone)
                {
                    targets.Add(new LinkTarget { humanoid = true, bone = bone });
                    if (type.GetField("fallbackBones")?.GetValue(content) is IEnumerable<HumanBodyBones> fallbacks)
                        targets.AddRange(fallbacks.Select(f => new LinkTarget { humanoid = true, bone = f }));
                }
            }
            // VRCFury (since its link list) also tries the bones above the first humanoid target without an offset path
            // (Chest, then Spine, then Hips): a rig without that bone still builds there.
            var first = targets.FirstOrDefault(t => t.humanoid && string.IsNullOrWhiteSpace(t.path));
            if (first.humanoid) targets.AddRange(VrcFuryFallbacks(first.bone).Select(bone => new LinkTarget { humanoid = true, bone = bone }));
            if (targets.Count > 0) result.Add(targets);
        }
        return result;
    }

    /// <summary>
    /// The bones VRCFury's Armature Link tries after a humanoid bone the rig lacks (its FallbackBoneUtils), so MCB never stops
    /// a build VRCFury would finish. Empty with a VRCFury that has no fallbacks: there a missing bone stops its build.
    /// </summary>
    internal static IEnumerable<HumanBodyBones> VrcFuryFallbacks(HumanBodyBones bone)
    {
        if (FallbacksMethod == null) return Enumerable.Empty<HumanBodyBones>();
        try { return ((IEnumerable<HumanBodyBones>)FallbacksMethod.Invoke(null, new object[] { bone })).ToList(); }
        catch (Exception) { return Enumerable.Empty<HumanBodyBones>(); }
    }

    /// <summary>Tests: VRCFury's fallback lookup (null as with a VRCFury that has none).</summary>
    internal static System.Reflection.MethodInfo FallbacksMethod = AppDomain.CurrentDomain.GetAssemblies()
        .Select(assembly => assembly.GetType("VF.Utils.FallbackBoneUtils", false))
        .FirstOrDefault(type => type != null)
        ?.GetMethod("GetFallbacks", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
            null, new[] { typeof(HumanBodyBones) }, null);

    /// <summary>
    /// What the avatar lacks for the Armature Links of <paramref name="logicRoot"/> (a version's logic, its prefab or the
    /// object on the avatar), in plain words with what to do; empty when every link finds its place. Before an install,
    /// <paramref name="versionBones"/> are the paths the version's own skeleton puts on the avatar (bones it adds, joints
    /// it moves): a link to one of them finds its place once the version is on, so it is no problem.
    /// </summary>
    internal static List<string> RigProblems(Transform avatarRoot, Transform logicRoot, ICollection<string> versionBones = null)
    {
        var problems = new List<string>();
        if (avatarRoot == null || logicRoot == null) return problems;
        var animator = avatarRoot.GetComponent<Animator>();
        bool human = animator != null && animator.avatar != null && animator.avatar.isValid && animator.avatar.isHuman;
        Transform Bone(HumanBodyBones bone)
        {
            if (!human) return null;
            try { return animator.GetBoneTransform(bone); } catch (Exception) { return null; }
        }
        bool Found(LinkTarget target) => target.byObject
            || (target.humanoid ? Bone(target.bone) != null : string.IsNullOrWhiteSpace(target.path) || avatarRoot.Find(target.path.Trim('/')) != null
                || (versionBones != null && versionBones.Contains(target.path.Trim('/'))));

        var unmappedBones = new List<HumanBodyBones>();
        var missingPaths = new List<string>();
        foreach (var link in ArmatureLinks(logicRoot))
        {
            if (link.Any(Found)) continue;
            var first = link[0];
            if (first.humanoid) unmappedBones.Add(first.bone);
            else missingPaths.Add(first.path.Trim('/'));
        }
        string Names(IEnumerable<string> names) => string.Join(", ", names.Distinct().Take(4)) + (names.Distinct().Count() > 4 ? " and more" : string.Empty);
        if (unmappedBones.Count > 0)
        {
            string bones = Names(unmappedBones.Select(BoneName));
            if (!human)
                problems.Add($"Your avatar's rig is not set to Humanoid, but this version's logic follows its humanoid bones ({bones}). "
                    + "Select your avatar's model file, set Rig > Animation Type to Humanoid and press Apply.");
            else if (unmappedBones.Distinct().Count() == 1 && unmappedBones[0] == HumanBodyBones.Chest)
                problems.Add("Your avatar's Humanoid rig has no Chest bone, and this version's logic follows it. Select your avatar's model file, "
                    + "open Rig > Configure, set the bone above the spine as Chest and press Apply.");
            else
                problems.Add($"Your avatar's Humanoid rig does not map {bones}, which this version's logic follows. Select your avatar's model file, "
                    + "open Rig > Configure, map those bones and press Apply.");
        }
        if (missingPaths.Count > 0)
            problems.Add($"This version's logic follows {Names(missingPaths.Select(p => "'" + p + "'"))}, which is not on your avatar (renamed or deleted). "
                + "Give the bone its name back, or install the version again.");
        return problems;
    }

    private static string BoneName(HumanBodyBones bone) =>
        System.Text.RegularExpressions.Regex.Replace(bone.ToString(), "(?<=[a-z])(?=[A-Z])", " ");

    /// <summary>The version logic objects on an avatar (MCB's and UltiPaw's), whatever their depth.</summary>
    internal static IEnumerable<Transform> LogicObjects(Transform avatarRoot) => avatarRoot == null ? Enumerable.Empty<Transform>()
        : avatarRoot.GetComponentsInChildren<Transform>(true).Where(t => t != avatarRoot
            && (string.Equals(t.name, MCBLogicPrefabService.LogicRootName, StringComparison.OrdinalIgnoreCase) || string.Equals(t.name, OldLogicName, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Build step: stops a build whose version logic follows bones the avatar's rig lacks, saying what to change.</summary>
    internal static void CheckRig(GameObject avatar)
    {
        if (avatar == null) return;
        // VRCFury removes EditorOnly objects before it reads their Armature Links: a logic left out that way is not checked.
        var problems = LogicObjects(avatar.transform).Where(logic => !InsideEditorOnly(logic, avatar.transform))
            .SelectMany(logic => RigProblems(avatar.transform, logic)).Distinct().ToList();
        if (problems.Count > 0) throw new AvatarProblemException(string.Join(" ", problems));
    }

    // Tagged EditorOnly, or a parent up to and including <paramref name="logicRoot"/>.
    private static bool LeftOutUpTo(Transform t, Transform logicRoot)
    {
        for (; t != null; t = t.parent)
        {
            if (t.CompareTag("EditorOnly")) return true;
            if (t == logicRoot) break;
        }
        return false;
    }

    private static bool InsideEditorOnly(Transform t, Transform root)
    {
        for (; t != null && t != root; t = t.parent)
            if (t.CompareTag("EditorOnly")) return true;
        return false;
    }

    // ---- UltiPaw's objects next to MCB's ----

    /// <summary>
    /// The objects UltiPaw (MCB's earlier version) left directly under the avatar that MCB's own now stand beside ("ultipaw
    /// sliders" next to "mcb sliders", "ultipaw logic" next to "mcb logic"). Without MCB's own beside it, an UltiPaw object
    /// is still the avatar's install and is not listed. With <paramref name="all"/>, every UltiPaw object (an install
    /// that brings MCB's own replaces them).
    /// </summary>
    internal static List<GameObject> UltiPawLeftovers(Transform avatarRoot, bool all = false)
    {
        var result = new List<GameObject>();
        if (avatarRoot == null) return result;
        var children = avatarRoot.Cast<Transform>().Where(t => t != null).ToList();
        foreach (var (old, now) in Generations)
        {
            bool mcb = children.Any(t => string.Equals(t.name, now, StringComparison.OrdinalIgnoreCase));
            if (!all && !mcb) continue;
            // One already tagged EditorOnly is out of every build (and is how one inside the avatar's prefab is removed).
            result.AddRange(children.Where(t => string.Equals(t.name, old, StringComparison.OrdinalIgnoreCase) && !t.CompareTag("EditorOnly")).Select(t => t.gameObject));
        }
        return result;
    }

    internal static string Quoted(IEnumerable<GameObject> objects) =>
        string.Join(" and ", objects.Select(o => "“" + o.name + "”").Distinct());

    /// <summary>The notice MCB's window shows for <see cref="UltiPawLeftovers"/>.</summary>
    internal static string LeftoversNotice(IReadOnlyCollection<GameObject> leftovers) =>
        $"This avatar still has {Quoted(leftovers)} from UltiPaw, MCB's earlier version, next to MCB's own. Both set the same blendshapes, "
        + "which stops VRCFury's build, so MCB leaves the old ones out of every build. Remove them to tidy the avatar (Undo brings them back).";

    /// <summary>Removes <see cref="UltiPawLeftovers"/> from the avatar in the scene, with Undo. How many were removed.</summary>
    internal static int RemoveUltiPawLeftovers(Transform avatarRoot, bool all = false)
    {
        var leftovers = UltiPawLeftovers(avatarRoot, all);
        foreach (var leftover in leftovers)
        {
            // Part of the avatar's prefab (not added in the scene): Unity cannot delete it there. It is switched off and
            // tagged EditorOnly instead, which leaves it out of every build just the same (Undo brings it back).
            if (PrefabUtility.IsPartOfPrefabInstance(leftover) && !PrefabUtility.IsAddedGameObjectOverride(leftover)
                && PrefabUtility.GetOutermostPrefabInstanceRoot(leftover) != leftover)
            {
                Undo.RecordObject(leftover, "Remove UltiPaw's old objects");
                leftover.tag = "EditorOnly";
                leftover.SetActive(false);
                MCBLogger.Log($"[MCB] Left “{leftover.name}”, left by UltiPaw (MCB's earlier version), out of the avatar's builds: it is part of the avatar's prefab.");
                continue;
            }
            MCBLogger.Log($"[MCB] Removed “{leftover.name}”, left by UltiPaw (MCB's earlier version), from the avatar.");
            Undo.DestroyObjectImmediate(leftover);
        }
        return leftovers.Count;
    }

    /// <summary>Build step: leaves UltiPaw's objects that stand next to MCB's own out of the build copy, and says so.</summary>
    internal static void LeaveOutUltiPawLeftovers(GameObject avatar)
    {
        if (avatar == null) return;
        var leftovers = UltiPawLeftovers(avatar.transform);
        if (leftovers.Count == 0) return;
        MCBLogger.LogWarning($"[MCB] Left {Quoted(leftovers)} out of this build: UltiPaw, MCB's earlier version, left them next to MCB's own, and both "
            + "together stop VRCFury's build. The avatar in the scene keeps them; remove them in MCB's window.");
        foreach (var leftover in leftovers) UnityEngine.Object.DestroyImmediate(leftover);
    }
}

// Before VRCFury (-10000) reads the Armature Links and the sliders: on the build copy only.
internal sealed class McbAvatarChecksHook : BuildStep
{
    public override BuildPhase Phase => BuildPhase.BeforeVrcFury;
    public override string Owner => "MCB";
    public override bool Run(BuildContext context) =>
        McbBuildSteps.Run(McbAvatarChecks.LeaveOutUltiPawLeftovers, context.Avatar) && McbBuildSteps.Run(McbAvatarChecks.CheckRig, context.Avatar);
}
#endif
