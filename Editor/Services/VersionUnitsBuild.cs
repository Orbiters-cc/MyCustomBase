using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Orbiters.Toolkit.Editor.Animations;
using Orbiters.Toolkit.Editor.VRChat.Build;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// A version's animations move its bones in the version's units (its logic's tongue animations, made on its own skeleton).
/// On an avatar whose armature is in other units (a centimetre rig at scale 100) they are put in the avatar's units before
/// any build tool reads them, like the version's skeleton was (<see cref="NativeMeshPayloadUnits"/>): on the build copy,
/// just before VRCFury, every reference to one of the version's animations (a clip, or a controller, blend tree or override
/// holding one) is swapped for a copy in the avatar's units. Whose an animation is comes from what it is, never from its
/// values: it is the version's when it is one of the version's own assets (its folder's, or one its logic package
/// carries). The avatar's and the base's animations are in the rig's units already; they, and every asset, are never
/// changed: only the build copy's references are. Every tool after that only sees the version's animations in the rig's
/// units.
/// An animation that is no asset any more (an earlier build tool made its own copy) is the version's only when it provably
/// is: every curve it has on the armature's bones is, key for key, a curve of one of the version's own animations. One
/// with none of those curves is someone else's (the person's, or a tool's own) and stays as it is, whatever bones it moves:
/// both the version and the person may animate the same bone, each in their own units. A copy a tool changed (a key
/// nudged, every key resampled) is told by its shape: it moves the same properties of the same bones as exactly one of the
/// version's animations, with the same values (within a thousandth), and as none of the person's. Only a copy MCB cannot
/// tell stops the build: some of its curves are the version's and others are not; it matches the version's and the
/// person's alike; or it bears a version animation's name and moves what that one does, with other values. What stays
/// beyond telling: a copy renamed and changed beyond a thousandth of its values is taken as the person's.
/// </summary>
/// <remarks>
/// What changes on a converted bone (D = T(p)·R(r)·S(f), the conversion of the armature's children):
/// - its position: f·x at any depth, plus p and the turn r for a bone right under the armature (the hips). Under a turn
///   one destination axis takes several source axes, so every axis that depends on an animated one is written, the
///   others taken at the bone's rest (in the version's units) as constants. The map is affine: values and tangents of
///   Unity's Hermite keys convert exactly.
/// - its rotation, only right under the armature: r·q (a left product, not a conjugation: the bones below it are
///   expressed in the hips' frame, which carries the turn). It is linear in q's components, so keys and tangents convert
///   exactly too; deeper bones keep their rotations (their parents differ from the version's by a uniform scale only).
/// - never its scale: a bone's scale applies in its own frame, which the conversion only turns and scales uniformly.
/// A bone the avatar keeps on a holder of its own (<see cref="NativeMeshPayloadService.HeldBones"/>: Rexouium 1.7's ears, on
/// "HeadGRP") takes the version's values below that holder instead of below the version's parent of it, on every avatar,
/// whatever its units: its position (affine, exact), its turn (a left product, exact) and its scale; turn and scale sampled
/// together under a holder scaled unevenly. Which curves those are is no question: they are at the version's path of the
/// bone, where the avatar has none. In the version's units already, only the animations of MCB's logic holding such a curve
/// are copied, and nothing stops the build.
/// </remarks>
internal static class VersionUnitsBuild
{
    private static readonly string[] Positions = { "m_LocalPosition.x", "m_LocalPosition.y", "m_LocalPosition.z" };
    private static readonly string[] Rotations = { "m_LocalRotation.x", "m_LocalRotation.y", "m_LocalRotation.z", "m_LocalRotation.w" };
    private static readonly string[] Scales = { "m_LocalScale.x", "m_LocalScale.y", "m_LocalScale.z" };
    private static readonly string[] Eulers = { "localEulerAnglesRaw.x", "localEulerAnglesRaw.y", "localEulerAnglesRaw.z" };
    // Keys sampled per second where a curve cannot be converted key for key (weighted keys, a step beside a slope).
    private const float SampleRate = 120f;

    private static bool Moves(EditorCurveBinding binding) => binding.type == typeof(Transform) &&
        (Array.IndexOf(Positions, binding.propertyName) >= 0 || Array.IndexOf(Rotations, binding.propertyName) >= 0 || Array.IndexOf(Eulers, binding.propertyName) >= 0);

    private static bool Scaling(EditorCurveBinding binding) => binding.type == typeof(Transform) && Array.IndexOf(Scales, binding.propertyName) >= 0;

    /// <summary>What a bone on a holder of the avatar's own changes in the version's animations of it.</summary>
    internal sealed class HeldCurves
    {
        public readonly NativeMeshPayloadService.HeldBone Held;
        public readonly bool Moves, Turns, Scales;

        public HeldCurves(NativeMeshPayloadService.HeldBone held)
        {
            Held = held;
            Moves = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward }.Any(p => (held.Holder.Below(p) - p).magnitude > 1e-6f);
            Turns = Quaternion.Angle(held.Holder.Rotation, Quaternion.identity) > .01f;
            Scales = (held.Holder.Scale - Vector3.one).magnitude > 1e-5f;
        }

