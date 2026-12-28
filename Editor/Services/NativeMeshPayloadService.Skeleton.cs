#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

public static partial class NativeMeshPayloadService
{
    // Custom geometry can introduce weighted bones absent from the original FBX.
    // Record only newly created objects so reset and the transition Undo transaction own them.
    private static void EnsurePayloadBones(Transform root, NativeMeshPayloadAsset payload)
    {
        var owner = root.GetComponentInChildren<MyCustomBase>(true);
        var definitions = (payload.bones ?? new List<NativeMeshPayloadBone>())
            .Where(b => b != null).ToDictionary(b => b.path, StringComparer.Ordinal);
        var needed = CollectPayloadBonePaths(payload.renderers);
        var versionNames = BoneNamesOf(payload);
        foreach (string path in needed.OrderBy(p => p.Count(c => c == '/')))
        {
            VersionCustomization.ValidatePath(path);
            var existing = ResolveAvatarTransform(root, path);
            int slash = path.LastIndexOf('/');
            var parent = slash < 0 ? root : ResolveAvatarTransform(root, path.Substring(0, slash));
            if (parent == null) throw new InvalidOperationException("Your avatar has no bone where the version adds '" + path + "' (its parent is missing or renamed). Nothing was changed. Undo the bone change and try again.");
            if (existing != null)
            {
                // A top-level object of the version (the armature) stays where the avatar has it (root/Model/Armature).
                if (existing.parent != parent && slash >= 0 && !HeldBelow(parent, existing, versionNames))
                {
                    if (owner == null || parent.IsChildOf(existing)) throw new InvalidOperationException("The version would put '" + path + "' under one of its own children on your avatar. Nothing was changed. Move that bone back where the base has it and try again.");
                    // Unity silently refuses reparenting model-prefab children. Unpack only when
                    // this payload actually changes hierarchy, within the version Undo transaction.
                    var instance = PrefabUtility.GetOutermostPrefabInstanceRoot(existing.gameObject);
                    if (instance != null && instance.transform != root && !instance.transform.IsChildOf(root))
                        throw new InvalidOperationException("Your avatar is inside another prefab, so MCB cannot move its bones. Nothing was changed. Unpack that prefab (right-click > Prefab > Unpack) and try again.");
                    VersionPoseLedgerService.UnpackFor(existing);
                    Undo.RecordObject(owner, "Track custom skeleton parent");
                    if (!owner.nativeMeshOriginalParents.Any(p => p.target == existing))
                        owner.nativeMeshOriginalParents.Add(new NativeMeshOriginalParent { target = existing, parent = existing.parent });
                    Undo.SetTransformParent(existing, parent, "Apply custom skeleton hierarchy");
                    if (existing.parent != parent) throw new InvalidOperationException("Unity refused to move '" + path + "' for the version. Nothing was changed. Unpack the avatar's prefab and try again.");
                    EditorUtility.SetDirty(owner);
                }
                continue;
            }
            // A bone the version adds is always MCB's own, even when clothing has a bone of that name.
            string name = GetLastPathSegment(path);
            if (owner == null || !definitions.TryGetValue(path, out var definition))
                throw new InvalidOperationException("This version's download is incomplete (no definition for the bone '" + path + "'). Nothing was changed. Delete the version from the list and download it again.");
            var bone = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(bone, "Create custom mesh bone");
            bone.transform.SetParent(parent, false);
            bone.transform.localPosition = definition.localPosition;
            bone.transform.localRotation = definition.localRotation;
            bone.transform.localScale = definition.localScale;
            // An object of the person's with that name already there (clothing's own TopFut_L): MCB's bone comes first,
            // so every path lookup (animations, Transform.Find) finds the version's bone. Removing it on going back puts
            // the order back.
            var sameNamed = Enumerable.Range(0, parent.childCount).Select(parent.GetChild).Where(t => t != bone.transform && t.name == name).ToList();
            if (sameNamed.Count > 0)
            {
                bone.transform.SetSiblingIndex(sameNamed.Min(t => t.GetSiblingIndex()));
                MCBLogger.Log($"[MCB] Your avatar has its own '{AnimationUtility.CalculateTransformPath(sameNamed[0], root)}' where the version adds that bone: "
                    + "MCB adds its own bone first and leaves yours as it is.");
            }
            Undo.RecordObject(owner, "Track custom mesh bone");
            owner.nativeMeshGeneratedBones.Add(bone);
            EditorUtility.SetDirty(owner);
        }
    }

    // Every bone name the version's skeleton has.
    private static HashSet<string> BoneNamesOf(NativeMeshPayloadAsset payload) => new HashSet<string>(
        (payload.bones ?? new List<NativeMeshPayloadBone>()).Where(b => b?.path != null).Select(b => b.path)
            .Concat((payload.authoringPoseBones ?? new List<NativeMeshPayloadAuthoringPoseBone>()).Where(b => b?.path != null).Select(b => b.path))
            .Concat(CollectPayloadBonePaths(payload.renderers)).Select(GetLastPathSegment), StringComparer.Ordinal);

    /// <summary>
    /// Whether the avatar holds <paramref name="bone"/> below <paramref name="parent"/> through bones of its own that the
    /// version's skeleton does not have: Rexouium 1.7 hangs the ears and hair on "HeadGRP", a child of the head that its
    /// face tracking moves, where Rexouium 1.6 (Ultirex V5) hangs them on the head. Such a bone stays there: moved to the
    /// head, it stopped following what moves "HeadGRP".
    /// </summary>
    private static bool HeldBelow(Transform parent, Transform bone, HashSet<string> versionNames)
    {
        if (parent == null || bone.parent == parent || !bone.IsChildOf(parent) || bone == parent) return false;
        for (var between = bone.parent; between != parent; between = between.parent)
            if (versionNames.Contains(between.name)) return false;
        return true;
    }

    // Where the version's parent of a bone it finds at path is on the avatar, when the avatar holds the bone further below it.
    private static Transform HeldFrom(Transform avatarRoot, Transform bone, string path)
    {
        int slash = path.Trim('/').LastIndexOf('/');
        if (slash < 0 || bone.parent == null) return null;
        string parentPath = path.Trim('/').Substring(0, slash);
        if (bone.parent.name == GetLastPathSegment(parentPath)) return null;
        var parent = ResolveAvatarTransform(avatarRoot, parentPath);
        return parent != null && parent != bone.parent && bone.parent.IsChildOf(parent) ? parent : null;
    }

    /// <summary>
    /// What stands between the version's parent of a bone and the object that holds the bone on the avatar: values below the
    /// former as values below the latter, and back. Positions go through each object in turn, so they are exact whatever the
    /// scales. Under a holder scaled unevenly, a turned bone would have to be sheared to look as the version has it, which no
    /// transform does: it gets the directions and lengths of the version's axes instead.
    /// </summary>
    internal sealed class Holder
    {
        // From the object right under the version's parent down to the one holding the bone.
        private readonly List<Transform> chain = new List<Transform>();
        /// <summary>Whether every scale is the same on all axes: turns and scales just multiply then.</summary>
        public readonly bool Even = true;
        public readonly Quaternion Rotation = Quaternion.identity;
        public readonly Vector3 Scale = Vector3.one;

        public Holder(Transform above, Transform holder)
        {
            for (var t = holder; t != null && t != above; t = t.parent) chain.Insert(0, t);
            foreach (var t in chain)
            {
                var s = t.localScale;
                Even &= Mathf.Abs(s.x - s.y) <= 1e-5f * Mathf.Abs(s.x) && Mathf.Abs(s.x - s.z) <= 1e-5f * Mathf.Abs(s.x);
                Rotation *= t.localRotation;
                Scale = Vector3.Scale(Scale, s);
            }
        }

        public Vector3 Below(Vector3 position)
        {
            foreach (var t in chain) position = DivideScale(Quaternion.Inverse(t.localRotation) * (position - t.localPosition), t.localScale);
            return position;
        }

        /// <summary>A difference of positions.</summary>
        public Vector3 DirectionBelow(Vector3 direction)
        {
            foreach (var t in chain) direction = DivideScale(Quaternion.Inverse(t.localRotation) * direction, t.localScale);
            return direction;
        }

        public Vector3 Above(Vector3 position)
        {
            for (int i = chain.Count - 1; i >= 0; i--) position = chain[i].localPosition + chain[i].localRotation * Vector3.Scale(chain[i].localScale, position);
            return position;
        }

        private Vector3 DirectionAbove(Vector3 direction)
        {
            for (int i = chain.Count - 1; i >= 0; i--) direction = chain[i].localRotation * Vector3.Scale(chain[i].localScale, direction);
            return direction;
        }

        public (Vector3 position, Quaternion rotation, Vector3 scale) Below(Vector3 position, Quaternion rotation, Vector3 scale) =>
            Axes(DirectionBelow, rotation, scale, out var turned, out var scaled) ? (Below(position), turned, scaled)
                : (Below(position), Quaternion.Inverse(Rotation) * rotation, DivideScale(scale, Scale));

        public (Vector3 position, Quaternion rotation, Vector3 scale) Above(Vector3 position, Quaternion rotation, Vector3 scale) =>
            Axes(DirectionAbove, rotation, scale, out var turned, out var scaled) ? (Above(position), turned, scaled)
                : (Above(position), Rotation * rotation, Vector3.Scale(Scale, scale));

        // Under uneven scales: where the bone's own axes go, as a rotation and lengths. False when they are even (the turns
        // and scales just multiply), or the holder mirrors or flattens them (no rotation says it).
        private bool Axes(Func<Vector3, Vector3> through, Quaternion rotation, Vector3 scale, out Quaternion turned, out Vector3 scaled)
        {
            turned = rotation; scaled = scale;
            if (Even) return false;
            // The axes' directions first, then the scale along them: an axis scaled to nothing keeps its direction.
            Vector3 x = through(rotation * Vector3.right), y = through(rotation * Vector3.up), z = through(rotation * Vector3.forward);
            float size = x.magnitude * y.magnitude * z.magnitude;
            if (!(size > 0f) || Vector3.Dot(Vector3.Cross(x, y), z) <= 1e-4f * size) return false;
            turned = Quaternion.LookRotation(z, y);
            scaled = Vector3.Scale(scale, new Vector3(x.magnitude, y.magnitude, z.magnitude));
            return true;
        }
    }