        // Under a holder scaled unevenly a turn changes the bone's scale and the reverse.
        public bool Changes(EditorCurveBinding binding) => Scaling(binding) ? Scales || !Held.Holder.Even
            : VersionUnitsBuild.Moves(binding) && (Array.IndexOf(Positions, binding.propertyName) >= 0 ? Moves : Turns || !Held.Holder.Even);
    }

    /// <summary>How deep the version has a bone under the armature (<see cref="NativeMeshPayloadUnits.Depth"/>), whatever holds it on the avatar.</summary>
    internal static int Depth(Transform armature, Transform bone, NativeMeshPayloadService.HeldBone held) =>
        held != null ? NativeMeshPayloadUnits.Depth(armature, held.From) + 1 : NativeMeshPayloadUnits.Depth(armature, bone);

    // ---- Whose the animations are ----

    /// <summary>
    /// The installed version's folder, from what the avatar keeps of it. A build copy has only the serialized fields: the
    /// version record itself is not serialized, so it is null there.
    /// </summary>
    internal static string VersionFolder(MyCustomBase owner)
    {
        if (owner == null) return null;
        if (owner.appliedCustomBaseVersion != null) return MCBUtils.GetVersionDataPath(owner.appliedCustomBaseVersion);
        try
        {
            return MCBUtils.GetVersionDataPath(owner.appliedCustomBaseAssetId, owner.appliedCustomBaseVersionString,
                owner.appliedCustomBaseDefaultAviVersion, owner.appliedCustomBaseSourceVersionKey);
        }
        catch (ArgumentException) { return null; }
    }

    /// <summary>
    /// The version's own assets: those in its folder, and those its logic package carries (imported with their GUIDs,
    /// wherever they are now). Empty when the version's files are not in the project.
    /// </summary>
    internal static HashSet<string> VersionGuids(string folder)
    {
        var guids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(folder) || !AssetDatabase.IsValidFolder(folder)) return guids;
        guids.UnionWith(AssetDatabase.FindAssets("", new[] { folder }));
        var packages = System.IO.Directory.GetFiles(System.IO.Path.GetFullPath(folder), "*.unitypackage", System.IO.SearchOption.TopDirectoryOnly);
        string package = packages.Length == 1 ? packages[0] : null;
        if (!string.IsNullOrEmpty(package))
        {
            try
            {
                var index = Orbiters.Toolkit.Editor.UnityPackageIndex.Read(System.IO.Path.GetFullPath(package),
                    maxExpandedBytes: VersionArchiveBudget.DefaultMaxTotalBytes, maxEntries: VersionArchiveBudget.DefaultMaxEntries);
                guids.UnionWith(index.Entries.Select(entry => entry.Guid).Where(guid => !string.IsNullOrEmpty(guid)));
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is System.IO.InvalidDataException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                MCBLogger.LogWarning($"[MCB] Could not read the logic package in '{folder}': {ex.Message}");
            }
        }
        return guids;
    }

    private static bool IsAsset(Object asset, HashSet<string> guids) =>
        asset != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long _) && !string.IsNullOrEmpty(guid) && guids.Contains(guid);

    // ---- The build step ----

    /// <summary>
    /// On the build copy, before VRCFury: the version's animations it uses, swapped for copies in its armature's units and below
    /// what holds the bones on this avatar.
    /// </summary>
    public static void ConvertBeforeBuild(GameObject avatar)
    {
        var (units, armature) = NativeMeshPayloadService.UnitsOf(avatar.transform);
        if (armature == null) units = null;
        var held = NativeMeshPayloadService.HeldBones(avatar.transform).Select(h => new HeldCurves(h)).ToList();
        if (units == null)
        {
            if (!held.Any(h => h.Moves || h.Turns || h.Scales)) return;
            var below = new Swap(avatar.transform, held);
            below.Run();
            if (below.Report.Converted.Count > 0)
                MCBLogger.Log("[MCB] " + below.Report.Converted.Count + " of the version's animations move bones your avatar keeps on its own holder: put below it for this build ("
                    + string.Join(", ", below.Report.Converted.Distinct()) + ").");
            return;
        }
        var owner = avatar.GetComponentInChildren<MyCustomBase>(true);
        var guids = VersionGuids(VersionFolder(owner));
        if (guids.Count == 0)
            throw new InvalidOperationException("Your avatar's armature is at another scale than the installed version's skeleton, and the version's files "
                + "are not in this project, so MCB cannot tell its animations from yours to put them in your armature's units. Nothing was built. "
                + "Download the version again in MCB (its page, Download), then build again.");
        // The version's own clips: its animation files, and the clips its controllers hold inside them.
        var shipped = guids.Select(AssetDatabase.GUIDToAssetPath).SelectMany(path =>
                path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase) ? new[] { AssetDatabase.LoadAssetAtPath<AnimationClip>(path) }
                : path.EndsWith(".controller", StringComparison.OrdinalIgnoreCase) ? AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>().ToArray()
                : Array.Empty<AnimationClip>())
            .Where(clip => clip != null);
        var swap = new Swap(avatar.transform, armature, units, asset => IsAsset(asset, guids), shipped, held);
        swap.Run();
        if (swap.Report.Converted.Count > 0)
            MCBLogger.Log("[MCB] " + swap.Report.Converted.Count + " of the version's animations were put in your avatar's armature units for this build ("
                + string.Join(", ", swap.Report.Converted.Distinct()) + ").");
        if (swap.Report.Sampled.Count > 0)
            MCBLogger.Log("[MCB] Sampled at " + SampleRate + " keys a second to convert them: " + string.Join(", ", swap.Report.Sampled.Distinct().Take(6)) + ".");
    }

    internal sealed class Report
    {
        public readonly List<string> Converted = new List<string>(), Sampled = new List<string>();
    }

    /// <summary>
    /// The swap on one build copy: <see cref="Run"/> points every component at copies of the version's animations in the
    /// avatar's units (controllers, blend trees and overrides holding one are copied too, with the person's animations in
    /// them as they are), then checks that no component reaches one of the version's animations any more. Every animation
    /// is told apart before anything is copied; a build stopped at any point leaves the build copy's references as they
    /// were and no copy alive.
    /// </summary>
    internal sealed class Swap
    {
        private readonly Transform avatar, armature;
        private readonly NativeMeshPayloadUnits units;
        private List<HeldCurves> held;
        private List<NativeMeshPayloadService.HeldBone> heldBones;
        private Dictionary<string, HeldCurves> heldAt;
        private readonly Func<Object, bool> isVersion;
        private readonly Dictionary<Object, Object> swapped = new Dictionary<Object, Object>();
        private readonly Dictionary<AnimationClip, Func<string, Transform>> resolvers = new Dictionary<AnimationClip, Func<string, Transform>>();
        private readonly Dictionary<AnimationClip, bool> clipIsVersion = new Dictionary<AnimationClip, bool>();
        private readonly HashSet<string> names;
        private readonly HashSet<string> versionCurves = new HashSet<string>(StringComparer.Ordinal), otherCurves = new HashSet<string>(StringComparer.Ordinal), otherAtVersionPath = new HashSet<string>(StringComparer.Ordinal);
        // The armature's bones by name: where a path whose start a tool renamed is looked up.
        private readonly Dictionary<string, List<Transform>> bonesByName;
        // The version's own clips, and the person's (assets the avatar holds that are not the version's): what a copy a tool
        // changed is compared with.
        private readonly List<AnimationClip> versionClips, otherClips = new List<AnimationClip>();
        // Everything this swap made (clips, controllers and their parts, overrides, trees).
        private readonly List<Object> made = new List<Object>();
        public readonly Report Report = new Report();

        /// <param name="isVersion">Whether an asset is one of the version's.</param>
        /// <param name="shipped">The version's own clips: their curves tell an animation that is no asset any more.</param>
        /// <param name="units">The avatar's units.</param>
        /// <param name="held">The bones the avatar keeps on holders of its own.</param>
        public Swap(Transform avatar, Transform armature, NativeMeshPayloadUnits units, Func<Object, bool> isVersion, IEnumerable<AnimationClip> shipped,
            List<HeldCurves> held = null)
        {
            this.avatar = avatar; this.armature = armature; this.units = units; this.isVersion = isVersion;
            SetHeld(held);
            bonesByName = armature.GetComponentsInChildren<Transform>(true).Where(t => t != armature).GroupBy(t => t.name, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
            names = new HashSet<string>(bonesByName.Keys, StringComparer.Ordinal);
            versionClips = shipped.Where(c => c != null).Distinct().ToList();
        }

        /// <summary>
        /// On an avatar in the version's units: only the animations of MCB's logic with a curve at the version's path of a bone
        /// the avatar holds elsewhere, which its path alone says. Nothing is compared, and nothing stops the build.
        /// </summary>
        public Swap(Transform avatar, List<HeldCurves> held)
        {
            this.avatar = avatar;
            SetHeld(held);
            isVersion = asset => asset is AnimationClip clip && AnimationUtility.GetCurveBindings(clip).Any(b => HeldAt(b.path)?.Changes(b) == true);
        }

        private void SetHeld(List<HeldCurves> bones)
        {
            held = bones ?? new List<HeldCurves>();
            heldBones = held.Select(h => h.Held).ToList();
            heldAt = held.ToDictionary(h => h.Held.VersionPath, StringComparer.Ordinal);
        }

        private HeldCurves HeldAt(string versionPath) => versionPath != null && heldAt.TryGetValue(versionPath, out var bone) ? bone : null;

        // The bone at the version's path, wherever the avatar has it: held elsewhere, or under one that is.
        private Transform AtVersionPath(string path)
        {
            string there = NativeMeshPayloadService.OnAvatar(heldBones, path);
            return there == path ? null : avatar.Find(there);
        }

        /// <summary>
        /// The curves a clip has on the armature's bones, each as its bone and property (<see cref="Key"/>) and every number
        /// of its keys, exactly.
        /// </summary>
        private IEnumerable<string> Curves(AnimationClip clip) => Curves(clip, OnBones(clip));

        private IEnumerable<string> Curves(AnimationClip clip, IEnumerable<EditorCurveBinding> bindings)
        {
            foreach (var binding in bindings)
            {
                var curve = AnimationUtility.GetEditorCurve(clip, binding);
                var text = new StringBuilder(Key(clip, binding)).Append('|').Append((int)curve.preWrapMode).Append('|').Append((int)curve.postWrapMode);
                foreach (var key in curve.keys)
                    foreach (float value in new[] { key.time, key.value, key.inTangent, key.outTangent, key.inWeight, key.outWeight, (float)key.weightedMode })
                        text.Append('|').Append(BitConverter.SingleToInt32Bits(value).ToString("x8"));
                yield return text.ToString();
            }
        }

        private static string Leaf(string path) => (path ?? "").Substring((path ?? "").LastIndexOf('/') + 1);

        // Whether a curve names a held bone where the avatar has it, below its holder: the version does not know that path.
        private bool AtHeldPath(AnimationClip clip, EditorCurveBinding binding)
        {
            if (held.Count == 0 || !(Bone(clip, binding.path) is Transform bone) || !held.Any(h => h.Held.Bone == bone)) return false;
            var steps = binding.path.Split('/');
            return steps.Length > 1 && bone.parent != null && steps[steps.Length - 2] == bone.parent.name;
        }

        // A clip's curves on the armature's bones that the conversion changes: what tells whose a copy is. Of a clip with no move
        // or turn, the scales a holder changes (next to moves, a scale of 1 is anyone's and tells nothing).
        private IEnumerable<EditorCurveBinding> OnBones(AnimationClip clip)
        {
            var on = AnimationUtility.GetCurveBindings(clip).Where(b => names.Contains(Leaf(b.path))).ToList();
            var moves = on.Where(Moves).ToList();
            return moves.Count > 0 ? moves : on.Where(b => Scaling(b) && Bone(clip, b.path) is Transform bone && held.Any(h => h.Held.Bone == bone && h.Changes(b)));
        }

        /// <summary>
        /// The bone and property a curve moves: the bone found where the clip is used (VRCFury and path fixes rename the paths
        /// above a bone, so a path is first looked up from where its animation starts, then as the bone whose names up the
        /// armature agree with the path's the furthest), as its path from the avatar. Two bones of the same name on other
        /// branches are two bones.
        /// </summary>
        private string Key(AnimationClip clip, EditorCurveBinding binding)
        {
            var bone = Bone(clip, binding.path);
            string path = bone != null && bone.IsChildOf(avatar) ? AnimationUtility.CalculateTransformPath(bone, avatar) : binding.path;
            return path + "|" + binding.propertyName;
        }

        private Transform Bone(AnimationClip clip, string path)
        {
            var found = resolvers.TryGetValue(clip, out var resolve) ? resolve(path) : avatar.Find(path);
            if (found == null) found = AtVersionPath(path);
            if (found != null) return found;
            var steps = (path ?? "").Split('/');
            if (!bonesByName.TryGetValue(steps[steps.Length - 1], out var named)) return null;
            Transform best = null;
            int bestAgreed = -1;
            bool tie = false;
            foreach (var candidate in named)
            {
                int agreed = 0;
                var t = candidate.parent;
                for (int i = steps.Length - 2; i >= 0 && t != null && t.name == steps[i]; i--, t = t.parent) agreed++;
                if (agreed > bestAgreed) { best = candidate; bestAgreed = agreed; tie = false; }
                else if (agreed == bestAgreed) tie = true;
            }
            return tie ? null : best;
        }

        public void Run()
        {
            // Where each clip's paths start (the descriptor's root, a VRCFury Full Controller's root object, ...).
            foreach (var source in AnimationPaths.Sources(avatar.gameObject))
                foreach (var clip in Clips(source.Asset))
                    if (!resolvers.ContainsKey(clip)) resolvers[clip] = Resolver(source.Root, source.WalksUp);
            if (units != null)
            {
                versionCurves.UnionWith(versionClips.SelectMany(Curves));
                foreach (var clip in resolvers.Keys.Where(c => !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(c)) && !isVersion(c)))
                {
                    otherCurves.UnionWith(Curves(clip));
                    otherAtVersionPath.UnionWith(Curves(clip, OnBones(clip).Where(b => !AtHeldPath(clip, b))));
                    otherClips.Add(clip);
                }
            }
            var references = new List<(Component component, string path, Object value)>();
            foreach (var component in Holders())
                using (var serialized = new SerializedObject(component))
                {
                    var property = serialized.GetIterator();
                    while (property.Next(true))
                        if (property.propertyType == SerializedPropertyType.ObjectReference
                            && (property.objectReferenceValue is Motion || property.objectReferenceValue is RuntimeAnimatorController))
                            references.Add((component, property.propertyPath, property.objectReferenceValue));
                }
            // Every animation told apart first: one MCB cannot tell stops the build before anything is made.
            foreach (var reference in references) foreach (var clip in AllClips(reference.value)) IsVersionClip(clip);
            var assigned = new List<(Component component, string path, Object value)>();
            try
            {
                foreach (var reference in references)
                {
                    var copy = SwapOf(reference.value);
                    if (copy == reference.value) continue;
                    Point(reference.component, reference.path, copy);
                    assigned.Add(reference);
                }
                if (units != null) FailSafe();
            }
            catch
            {
                // Nothing half done: the build copy's references as they were, and no copy left alive.
                foreach (var reference in assigned) if (reference.component != null) Point(reference.component, reference.path, reference.value);
                foreach (var copy in made.Distinct()) if (copy != null && !EditorUtility.IsPersistent(copy)) Object.DestroyImmediate(copy);
                made.Clear();
                swapped.Clear();
                throw;
            }
        }

        private static void Point(Component component, string path, Object value)
        {
            using (var serialized = new SerializedObject(component))
            {
                serialized.FindProperty(path).objectReferenceValue = value;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        // Nothing the build copy holds reaches one of the version's animations as it is (an asset holding one in a way MCB
        // cannot copy stops the build). Each asset is looked through once.
        private void FailSafe()
        {
            var seen = new HashSet<Object>();
            foreach (var component in Holders())
                using (var serialized = new SerializedObject(component))
                {
                    var property = serialized.GetIterator();
                    while (property.Next(true))
                    {
                        if (property.propertyType != SerializedPropertyType.ObjectReference) continue;
                        var value = property.objectReferenceValue;
                        if (value == null || !(value is Motion || value is RuntimeAnimatorController || EditorUtility.IsPersistent(value)) || !seen.Add(value)) continue;
                        var left = value is Motion || value is RuntimeAnimatorController ? Clips(value).FirstOrDefault(isVersion)
                            : EditorUtility.CollectDependencies(new[] { value }).OfType<AnimationClip>().FirstOrDefault(isVersion);
                        if (left != null)
                            throw new InvalidOperationException($"MCB could not put the version's animation '{left.name}' in your avatar's armature units: "
                                + $"'{AnimationUtility.CalculateTransformPath(component.transform, avatar)}' holds it in a way MCB cannot copy. "
                                + "Nothing was built. Send MCB's report (Help, Report an issue) so this can be fixed.");
                    }
                }
        }

        // Every clip an animation asset reaches, the clips an override replaces included.
        private static IEnumerable<AnimationClip> AllClips(Object asset) => asset is AnimatorOverrideController overrides
            ? Clips(overrides).Concat(AllClips(overrides.runtimeAnimatorController)) : Clips(asset);

        // The components that can hold animations: everything but transforms, renderers and mesh filters, and MCB's own
        // record of the install (its modes are put in the avatar's units where they are applied).
        private IEnumerable<Component> Holders() => (units != null ? avatar.GetComponentsInChildren<Component>(true)
                : McbLogicHealth.DirectLogicRoots(avatar).SelectMany(logic => logic.GetComponentsInChildren<Component>(true)))
            .Where(c => c != null && !(c is Transform) && !(c is Renderer) && !(c is MeshFilter) && !(c is MyCustomBase));

        private static IEnumerable<AnimationClip> Clips(Object asset)
        {
            switch (asset)
            {
                case AnimationClip clip: return new[] { clip };
                case RuntimeAnimatorController controller: return (controller.animationClips ?? Array.Empty<AnimationClip>()).Where(c => c != null).Distinct();
                case BlendTree tree: return TreeClips(tree, new HashSet<BlendTree>());
                default: return Array.Empty<AnimationClip>();
            }
        }

        private static IEnumerable<AnimationClip> TreeClips(BlendTree tree, HashSet<BlendTree> seen)
        {
            if (tree == null || !seen.Add(tree)) yield break;
            foreach (var child in tree.children)
            {
                if (child.motion is AnimationClip clip) yield return clip;
                else if (child.motion is BlendTree inner) foreach (var c in TreeClips(inner, seen)) yield return c;
            }
        }

        // A path from where its source starts, looked up further up the way VRCFury does.
        private Func<string, Transform> Resolver(Transform from, bool walksUp) => path =>
        {
            for (var root = from; root != null; root = root.parent)
            {
                var found = root.Find(path);
                if (found != null) return found;
                if (!walksUp || root == avatar) break;
            }
            return avatar.Find(path);
        };

        /// <summary>
        /// Whether a clip is the version's: one of its assets; or, no asset any more (an earlier build tool's copy), one
        /// whose every curve on the armature's bones is one of the version's own, key for key; or one whose every curve is
        /// the same version animation's, exactly or with its shape (<see cref="Shape"/>), and which has the shape of none of
        /// the person's animations. A copy with none of that is someone else's, whatever bones it moves. A copy only partly
        /// the version's, one whose curves are the person's own just as well, one named as a version animation and moving what
        /// it does with other values, or one like several version animations MCB would convert differently, stops the build.
        /// </summary>
        private bool IsVersionClip(AnimationClip clip)
        {
            if (clipIsVersion.TryGetValue(clip, out bool known)) return known;
            bool result;
            if (units == null || !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(clip))) result = isVersion(clip);
            else
            {
                var curves = Curves(clip).ToList();
                bool any = curves.Any(versionCurves.Contains), all = any && curves.All(versionCurves.Contains);
                // The same numbers in both: where the paths have a held bone still tells them apart.
                if (all && curves.All(otherCurves.Contains) && OnBones(clip).Any(b => AtHeldPath(clip, b))) return clipIsVersion[clip] = false;
                if (all && curves.All(otherAtVersionPath.Contains))
                    throw Unclear(clip, $"its curve on '{Bone(curves[0])}' is the version's and your own animation's alike");
                // Every curve exact or within the shape of one version animation (a tool changed one key slightly): the version's.
                result = all || curves.Count > 0 && ByShape(clip);
                if (!result && any)
                {
                    var unclear = curves.First(c => !versionCurves.Contains(c));
                    throw Unclear(clip, $"its curve on '{Bone(unclear)}' is not the version's while others are");
                }
            }
            clipIsVersion[clip] = result;
            return result;
        }

        // The bone of a curve as Curves writes it.
        private static string Bone(string curve) => curve.Substring(0, curve.IndexOf('|'));

        // A copy not every curve of which is the version's exactly: the version's when it has the shape of its animations.
        private bool ByShape(AnimationClip clip)
        {
            var version = versionClips.Where(v => Shape(clip, v)).ToList();
            bool person = otherClips.Any(o => Shape(clip, o));
            if (version.Count > 0 && person)
                throw Unclear(clip, $"it moves your avatar's bones like the version's animation '{version[0].name}' and your own animation "
                    + $"'{otherClips.First(o => Shape(clip, o)).name}' alike");
            if (version.Count > 0)
            {
                // Like several of the version's animations: the version's either way, as long as each would be converted alike.
                var plan = Plan(version[0]);
                var different = version.Skip(1).FirstOrDefault(v => !Plan(v).SetEquals(plan));
                if (different != null)
                    throw Unclear(clip, $"it moves your avatar's bones like the version's animations '{version[0].name}' and '{different.name}', "
                        + "which are put in your armature's units differently");
                MCBLogger.Log($"[MCB] The animation '{clip.name}' was copied and slightly changed by another build tool: it moves your avatar's bones "
                    + $"like the version's '{string.Join("', '", version.Select(v => v.name))}', so it is put in your armature's units like it.");
                return true;
            }
            if (person) return false;
            string name = BaseName(clip.name);
            var named = versionClips.FirstOrDefault(v => BaseName(v.name) == name && Signature(v).SetEquals(Signature(clip)));
            if (named != null)
                throw Unclear(clip, $"it has the name of the version's animation '{named.name}' and moves the same bones, with other values");
            return false;
        }

        // What converting a clip changes (see Convert): each curve with how deep its bone is under the armature (1, or more)
        // and whether its turns change too.
        private HashSet<string> Plan(AnimationClip clip)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            foreach (var binding in AnimationUtility.GetCurveBindings(clip).Where(b => Moves(b) || Scaling(b)))
            {
                var bone = avatar.Find(binding.path);
                if (bone == null) bone = AtVersionPath(binding.path);
                var on = HeldAt(binding.path);
                if (on?.Changes(binding) == true) result.Add(Key(clip, binding) + "|" + on.Held.VersionPath);
                if (!Moves(binding)) continue;
                int depth = VersionUnitsBuild.Depth(armature, bone, on?.Held);
                if (depth <= 0) continue;
                bool position = Array.IndexOf(Positions, binding.propertyName) >= 0;
                if (!position && !(depth == 1 && Turns(units))) continue;
                result.Add(Key(clip, binding) + "|" + Math.Min(depth, 2));
            }
            return result;
        }

        private InvalidOperationException Unclear(AnimationClip clip, string why) => new InvalidOperationException(
            $"The animation '{clip.name}' was copied by another build tool before MCB could read it, and {why}: MCB cannot tell whether it is in "
            + "the version's units or your armature's. Nothing was built. Build without that tool's change to the version's animations, "
            + "or send MCB's report (Help, Report an issue).");

        // A clip's name without what copying adds ("Tongue (Clone)", "Tongue(Clone)").
        private static string BaseName(string name)
        {
            name = (name ?? "").Trim();
            while (name.EndsWith("(Clone)", StringComparison.Ordinal)) name = name.Substring(0, name.Length - "(Clone)".Length).TrimEnd();
            return name;
        }

        // The bones and properties a clip moves on the armature (see Key).
        private HashSet<string> Signature(AnimationClip clip) => new HashSet<string>(OnBones(clip).Select(b => Key(clip, b)), StringComparer.Ordinal);

        /// <summary>
        /// Whether <paramref name="clip"/> has <paramref name="other"/>'s shape: it moves the same properties of the same bones
        /// on the armature (each bone by its place, <see cref="Key"/>, every curve counted), each curve with as many keys at the same times, and the curves coincide all along: sampled densely
        /// between every two keys (where tangents show), each is within a thousandth of the other's largest value of that
        /// property of the bone. A conversion
        /// of units changes the values a hundredfold, a slight nudge of a key does not.
        /// </summary>
        private bool Shape(AnimationClip clip, AnimationClip other)
        {
            if (clip == other) return false;
            var mine = OnBones(clip).GroupBy(b => Key(clip, b)).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
            var theirs = OnBones(other).GroupBy(b => Key(other, b)).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
            if (mine.Count == 0 || mine.Count != theirs.Count || !mine.All(pair => theirs.TryGetValue(pair.Key, out var same) && same.Count == pair.Value.Count))
                return false;
            var curves = mine.SelectMany(pair => pair.Value.Select((binding, i) => (key: pair.Key, property: binding.propertyName,
                a: AnimationUtility.GetEditorCurve(clip, binding), b: AnimationUtility.GetEditorCurve(other, theirs[pair.Key][i])))).ToList();
            // The size a curve is measured against: the largest value of that property of the bone on any axis (a
            // tongue's position is 0 on one axis and 0.0004 on another; a thousandth of 0 would take float noise for a change).
            string Property((string key, string property, AnimationCurve a, AnimationCurve b) curve)
            {
                int dot = curve.property.LastIndexOf('.');
                return curve.key.Substring(0, curve.key.Length - curve.property.Length) + (dot < 0 ? curve.property : curve.property.Substring(0, dot));
            }
            var sizes = curves.GroupBy(Property).ToDictionary(g => g.Key, g => g.Max(curve => Size(curve.b)), StringComparer.Ordinal);
            return curves.All(curve => SameShape(curve.a, curve.b, sizes[Property(curve)]));
        }

        private const int ShapeSamples = 64;

        // Where two curves with the same key times are compared: every key and many points between every two keys.
        private static IEnumerable<float> Samples(Keyframe[] keys)
        {
            if (keys.Length > 0) yield return keys[0].time;
            for (int i = 1; i < keys.Length; i++)
                for (int step = 1; step <= ShapeSamples; step++) yield return Mathf.Lerp(keys[i - 1].time, keys[i].time, step / (float)ShapeSamples);
        }

        private static float Size(AnimationCurve curve) => Samples(curve.keys).Select(t => Mathf.Abs(curve.Evaluate(t))).DefaultIfEmpty(0f).Max();

        /// <summary>Whether <paramref name="a"/> keeps within a thousandth of <paramref name="size"/> (by default <paramref name="b"/>'s largest value) of <paramref name="b"/> all along, with as many keys at the same times.</summary>
        internal static bool SameShape(AnimationCurve a, AnimationCurve b, float size = -1f)
        {
            var ka = a.keys; var kb = b.keys;
            if (ka.Length != kb.Length) return false;
            for (int i = 0; i < ka.Length; i++) if (!(Mathf.Abs(ka[i].time - kb[i].time) <= 1e-4f)) return false;
            if (size < 0f) size = Size(b);
            float tolerance = 1e-3f * Mathf.Max(size, 1e-6f);
            return Samples(kb).All(time => Mathf.Abs(a.Evaluate(time) - b.Evaluate(time)) <= tolerance);
        }

        /// <summary>The asset to use instead of <paramref name="asset"/> on the build copy: itself when it holds none of the version's animations.</summary>
        internal Object SwapOf(Object asset)
        {
            if (asset == null) return null;
            if (swapped.TryGetValue(asset, out var known)) return known;
            Object result = asset;
            switch (asset)
            {
                case AnimationClip clip when IsVersionClip(clip):
                {
                    var copy = Object.Instantiate(clip);
                    made.Add(copy);
                    copy.name = clip.name;
                    resolvers.TryGetValue(clip, out var resolve);
                    Convert(path =>
                    {
                        var bone = resolve != null ? resolve(path) : avatar.Find(path);
                        return bone != null ? bone : AtVersionPath(path);
                    }, armature, units, copy, Report, HeldAt);
                    result = copy;
                    break;
                }
                case AnimatorController controller when Clips(controller).Any(IsVersionClip):
                {
                    var copy = AnimatorControllerCopy.Of(controller, clip => SwapOf(clip) as AnimationClip);
                    made.AddRange(copy.Made);
                    // Build data, like VRCFury's own copies: kept out of nothing (its tools save or clone it).
                    foreach (var part in copy.Made) if (part != null) part.hideFlags = HideFlags.None;
                    result = copy.Controller;
                    break;
                }
                case AnimatorOverrideController overrides when AllClips(overrides).Any(IsVersionClip):
                {
                    var copy = new AnimatorOverrideController(SwapOf(overrides.runtimeAnimatorController) as RuntimeAnimatorController) { name = overrides.name };
                    made.Add(copy);
                    var pairs = new List<KeyValuePair<AnimationClip, AnimationClip>>(overrides.overridesCount);
                    overrides.GetOverrides(pairs);
                    copy.ApplyOverrides(pairs.Select(p => new KeyValuePair<AnimationClip, AnimationClip>(
                        SwapOf(p.Key) as AnimationClip, SwapOf(p.Value) as AnimationClip)).ToList());
                    result = copy;
                    break;
                }
                case BlendTree tree when Clips(tree).Any(IsVersionClip):
                {
                    var copy = AnimatorControllerCopy.Tree(tree);
                    made.Add(copy);
                    copy.children = tree.children.Select(c => { c.motion = SwapOf(c.motion) as Motion; return c; }).ToArray();
                    result = copy;
                    break;
                }
            }
            swapped[asset] = result;
            return result;
        }
    }

    // ---- Converting one clip ----

    /// <summary>
    /// Converts every bone curve of one of the version's clips (a copy) to the avatar's units: positions under the armature,
    /// the turns of the bones right under it when the armature is turned; and puts those of the bones <paramref name="held"/>
    /// tells (by the version's path) below what holds them. <paramref name="resolve"/> finds the object a path names. True when it changed any.
    /// </summary>
    internal static bool Convert(Func<string, Transform> resolve, Transform armature, NativeMeshPayloadUnits units, AnimationClip clip, Report report,
        Func<string, HeldCurves> held = null)
    {
        bool changed = false, sampled = false;
        foreach (var group in AnimationUtility.GetCurveBindings(clip).Where(b => Moves(b) || Scaling(b)).GroupBy(b => b.path).ToList())
        {
            var bone = resolve(group.Key);
            if (bone == null) continue;
            var on = held?.Invoke(group.Key);
            int depth = units != null ? Depth(armature, bone, on?.Held) : 0;
            var position = group.Where(b => Array.IndexOf(Positions, b.propertyName) >= 0).ToList();
            var rotation = group.Where(b => Array.IndexOf(Rotations, b.propertyName) >= 0 || Array.IndexOf(Eulers, b.propertyName) >= 0).ToList();
            if (position.Count > 0 && (depth > 0 || on != null && on.Moves))
            {
                sampled |= ConvertPositions(clip, position, depth, units, bone.localPosition, on?.Held.Holder);
                changed = true;
            }
            // Of the armature's units only the hips' turns change, and only under a turned armature.
            var turn = depth == 1 && Turns(units) ? units.rotation : Quaternion.identity;
            bool turns = depth == 1 && Turns(units) || on != null && on.Turns;
            if (on != null && on.Turns) turn = Quaternion.Inverse(on.Held.Holder.Rotation) * turn;
            var scales = group.Where(Scaling).ToList();
            if (on != null && !on.Held.Holder.Even && rotation.Count + scales.Count > 0)
            {
                ConvertUnevenly(clip, rotation, scales, depth == 1 && Turns(units) ? units.rotation : Quaternion.identity, on.Held.Holder, bone);
                changed = sampled = true;
                continue;
            }
            if (turns && rotation.Count > 0)
            {
                sampled |= ConvertRotations(clip, rotation, turn, bone.localRotation, on != null);
                changed = true;
            }
            if (on == null || !on.Scales || scales.Count == 0) continue;
            for (int axis = 0; axis < 3; axis++)
            {
                float by = on.Held.Holder.Scale[axis];
                if (by == 0f) continue;
                var own = scales.Where(b => b.propertyName == Scales[axis]).ToList();
                // Unity plays a size a clip leaves out at 1: said, as 1 below the holder is another size.
                if (own.Count > 0) ScaleKeys(clip, own[0], 1f / by, 0f);
                else AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(group.Key, typeof(Transform), Scales[axis]), AnimationCurve.Constant(0f, Mathf.Max(clip.length, 1f / 60f), 1f / by));
                changed = true;
            }
        }
        if (changed) report?.Converted.Add(clip.name);
        if (sampled) report?.Sampled.Add(clip.name);
        return changed;
    }

    // Under a holder scaled unevenly a bone's turn changes its scale and the reverse: both sampled, together.
    private static void ConvertUnevenly(AnimationClip clip, List<EditorCurveBinding> rotation, List<EditorCurveBinding> scales, Quaternion turn,
        NativeMeshPayloadService.Holder holder, Transform bone)
    {
        var rest = holder.Above(bone.localPosition, bone.localRotation, bone.localScale);
        var restTurn = Quaternion.Inverse(turn) * rest.rotation;
        AnimationCurve[] Curves(string[] names, List<EditorCurveBinding> of) => names.Select(name =>
        {
            var found = of.Where(b => b.propertyName == name).ToList();
            return found.Count > 0 ? AnimationUtility.GetEditorCurve(clip, found[0]) : null;
        }).ToArray();
        var angles = Curves(Eulers, rotation); var turns = Curves(Rotations, rotation); var sizes = Curves(Scales, scales);
        var times = Times(angles.Concat(turns).Concat(sizes), sample: true);
        var result = Enumerable.Range(0, 7).Select(_ => new AnimationCurve()).ToArray();
        var previous = Quaternion.identity;
        for (int n = 0; n < times.Count; n++)
        {
            float t = times[n];
            var q = restTurn;
            if (angles.Any(c => c != null))
            {
                var e = Vector3.zero;
                for (int i = 0; i < 3; i++) if (angles[i] != null) e[i] = angles[i].Evaluate(t);
                q = Quaternion.Euler(e);
            }
            else if (turns.Any(c => c != null)) for (int i = 0; i < 4; i++) q[i] = turns[i] != null ? turns[i].Evaluate(t) : 0f;
            // The clip's own values where it has any (a size it leaves out is played at 1), else where the bone rests.
            var size = rest.scale;
            if (sizes.Any(c => c != null)) for (int i = 0; i < 3; i++) size[i] = sizes[i] != null ? sizes[i].Evaluate(t) : 1f;
            var below = holder.Below(Vector3.zero, turn * q.normalized, size);
            var there = below.rotation;
            if (n > 0 && Quaternion.Dot(there, previous) < 0f) there = new Quaternion(-there.x, -there.y, -there.z, -there.w);
            previous = there;
            for (int i = 0; i < 4; i++) result[i].AddKey(new Keyframe(t, there[i]));
            for (int i = 0; i < 3; i++) result[4 + i].AddKey(new Keyframe(t, below.scale[i]));
        }
        string path = rotation.Concat(scales).First().path;
        foreach (var binding in rotation.Concat(scales)) AnimationUtility.SetEditorCurve(clip, binding, null);
        for (int i = 0; i < 7; i++)
        {
            Linear(result[i]);
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, typeof(Transform), i < 4 ? Rotations[i] : Scales[i - 4]), result[i]);
        }
    }

    // Exact for any key.
    private static void ScaleKeys(AnimationClip clip, EditorCurveBinding binding, float factor, float offset)
    {
        var curve = AnimationUtility.GetEditorCurve(clip, binding);
        var keys = curve.keys;
        for (int i = 0; i < keys.Length; i++)
        {
            keys[i].value = keys[i].value * factor + offset;
            keys[i].inTangent *= factor;
            keys[i].outTangent *= factor;
        }
        curve.keys = keys;
        AnimationUtility.SetEditorCurve(clip, binding, curve);
    }

    internal static bool Turns(NativeMeshPayloadUnits units) => units.rotation.x != 0f || units.rotation.y != 0f || units.rotation.z != 0f;

    /// <summary>A bone's position curves to the avatar's units (<paramref name="depth"/> above 0) and below its holder; true when sampled.</summary>
    private static bool ConvertPositions(AnimationClip clip, List<EditorCurveBinding> bindings, int depth, NativeMeshPayloadUnits units, Vector3 rest,
        NativeMeshPayloadService.Holder holder)
    {
        if (holder == null && (depth > 1 || !Turns(units)))
        {
            // Each axis on its own: scaled, and moved by the conversion's place at the hips.
            foreach (var binding in bindings) ScaleKeys(clip, binding, units.factor, depth == 1 ? units.position[Array.IndexOf(Positions, binding.propertyName)] : 0f);
            return false;
        }
        // The hips under a turned armature: x' = p + f·R(r)·x; then below the holder.
        var m = new float[3, 3];
        for (int j = 0; j < 3; j++)
        {
            var column = depth > 0 ? units.Offset(depth, Unit(j)) : Unit(j);
            if (holder != null) column = holder.DirectionBelow(column);
            for (int i = 0; i < 3; i++) m[i, j] = column[i];
        }
        var offset = depth > 0 ? units.Position(depth, Vector3.zero) : Vector3.zero;
        // Unity plays an axis a clip leaves out at 0: below a holder that 0 is a place like any other.
        var versionRest = holder != null ? Vector3.zero : depth > 0 ? units.VersionPosition(depth, rest) : rest;
        if (holder != null) offset = holder.Below(offset);
        return Rewrite(clip, bindings[0].path, Positions, bindings, m, new[] { offset.x, offset.y, offset.z },
            new[] { versionRest.x, versionRest.y, versionRest.z }, all: holder != null);
    }

    private static Vector3 Unit(int axis) => axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward;

    /// <summary>A bone's rotation curves under another parent (the hips' under a turned armature, a held bone's under its holder): q' = r·q; true when sampled.</summary>
    private static bool ConvertRotations(AnimationClip clip, List<EditorCurveBinding> bindings, Quaternion turn, Quaternion rest, bool all)
    {
        // As for positions: a component the clip leaves out is played at 0.
        var versionRest = all ? new Quaternion(0f, 0f, 0f, 0f) : Quaternion.Inverse(turn) * rest;
        string path = bindings[0].path;
        var eulers = bindings.Where(b => Array.IndexOf(Eulers, b.propertyName) >= 0).ToList();
        if (eulers.Count > 0)
        {
            // Euler curves interpolate angles: their turned values are no linear map of them. Sampled into quaternion
            // curves (with the quaternion curves the clip may have beside them, which then also come from the samples).
            var curves = eulers.ToDictionary(b => Array.IndexOf(Eulers, b.propertyName), b => AnimationUtility.GetEditorCurve(clip, b));
            var restEuler = all ? Vector3.zero : versionRest.eulerAngles;
            var times = Times(curves.Values, sample: true);
            var result = Enumerable.Range(0, 4).Select(_ => new AnimationCurve()).ToArray();
            var previous = Quaternion.identity;
            for (int n = 0; n < times.Count; n++)
            {
                float t = times[n];
                var e = new Vector3(curves.TryGetValue(0, out var x) ? x.Evaluate(t) : restEuler.x,
                    curves.TryGetValue(1, out var y) ? y.Evaluate(t) : restEuler.y, curves.TryGetValue(2, out var z) ? z.Evaluate(t) : restEuler.z);
                var q = turn * Quaternion.Euler(e);
                if (n > 0 && Quaternion.Dot(q, previous) < 0f) q = new Quaternion(-q.x, -q.y, -q.z, -q.w);
                previous = q;
                for (int c = 0; c < 4; c++) result[c].AddKey(new Keyframe(t, q[c]));
            }
            foreach (var binding in bindings) AnimationUtility.SetEditorCurve(clip, binding, null);
            for (int c = 0; c < 4; c++)
            {
                Linear(result[c]);
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, typeof(Transform), Rotations[c]), result[c]);
            }
            return true;
        }
        // r·q as a matrix on (x, y, z, w).
        var m = new float[4, 4];
        for (int j = 0; j < 4; j++)
        {
            var unit = new Quaternion(j == 0 ? 1 : 0, j == 1 ? 1 : 0, j == 2 ? 1 : 0, j == 3 ? 1 : 0);
            var column = turn * unit;
            for (int i = 0; i < 4; i++) m[i, j] = column[i];
        }
        return Rewrite(clip, path, Rotations, bindings, m, new float[4], new[] { versionRest.x, versionRest.y, versionRest.z, versionRest.w }, all);
    }

    /// <summary>
    /// Replaces the curves of <paramref name="properties"/> on <paramref name="path"/> by out = m·in + offset, the
    /// components the clip does not animate taken constant at <paramref name="rest"/>. Writes every output component that
    /// depends on an animated one (<paramref name="all"/>: every one, as Unity plays a component a clip leaves out at 0, which
    /// is another place below another parent) and removes the others; true when it had to sample.
    /// </summary>
    private static bool Rewrite(AnimationClip clip, string path, string[] properties, List<EditorCurveBinding> bindings, float[,] m, float[] offset, float[] rest, bool all = false)
    {
        int count = properties.Length;
        var sources = new AnimationCurve[count];
        foreach (var binding in bindings) sources[Array.IndexOf(properties, binding.propertyName)] = AnimationUtility.GetEditorCurve(clip, binding);
        float largest = 0f;
        foreach (float value in m) largest = Mathf.Max(largest, Mathf.Abs(value));
        var write = new bool[count];
        for (int i = 0; i < count; i++)
            for (int j = 0; j < count; j++)
                if (sources[j] != null && (all || Mathf.Abs(m[i, j]) > largest * 1e-6f)) write[i] = true;
        var result = Combine(sources, rest, m, offset, write, out bool sampled);
        foreach (var binding in bindings) AnimationUtility.SetEditorCurve(clip, binding, null);
        for (int i = 0; i < count; i++)
            if (write[i]) AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, typeof(Transform), properties[i]), result[i]);
        return sampled;
    }

    /// <summary>
    /// out_i(t) = Σ_j m[i, j]·in_j(t) + offset_i, a missing in_j being the constant rest_j. Unity's keys are cubic Hermite
    /// pieces (value and slope at each end): the sum is a cubic between any two key times of any input, so keys at every
    /// input's key times, with the summed values and the summed slopes on each side, give exactly the same curve. Steps
    /// convert exactly when every input steps. Weighted keys, and steps beside slopes, are sampled.
    /// </summary>
    internal static AnimationCurve[] Combine(AnimationCurve[] inputs, float[] rest, float[,] m, float[] offset, bool[] write, out bool sampled)
    {
        int outputs = write.Length, count = inputs.Length;
        var present = inputs.Where(c => c != null && c.length > 0).ToList();
        bool weighted = present.Any(c => c.keys.Any(k => k.weightedMode != WeightedMode.None));
        bool anyStep = present.Any(c => Segments(c).Any(s => s.stepped));
        bool allSteps = present.All(c => Segments(c).All(s => s.stepped));
        sampled = weighted || (anyStep && !allSteps);
        var times = Times(present, sampled);
        var result = Enumerable.Range(0, outputs).Select(_ => new AnimationCurve()).ToArray();
        foreach (float t in times)
        {
            var value = new float[outputs]; var left = new float[outputs]; var right = new float[outputs];
            for (int i = 0; i < outputs; i++) value[i] = offset[i];
            for (int j = 0; j < count; j++)
            {
                var curve = inputs[j];
                bool animated = curve != null && curve.length > 0;
                float v = animated ? curve.Evaluate(t) : rest[j], l = 0f, r = 0f;
                if (animated && !sampled && !allSteps) Slopes(curve, t, out l, out r);
                for (int i = 0; i < outputs; i++) { value[i] += m[i, j] * v; left[i] += m[i, j] * l; right[i] += m[i, j] * r; }
            }
            for (int i = 0; i < outputs; i++)
            {
                if (!write[i]) continue;
                var key = allSteps && !sampled ? new Keyframe(t, value[i], float.PositiveInfinity, float.PositiveInfinity) : new Keyframe(t, value[i], left[i], right[i]);
                result[i].AddKey(key);
            }
        }
        for (int i = 0; i < outputs; i++)
        {
            if (!write[i]) continue;
            if (sampled) Linear(result[i]);
            else
                for (int k = 0; k < result[i].length; k++)
                {
                    AnimationUtility.SetKeyBroken(result[i], k, true);
                    AnimationUtility.SetKeyLeftTangentMode(result[i], k, allSteps ? AnimationUtility.TangentMode.Constant : AnimationUtility.TangentMode.Free);
                    AnimationUtility.SetKeyRightTangentMode(result[i], k, allSteps ? AnimationUtility.TangentMode.Constant : AnimationUtility.TangentMode.Free);
                }
            if (present.Count > 0)
            {
                result[i].preWrapMode = present[0].preWrapMode;
                result[i].postWrapMode = present[0].postWrapMode;
            }
        }
        return result;
    }

    private static IEnumerable<(float start, float end, bool stepped)> Segments(AnimationCurve curve)
    {
        var keys = curve.keys;
        for (int i = 0; i + 1 < keys.Length; i++)
            yield return (keys[i].time, keys[i + 1].time, float.IsInfinity(keys[i].outTangent) || float.IsInfinity(keys[i + 1].inTangent));
    }

    // How long before a step its value is sampled: the straight line to the new one is over within it, shorter than any frame.
    private const float BeforeStep = 1e-4f;

    // Every input's key times; with sample, also SampleRate a second between the first and the last, and just before each step.
    private static List<float> Times(IEnumerable<AnimationCurve> curves, bool sample)
    {
        var present = curves.Where(c => c != null).ToList();
        var times = new SortedSet<float>(present.SelectMany(c => c.keys.Select(k => k.time)));
        if (sample && times.Count > 1)
        {
            float first = times.Min, last = times.Max;
            for (int n = 1; first + n / SampleRate < last; n++) times.Add(first + n / SampleRate);
            foreach (var step in present.SelectMany(Segments).Where(s => s.stepped && s.end - s.start > BeforeStep)) times.Add(step.end - BeforeStep);
        }
        return times.ToList();
    }

    /// <summary>A Hermite curve's slope just before and just after <paramref name="t"/> (0 where it is clamped).</summary>
    internal static void Slopes(AnimationCurve curve, float t, out float left, out float right)
    {
        left = right = 0f;
        var keys = curve.keys;
        if (keys.Length < 2 || t < keys[0].time || t > keys[keys.Length - 1].time) return;
        for (int i = 0; i < keys.Length; i++)
        {
            if (keys[i].time == t)
            {
                left = i > 0 ? keys[i].inTangent : 0f;
                right = i + 1 < keys.Length ? keys[i].outTangent : 0f;
                return;
            }
            if (i + 1 < keys.Length && keys[i].time < t && t < keys[i + 1].time)
            {
                Keyframe a = keys[i], b = keys[i + 1];
                float dt = b.time - a.time, s = (t - a.time) / dt;
                float slope = (6 * s * s - 6 * s) * (a.value - b.value) / dt + (3 * s * s - 4 * s + 1) * a.outTangent + (3 * s * s - 2 * s) * b.inTangent;
                left = right = slope;
                return;
            }
        }
    }

    private static void Linear(AnimationCurve curve)
    {
        for (int i = 0; i < curve.length; i++)
        {
            AnimationUtility.SetKeyLeftTangentMode(curve, i, AnimationUtility.TangentMode.Linear);
            AnimationUtility.SetKeyRightTangentMode(curve, i, AnimationUtility.TangentMode.Linear);
        }
    }
}

// On the build copy, just before VRCFury builds the avatar (-10000): the build tools before it (MCB's own steps, the
// attachments) are done with the version's animations as they are, and VRCFury and every tool after it read them in the
// avatar's units. MCB's correctives add their position offsets later (-9000), in the avatar's units already.
internal sealed class VersionUnitsBuildHook : BuildStep
{
    public override BuildPhase Phase => BuildPhase.LastBeforeVrcFury;
    public override string Owner => "MCB";
    public override bool Run(BuildContext context) => McbBuildSteps.Run(VersionUnitsBuild.ConvertBeforeBuild, context.Avatar);
}