    /// <summary>A bone of the installed version the avatar holds elsewhere than the version's skeleton has it (<see cref="HeldBelow"/>).</summary>
    internal sealed class HeldBone
    {
        /// <summary>Its path on the version's skeleton (the version's animations and modes use it), and on the avatar.</summary>
        public string VersionPath, Path;
        /// <summary>The bone, and the version's parent of it, both on the avatar.</summary>
        public Transform Bone, From;
        public Holder Holder;
    }

    // Values the version writes below its own parent of a bone, as local values below what holds the bone on the avatar.
    private static void ThroughHolder(Transform avatarRoot, Transform bone, string path, ref Vector3 position, ref Quaternion rotation, ref Vector3 scale)
    {
        var from = HeldFrom(avatarRoot, bone, path);
        if (from != null) (position, rotation, scale) = new Holder(from, bone.parent).Below(position, rotation, scale);
    }

    /// <summary>
    /// The bones of the installed version the avatar holds elsewhere than the version's skeleton has them, the deepest of
    /// the version's paths first: a path is told by the first it starts with (<see cref="OnAvatar"/>).
    /// </summary>
    internal static List<HeldBone> HeldBones(Transform avatarRoot)
    {
        var held = new Dictionary<string, HeldBone>(StringComparer.Ordinal);
        if (avatarRoot == null) return new List<HeldBone>();
        using var skeletonScope = OwnSkeleton.Scope();
        // The meshes the install put on, too: a renderer may show an edited copy of one (Mixer's, a build tool's) by now.
        var installed = avatarRoot.GetComponentInChildren<MyCustomBase>(true)?.appliedUnits?.renderers;
        var payloads = avatarRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true).Select(r => r.sharedMesh)
            .Concat((installed ?? new List<InstalledRenderer>()).Select(r => r?.mesh)).Where(m => m != null).Distinct()
            .Select(m => AssetDatabase.LoadAssetAtPath<NativeMeshPayloadAsset>(AssetDatabase.GetAssetPath(m)))
            .Where(p => p != null).Distinct();
        foreach (var payload in payloads)
            foreach (string path in BonePathsOf(payload))
            {
                if (held.ContainsKey(path)) continue;
                var bone = ResolveAvatarTransform(avatarRoot, path);
                var from = bone != null ? HeldFrom(avatarRoot, bone, path) : null;
                if (from != null)
                    held[path] = new HeldBone { VersionPath = path, Path = AnimationUtility.CalculateTransformPath(bone, avatarRoot), Bone = bone, From = from,
                        Holder = new Holder(from, bone.parent) };
            }
        return held.Values.OrderByDescending(h => h.VersionPath.Count(c => c == '/')).ThenBy(h => h.VersionPath, StringComparer.Ordinal).ToList();
    }

    /// <summary>Where the avatar has what the version names <paramref name="path"/>: a held bone, or something below one, or that same path.</summary>
    internal static string OnAvatar(List<HeldBone> held, string path)
    {
        foreach (var bone in held)
            if (path == bone.VersionPath || path != null && path.StartsWith(bone.VersionPath + "/", StringComparison.Ordinal))
                return bone.Path + path.Substring(bone.VersionPath.Length);
        return path;
    }

    /// <summary>
    /// The bone paths (from the avatar's root, the version's names) that <paramref name="payload"/> puts on the avatar when it
    /// goes on: the bones it weights and their parents, whether the avatar has them already, gets them added or moved there.
    /// </summary>
    internal static HashSet<string> BonePathsOf(NativeMeshPayloadAsset payload) =>
        payload == null ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(CollectPayloadBonePaths(payload.renderers).Select(p => p.Trim('/')), StringComparer.Ordinal);

    public static void RestoreOriginalBoneParents(MyCustomBase owner)
    {
        Undo.RecordObject(owner, "Restore original skeleton hierarchy");
        foreach (var original in owner.nativeMeshOriginalParents.AsEnumerable().Reverse())
            if (original.target != null && original.parent != null)
                Undo.SetTransformParent(original.target, original.parent, "Restore original skeleton hierarchy");
        owner.nativeMeshOriginalParents.Clear();
        EditorUtility.SetDirty(owner);
    }

    public static void RemoveGeneratedBones(MyCustomBase owner)
    {
        Undo.RecordObject(owner, "Restore original mesh skeleton");
        foreach (var bone in owner.nativeMeshGeneratedBones.AsEnumerable().Reverse())
            if (bone != null) Undo.DestroyObjectImmediate(bone);
        owner.nativeMeshGeneratedBones.Clear();
        EditorUtility.SetDirty(owner);
    }
}
#endif
