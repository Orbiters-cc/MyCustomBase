#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MCBEditorUtils;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Orbiters.Toolkit.Editor;
using Orbiters.Toolkit.Editor.Meshes;

// Putting a payload on an avatar: renderers, bones, pose.
public static partial class NativeMeshPayloadService
{
    /// <summary>The custom model's renderer for an avatar renderer's mapping: by its path in the model, else its mesh's or its own name.</summary>
    internal static SkinnedMeshRenderer ResolveCustomRenderer(Transform customRoot, ModelFileSmrPathData entry)
    {
        if (customRoot == null || entry == null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(entry.fbxMeshPath))
        {
            var transform = FindTransformByRelativePath(customRoot, entry.fbxMeshPath);
            var renderer = transform != null ? transform.GetComponent<SkinnedMeshRenderer>() : null;
            if (renderer != null)
            {
                return renderer;
            }
        }

        var renderers = customRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        if (!string.IsNullOrWhiteSpace(entry.meshName))
        {
            var byMesh = renderers.FirstOrDefault(renderer =>
                renderer != null &&
                renderer.sharedMesh != null &&
                string.Equals(renderer.sharedMesh.name, entry.meshName, StringComparison.Ordinal));
            if (byMesh != null)
            {
                return byMesh;
            }
        }

        if (!string.IsNullOrWhiteSpace(entry.rendererName))
        {
            return renderers.FirstOrDefault(renderer =>
                renderer != null &&
                string.Equals(renderer.transform.name, entry.rendererName, StringComparison.Ordinal));
        }

        return null;
    }

    internal static void ApplyPayloadToAvatar(Transform avatarRoot, NativeMeshPayloadAsset payload)
    {
        if (avatarRoot == null || payload == null)
        {
            return;
        }
        using var skeletonScope = OwnSkeleton.Scope();
        // An armature at another scale (a centimetre rig) gets the version in its units, before any bone is written.
        payload = InAvatarUnits(avatarRoot, payload);

        // Reject incomplete associations before assigning any mesh. Positional bone
        // fallback can silently bind a skin weight to the wrong joint after rig edits.
        var records = payload.renderers ?? new List<NativeMeshPayloadRenderer>();
        EnsurePayloadBones(avatarRoot, payload);
        using var bonesInPlace = OwnSkeleton.ForAvatar(avatarRoot).Unchanging();
        var targets = new SkinnedMeshRenderer[records.Count];
        for (int i = 0; i < records.Count; i++)
        {
            var record = records[i];
            if (record?.mesh == null) throw new InvalidDataException("Advanced mesh payload contains a missing mesh.");
            var renderer = ResolveAvatarRenderer(avatarRoot, record);
            if (renderer == null)
                throw new InvalidOperationException($"MCB cannot find your avatar's '{record.avatarPath}' (it was deleted, or renamed so it no longer looks like the base's). Nothing was changed. Put it back or give it its name again, then try again.");
            int duplicate = Array.IndexOf(targets, renderer);
            if (duplicate >= 0)
                throw new InvalidOperationException($"The version's parts '{records[duplicate].avatarPath}' and '{record.avatarPath}' would both go on your avatar's '{renderer.name}'. Nothing was changed. Rename the extra '{renderer.name}' (clothing or a copy) and try again.");
            var bones = ResolveBoneArray(avatarRoot, record.bonePaths, renderer);
            if (bones.Length != (record.bonePaths?.Count ?? 0)
                || (record.mesh.bindposes.Length > 0 && bones.Length != record.mesh.bindposes.Length))
                throw new InvalidOperationException($"Your avatar is missing bones the version's '{record.avatarPath}' needs (renamed or deleted). Nothing was changed. Undo the bone changes and try again.");
            targets[i] = renderer;
        }

        var total = System.Diagnostics.Stopwatch.StartNew();
        var step = System.Diagnostics.Stopwatch.StartNew();
        int rendererTotal = records.Count;
        for (int rendererIndex = 1; rendererIndex <= rendererTotal; rendererIndex++)
        {
            var record = records[rendererIndex - 1];
            var targetRenderer = targets[rendererIndex - 1];
            var rendererStep = System.Diagnostics.Stopwatch.StartNew();

            ApplyPayloadBoneTransformsForRenderer(avatarRoot, targetRenderer, payload, record);

            // The renderer's own object keeps the person's parent and pose (a body under a "Meshes" folder).
            Undo.RecordObject(targetRenderer, "Apply Native Mesh Payload");

            var bonePaths = record.bonePaths ?? new List<string>();
            var resolvedBones = ResolveBoneArray(avatarRoot, bonePaths, targetRenderer);
            if (record.mesh.bindposes != null && record.mesh.bindposes.Length > 0 && record.mesh.bindposes.Length != resolvedBones.Length)
            {
                MCBLogger.LogWarning($"[NativeMeshPayload] Renderer '{targetRenderer.name}' resolved {resolvedBones.Length} bones for {record.mesh.bindposes.Length} bindposes. The mesh may deform incorrectly.");
            }
            if (resolvedBones.Length == bonePaths.Count && resolvedBones.Length > 0)
            {
                targetRenderer.bones = resolvedBones;
            }
            else if (bonePaths.Count > 0)
            {
                MCBLogger.LogWarning($"[NativeMeshPayload] Could not resolve all bones for renderer '{targetRenderer.name}'. Resolved {resolvedBones.Length}/{bonePaths.Count}; the mesh may deform incorrectly.");
            }

            var rootBone = ResolveAvatarTransform(avatarRoot, record.rootBonePath);
            if (rootBone == null && !string.IsNullOrWhiteSpace(record.rootBonePath))
            {
                rootBone = ResolveBoneByName(targetRenderer, GetLastPathSegment(record.rootBonePath));
            }
            if (rootBone != null)
            {
                targetRenderer.rootBone = rootBone;
            }

            if (targetRenderer.sharedMesh != record.mesh) {
                DescriptorFaceShapes.Assign(targetRenderer, record.mesh);
                RefreshSkinnedRenderer(targetRenderer, record.mesh);
            }
            EditorUtility.SetDirty(targetRenderer);
            MCBLogger.Log(
                $"[NativeMeshPayloadProfile] Applied renderer {rendererIndex}/{rendererTotal} '{targetRenderer.name}' " +
                $"mesh='{record.mesh.name}' bones={(record.bonePaths?.Count ?? 0)} verts={record.mesh.vertexCount}: " +
                $"step={rendererStep.Elapsed.TotalMilliseconds:F1} ms total={total.Elapsed.TotalMilliseconds:F1} ms");
            step.Restart();
        }
        LogApplyProfile("Finished renderer mesh assignment", step, total, $"renderers={rendererTotal}");
        // The units this version went on in: what the upload build and going back read, whatever renderers show later.
        RecordUnits(avatarRoot, payload, targets);
    }

    /// <param name="basePoseFbxPath">The original base model the avatar is on. A plain payload's skeleton is the version
    /// model's own rest pose (Ultirex's is a star pose); with this model the avatar keeps the base's pose instead.</param>
    /// <param name="versionHumanoid">The version's own humanoid (its default avatar): which of its bones each limb is, for
    /// avatars whose humanoid limbs are other bones than the ones the body hangs on (a Digitigrade rig's Planti_* legs).</param>
    /// <param name="last">False while more of the version's payloads follow: keeping the base's pose and measuring every
    /// renderer's bounds look at the whole avatar, so they are done once, on the final pose.</param>
    public static void ApplyPayloadAuthoringPose(Transform avatarRoot, NativeMeshPayloadAsset payload, string basePoseFbxPath = null, Avatar versionHumanoid = null, bool last = true)
    {
        if (avatarRoot == null || payload == null)
        {
            return;
        }

        if (payload.authoringPoseBones == null || payload.authoringPoseBones.Count == 0)
        {
            throw new InvalidDataException("Native mesh payload is missing required authoring pose data.");
        }
        using var skeletonScope = OwnSkeleton.Scope();
        using var bonesInPlace = OwnSkeleton.ForAvatar(avatarRoot).Unchanging();
        payload = InAvatarUnits(avatarRoot, payload);
        var units = payload.units != null && payload.units.Converts ? payload.units : null;

        var payloadBonesByPath = (payload.bones ?? new List<NativeMeshPayloadBone>())
            .Where(bone => bone != null && !string.IsNullOrWhiteSpace(bone.path))
            .GroupBy(bone => bone.path, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        ApplyPayloadStructuralBoneTransforms(avatarRoot, payload);
        // Plain payloads name no source model: their absolute custom skeleton is the authoring pose.
        Transform sourceRoot = ResolveSourcePoseRoot(payload.sourceFbxPath);
        // The payload names the creator's model path. A buyer's copy of that same original may live elsewhere (a moved or
        // renamed package folder): the avatar's own base model is then the source.
        if (sourceRoot == null && !string.IsNullOrEmpty(payload.sourceFbxPath) && IsModelWithHash(basePoseFbxPath, payload.sourceFbxHash))
        {
            sourceRoot = ResolveSourcePoseRoot(basePoseFbxPath);
        }
        // Another original (a different release of the base) keeps the payload's own skeleton, which its meshes are bound to.
        if (sourceRoot == null && !string.IsNullOrEmpty(payload.sourceFbxPath))
        {
            MCBLogger.Log($"[NativeMeshPayload] This avatar's original is not '{payload.sourceFbxPath}': the payload's own skeleton is the authoring pose.");
        }

        int applied = 0;
        var missingPose = new List<string>();
        var skinningPose = BonePathsOf(payload);
        foreach (var poseBone in payload.authoringPoseBones)
        {
            if (poseBone == null || string.IsNullOrWhiteSpace(poseBone.path))
            {
                continue;
            }

            var target = ResolveAvatarTransform(avatarRoot, poseBone.path);
            if (target == null)
            {
                if (!IsRendererObject(avatarRoot, payload, poseBone.path) && Deforms(skinningPose, poseBone.path)) missingPose.Add(poseBone.path);
                continue;
            }

            // A payload in the avatar's units holds where its armature is relative to the root (the conversion's): the
            // source model's armature is in the version's units.
            var source = sourceRoot != null && !(units != null && units.Converts && units.Depth(poseBone.path) == 0)
                ? FindTransformByRelativePath(sourceRoot, poseBone.path) : null;
            Vector3 targetPosition;
            Quaternion targetRotation;
            Vector3 targetScale;
            int depth = units != null ? units.Depth(poseBone.path) : -1;
            if (source != null)
            {
                // The source model is in the version's units; the pose's offsets are in the avatar's already.
                targetPosition = (units != null ? units.Position(depth, source.localPosition) : source.localPosition) + poseBone.localPositionOffset;
                targetRotation = (units != null ? units.Rotation(depth, source.localRotation) : source.localRotation) * poseBone.localRotationDelta;
                targetScale = Vector3.Scale(source.localScale, poseBone.localScaleMultiplier);
            }
            else if (payloadBonesByPath.TryGetValue(poseBone.path, out var payloadBone))
            {
                targetPosition = payloadBone.localPosition;
                targetRotation = payloadBone.localRotation;
                targetScale = payloadBone.localScale;
            }
            else
            {
                // The payload's skeleton holds bones only: a renderer's own transform keeps its place without a source model.
                if (sourceRoot != null) MCBLogger.LogWarning($"[NativeMeshPayload] Could not resolve authoring base transform '{poseBone.path}'.");
                continue;
            }

            if (!SetBone(avatarRoot, target, poseBone.path, targetPosition, targetRotation, targetScale, "Apply Native Mesh Authoring Pose", units != null)) continue;
            applied++;
        }

        WarnMissingBones(missingPose, "authoring pose");
        AvatarDefinitionGenerationService.ApplyNativeMeshAvatar(avatarRoot, payload);
        if (last)
        {
            if (string.IsNullOrEmpty(payload.sourceFbxPath) && !string.IsNullOrEmpty(basePoseFbxPath)) KeepBasePose(avatarRoot, basePoseFbxPath, versionHumanoid);
            RefreshAvatarSkinnedRenderers(avatarRoot, payload.payloadHash != null && payload.payloadHash.StartsWith("raw:", StringComparison.Ordinal));
        }
        MCBLogger.Log($"[NativeMeshPayload] Applied authoring pose deltas to {applied}/{payload.authoringPoseBones.Count} transforms.");
    }

    /// <summary>
    /// What <see cref="ApplyPayloadAuthoringPose"/> wrote on this avatar, taken off: for each transform the authoring pose
    /// of a payload whose meshes are on the avatar posed, the local pose it had before that payload (what was changed on
    /// top of the payload's pose since is kept). Only payloads whose original model is in the project (the pose they wrote
    /// is that model's rest plus their deltas).
    /// </summary>
    internal static Dictionary<Transform, (Vector3 position, Quaternion rotation, Vector3 scale)> InstalledAuthoringPoseUndone(Transform avatarRoot)
    {
        var result = new Dictionary<Transform, (Vector3 position, Quaternion rotation, Vector3 scale)>();
        if (avatarRoot == null) return result;
        var payloads = avatarRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true)
            .Select(r => r.sharedMesh != null ? AssetDatabase.LoadAssetAtPath<NativeMeshPayloadAsset>(AssetDatabase.GetAssetPath(r.sharedMesh)) : null)
            .Where(p => p != null && p.authoringPoseBones != null).Distinct();
        foreach (var payload in payloads)
        {
            var sourceRoot = ResolveSourcePoseRoot(payload.sourceFbxPath);
            if (sourceRoot == null) continue;
            var bones = new List<(Transform target, Transform source, NativeMeshPayloadAuthoringPoseBone pose)>();
            var held = new List<(Transform target, Transform source, NativeMeshPayloadAuthoringPoseBone pose)>();
            var units = payload.units != null && payload.units.Converts ? payload.units : null;
            foreach (var poseBone in payload.authoringPoseBones)
            {
                if (poseBone == null || string.IsNullOrWhiteSpace(poseBone.path)) continue;
                // A payload in the avatar's units never posed the avatar's armature.
                if (units != null && units.Depth(poseBone.path) == 0) continue;
                var target = ResolveAvatarTransform(avatarRoot, poseBone.path);
                var source = FindTransformByRelativePath(sourceRoot, poseBone.path);
                if (target != null && source != null) (HeldFrom(avatarRoot, target, poseBone.path) != null ? held : bones).Add((target, source, poseBone));
            }
            var undone = AuthoringPoseUndone(bones, units);
            foreach (var pair in undone)
                if (!result.ContainsKey(pair.Key)) result[pair.Key] = pair.Value;
            // A bone the avatar keeps on its own holder was written through it: undone below the version's parent of it.
            if (undone.Count > 0)
                foreach (var (target, source, pose) in held)
                {
                    if (result.ContainsKey(target)) continue;
                    var above = new Holder(HeldFrom(avatarRoot, target, pose.path), target.parent)
                        .Above(target.localPosition, target.localRotation, target.localScale);
                    int depth = units != null ? units.Depth(pose.path) : -1;
                    var (position, rotation, scale) = AuthoringPoseUndone(units != null ? units.Position(depth, source.localPosition) : source.localPosition,
                        units != null ? units.Rotation(depth, source.localRotation) : source.localRotation, source.localScale, pose,
                        above.position, above.rotation, above.scale);
                    ThroughHolder(avatarRoot, target, pose.path, ref position, ref rotation, ref scale);
                    result[target] = (position, rotation, scale);
                }
        }
        return result;
    }

    /// <summary>
    /// The bones' local poses without one payload's authoring pose; none when the avatar does not hold that pose: most of
    /// the bones it moves are at their source rest instead (MCB 1.14.6 going back from an install over such a version left
    /// its meshes on the original pose). Taking a pose off bones that never had it cancels the next version's pose.
    /// </summary>
    /// <param name="units">The payload's conversion to the avatar's units (its sources are in the version's), or null.</param>
    internal static Dictionary<Transform, (Vector3 position, Quaternion rotation, Vector3 scale)> AuthoringPoseUndone(
        IEnumerable<(Transform target, Transform source, NativeMeshPayloadAuthoringPoseBone pose)> bones, NativeMeshPayloadUnits units = null)
    {
        var result = new Dictionary<Transform, (Vector3 position, Quaternion rotation, Vector3 scale)>();
        int atWritten = 0, atRest = 0;
        // A tenth of a millimetre in the avatar's units.
        float near = 1e-4f * (units != null ? units.factor : 1f);
        bool Near(Transform t, Vector3 position, Quaternion rotation) =>
            Vector3.Distance(t.localPosition, position) < near && Quaternion.Angle(t.localRotation, rotation) < 0.05f;
        foreach (var (target, source, pose) in bones)
        {
            if (result.ContainsKey(target)) continue;
            int depth = units != null ? units.Depth(pose.path) : -1;
            var sourcePosition = units != null ? units.Position(depth, source.localPosition) : source.localPosition;
            var sourceRotation = units != null ? units.Rotation(depth, source.localRotation) : source.localRotation;
            result[target] = AuthoringPoseUndone(sourcePosition, sourceRotation, source.localScale, pose,
                target.localPosition, target.localRotation, target.localScale);
            if (pose.localPositionOffset.magnitude < near && Quaternion.Angle(pose.localRotationDelta, Quaternion.identity) < 0.05f) continue;
            if (Near(target, sourcePosition + pose.localPositionOffset, sourceRotation * pose.localRotationDelta)) atWritten++;
            else if (Near(target, sourcePosition, sourceRotation)) atRest++;
        }
        if (atRest > atWritten)
        {
            MCBLogger.Log($"[NativeMeshPayload] The installed version's pose is not on the avatar ({atRest} of its posed bones at the original rest, {atWritten} at its pose): nothing to take off.");
            result.Clear();
        }
        return result;
    }

    // The inverse of one bone's authoring pose: the payload wrote source + delta; whatever differs from that now stays on top.
    internal static (Vector3 position, Quaternion rotation, Vector3 scale) AuthoringPoseUndone(Vector3 sourcePosition, Quaternion sourceRotation,
        Vector3 sourceScale, NativeMeshPayloadAuthoringPoseBone poseBone, Vector3 position, Quaternion rotation, Vector3 scale)
    {
        var writtenRotation = sourceRotation * poseBone.localRotationDelta;
        var writtenScale = Vector3.Scale(sourceScale, poseBone.localScaleMultiplier);
        return (position - poseBone.localPositionOffset,
            (sourceRotation * (Quaternion.Inverse(writtenRotation) * rotation)).normalized,
            Vector3.Scale(sourceScale, DivideScale(scale, writtenScale)));
    }

    // Limb bones and the humanoid bone each one points at. The spine, neck and head keep the version's own shape.
    private static readonly (HumanBodyBones bone, HumanBodyBones toward)[] PoseLimbs =
    {
        (HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg), (HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot), (HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes),
        (HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg), (HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot), (HumanBodyBones.RightFoot, HumanBodyBones.RightToes),
        (HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm), (HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand), (HumanBodyBones.LeftHand, HumanBodyBones.LeftMiddleProximal),
        (HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm), (HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand), (HumanBodyBones.RightHand, HumanBodyBones.RightMiddleProximal),
        (HumanBodyBones.LeftThumbProximal, HumanBodyBones.LeftThumbIntermediate), (HumanBodyBones.LeftThumbIntermediate, HumanBodyBones.LeftThumbDistal),
        (HumanBodyBones.LeftIndexProximal, HumanBodyBones.LeftIndexIntermediate), (HumanBodyBones.LeftIndexIntermediate, HumanBodyBones.LeftIndexDistal),
        (HumanBodyBones.LeftMiddleProximal, HumanBodyBones.LeftMiddleIntermediate), (HumanBodyBones.LeftMiddleIntermediate, HumanBodyBones.LeftMiddleDistal),
        (HumanBodyBones.LeftRingProximal, HumanBodyBones.LeftRingIntermediate), (HumanBodyBones.LeftRingIntermediate, HumanBodyBones.LeftRingDistal),
        (HumanBodyBones.LeftLittleProximal, HumanBodyBones.LeftLittleIntermediate), (HumanBodyBones.LeftLittleIntermediate, HumanBodyBones.LeftLittleDistal),
        (HumanBodyBones.RightThumbProximal, HumanBodyBones.RightThumbIntermediate), (HumanBodyBones.RightThumbIntermediate, HumanBodyBones.RightThumbDistal),
        (HumanBodyBones.RightIndexProximal, HumanBodyBones.RightIndexIntermediate), (HumanBodyBones.RightIndexIntermediate, HumanBodyBones.RightIndexDistal),
        (HumanBodyBones.RightMiddleProximal, HumanBodyBones.RightMiddleIntermediate), (HumanBodyBones.RightMiddleIntermediate, HumanBodyBones.RightMiddleDistal),
        (HumanBodyBones.RightRingProximal, HumanBodyBones.RightRingIntermediate), (HumanBodyBones.RightRingIntermediate, HumanBodyBones.RightRingDistal),
        (HumanBodyBones.RightLittleProximal, HumanBodyBones.RightLittleIntermediate), (HumanBodyBones.RightLittleIntermediate, HumanBodyBones.RightLittleDistal),
    };

    /// <summary>
    /// Poses the avatar's limbs like its original base model's rest pose (e.g. a T-pose): each limb bone is turned, parents
    /// first, to point where the same bone points in that model. Bone lengths, the hips and the spine stay the version's
    /// own; non-humanoid bones follow their parents. A limb is the avatar's humanoid bone, unless the version's meshes are not
    /// skinned to it: a Digitigrade Rexouium's humanoid legs are a Planti_* chain beside the legs the body hangs on, and then
    /// the limb is the bone <paramref name="versionHumanoid"/> names, aimed like the base model's bone of that name.
    /// </summary>
    internal static bool KeepBasePose(Transform avatarRoot, string basePoseFbxPath, Avatar versionHumanoid = null)
    {
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(MCBUtils.ToUnityPath(basePoseFbxPath));
        var baseAnimator = model != null ? model.GetComponent<Animator>() : null;
        var animator = avatarRoot != null ? avatarRoot.GetComponent<Animator>() : null;
        if (baseAnimator == null || baseAnimator.avatar == null || !baseAnimator.avatar.isHuman || animator == null || animator.avatar == null || !animator.avatar.isHuman)
        {
            MCBLogger.LogWarning($"[NativeMeshPayload] The original base pose could not be kept: '{basePoseFbxPath}' or the applied avatar is not a valid humanoid.");
            return false;
        }

        var instance = UnityEngine.Object.Instantiate(model);
        instance.hideFlags = HideFlags.HideAndDontSave;
        try
        {
            var reference = instance.GetComponent<Animator>();
            // The bones the meshes are skinned to: MCB's logic proxies carry the same names, and an Animator may bind those.
            var weighted = new HashSet<Transform>(avatarRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true).SelectMany(r => r.bones).Where(b => b != null));
            // The avatar's own armature only: an outfit's bone of the same name is never turned.
            var skeleton = OwnSkeleton.ForAvatar(avatarRoot);
            var mapped = animator.avatar.humanDescription.human.GroupBy(h => h.humanName, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().boneName, StringComparer.Ordinal);
            // The bones the version's own meshes carry weight on (none without payload meshes: the humanoid decides).
            var versionSkinned = new HashSet<Transform>();
            foreach (var renderer in avatarRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (renderer.sharedMesh == null || AssetDatabase.LoadAssetAtPath<NativeMeshPayloadAsset>(AssetDatabase.GetAssetPath(renderer.sharedMesh)) == null) continue;
                var slots = renderer.bones;
                foreach (var weight in renderer.sharedMesh.GetAllBoneWeights())
                    if (weight.weight > 0f && weight.boneIndex < slots.Length && slots[weight.boneIndex] != null) versionSkinned.Add(slots[weight.boneIndex]);
            }
            var versionNames = versionHumanoid != null && versionHumanoid.isHuman
                ? versionHumanoid.humanDescription.human.GroupBy(h => h.humanName, StringComparer.Ordinal).ToDictionary(g => g.First().humanName, g => g.First().boneName, StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal);
            Transform Bone(HumanBodyBones bone)
            {
                string role = HumanTrait.BoneName[(int)bone];
                var humanoid = mapped.TryGetValue(role, out var name) ? skeleton.ResolveBone(name, weighted.Contains) : null;
                if (versionSkinned.Count == 0 || humanoid != null && versionSkinned.Contains(humanoid) || !versionNames.TryGetValue(role, out var own)) return humanoid;
                var limb = skeleton.ResolveBone(own, versionSkinned.Contains);
                return limb != null && versionSkinned.Contains(limb) ? limb : humanoid;
            }
            // The base model's bone for a limb: the one of the same name when the limb is not the humanoid's.
            var baseByName = instance.GetComponentsInChildren<Transform>(true).GroupBy(t => t.name, StringComparer.Ordinal)
                .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            Transform BaseBone(HumanBodyBones bone, Transform limb)
            {
                var humanoid = reference.GetBoneTransform(bone);
                if (limb == null || humanoid != null && humanoid.name == limb.name) return humanoid;
                return baseByName.TryGetValue(limb.name, out var named) ? named : humanoid;
            }
            // Directions are compared in each avatar's own root space, so where the avatar stands does not matter.
            var toAvatar = avatarRoot.rotation * Quaternion.Inverse(instance.transform.rotation);
            var recorded = new HashSet<Transform>();
            int turned = 0;
            foreach (var (bone, toward) in PoseLimbs)
            {
                Transform from = Bone(bone), to = Bone(toward);
                Transform baseFrom = BaseBone(bone, from), baseTo = BaseBone(toward, to);
                if (from == null || to == null || baseFrom == null || baseTo == null) continue;
                // Both ends on one chain: a Digitigrade ankle is never aimed at a toe of the Planti_* chain beside it.
                if (to == from || !to.IsChildOf(from) || baseTo == baseFrom || !baseTo.IsChildOf(baseFrom)) continue;
                Vector3 current = to.position - from.position, wanted = toAvatar * (baseTo.position - baseFrom.position);
                if (current.sqrMagnitude < 1e-10f || wanted.sqrMagnitude < 1e-10f) continue;
                if (recorded.Add(from)) Undo.RecordObject(from, "Keep Original Base Pose");
                from.rotation = Quaternion.FromToRotation(current, wanted) * from.rotation;
                turned++;
            }
            return turned > 0;
        }
        finally { UnityEngine.Object.DestroyImmediate(instance); }
    }

    private static void ApplyPayloadStructuralBoneTransforms(Transform avatarRoot, NativeMeshPayloadAsset payload)
    {
        if (avatarRoot == null || payload?.bones == null)
        {
            return;
        }

        var missing = new List<string>();
        var skinning = BonePathsOf(payload);
        foreach (var payloadBone in payload.bones)
        {
            if (payloadBone == null || string.IsNullOrWhiteSpace(payloadBone.path))
            {
                continue;
            }

            var target = ResolveAvatarTransform(avatarRoot, payloadBone.path);
            if (target == null)
            {
                if (!IsRendererObject(avatarRoot, payload, payloadBone.path) && Deforms(skinning, payloadBone.path)) missing.Add(payloadBone.path);
                continue;
            }

            SetBone(avatarRoot, target, payloadBone.path, payloadBone.localPosition, payloadBone.localRotation, payloadBone.localScale, "Apply Native Mesh Structural Bone Pose", payload.units != null && payload.units.Converts);
        }
        WarnMissingBones(missing, "pose");
    }

    // The payload's transform lists hold every object of the version's model: also its other meshes' objects (Ultirex V5's
    // feather meshes, one payload each, each listing the others: "FthrElbow") and bones nothing is skinned to. Every bone
    // its renderers are skinned to, and their parents, is on the avatar once EnsurePayloadBones ran (found, or created by
    // MCB): an object not found that is none of those changes nothing on the avatar and is not missed.
    /// <summary>Whether a payload path is one its meshes deform with (<see cref="BonePathsOf"/>).</summary>
    internal static bool Deforms(HashSet<string> skinning, string path) => skinning.Contains((path ?? string.Empty).Trim('/'));

    // Bones the version's meshes are skinned to that the avatar lacks: said once, not once per bone.
    private static void WarnMissingBones(List<string> missing, string what)
    {
        if (missing.Count == 0) return;
        string named = string.Join(", ", missing.Take(6).Select(p => "'" + GetLastPathSegment(p) + "'")) + (missing.Count > 6 ? $" and {missing.Count - 6} more" : "");
        MCBLogger.LogWarning($"[NativeMeshPayload] {missing.Count} bone{(missing.Count == 1 ? "" : "s")} the version's meshes follow {(missing.Count == 1 ? "is" : "are")} not on the avatar ({what} not applied to {(missing.Count == 1 ? "it" : "them")}): {named}. Those parts of the mesh may not move as the version made them.");
    }

    /// <summary>
    /// Writes a payload bone's values. A top-level bone's (the armature's) are relative to the avatar's root and placed
    /// through <see cref="RootPlacement"/>, whatever objects of the person's hold it; any other bone's are its local values,
    /// put through what holds it on the avatar when that is not the version's parent (<see cref="HeldBelow"/>).
    /// False when nothing was written. A payload in the avatar's units (<paramref name="converted"/>) took its armature's
    /// place from the avatar's armature: that one is not written again.
    /// </summary>
    private static bool SetBone(Transform avatarRoot, Transform target, string path, Vector3 position, Quaternion rotation, Vector3 scale, string undo, bool converted)
    {
        if (path.IndexOf('/') < 0) return RootPlacement.Place(avatarRoot, target, position, rotation, scale, undo, converted);
        ThroughHolder(avatarRoot, target, path, ref position, ref rotation, ref scale);
        Undo.RecordObject(target, undo);
        target.localPosition = position;
        target.localRotation = rotation;
        target.localScale = scale;
        EditorUtility.SetDirty(target);
        return true;
    }

    private static void RefreshSkinnedRenderer(SkinnedMeshRenderer renderer, Mesh mesh)
    {
        if (renderer == null)
        {
            return;
        }

        bool wasEnabled = renderer.enabled;
        bool previousUpdateWhenOffscreen = renderer.updateWhenOffscreen;

        renderer.updateWhenOffscreen = true;
        renderer.sharedMesh = null;
        renderer.sharedMesh = mesh;

        if (wasEnabled)
        {
            renderer.enabled = false;
            renderer.enabled = true;
        }

        renderer.updateWhenOffscreen = previousUpdateWhenOffscreen;
        SkinnedMeshBounds.Refresh(renderer);
    }

    private static void RefreshAvatarSkinnedRenderers(Transform avatarRoot, bool preserveSharedMeshes = false)
    {
        if (avatarRoot == null)
        {
            return;
        }

        var skeleton = OwnSkeleton.ForAvatar(avatarRoot);
        foreach (var renderer in avatarRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (renderer != null)
            {
                if (skeleton.Armature != null && renderer.bones.Any(b => b != null) && !skeleton.IsOwnRenderer(renderer)) continue;
                if (preserveSharedMeshes && IsSharedMeshForVersion(MCBUtils.ToUnityPath(AssetDatabase.GetAssetPath(renderer.sharedMesh)), null))
                {
                    SkinnedMeshBounds.Refresh(renderer);
                    continue;
                }
                RefreshSkinnedRenderer(renderer, renderer.sharedMesh);
            }
        }
    }

    private static void ApplyPayloadBoneTransformsForRenderer(
        Transform avatarRoot,
        SkinnedMeshRenderer targetRenderer,
        NativeMeshPayloadAsset payload,
        NativeMeshPayloadRenderer record)
    {
        if (avatarRoot == null || targetRenderer == null || payload == null || record == null)
        {
            return;
        }

        var payloadBonesByPath = (payload.bones ?? new List<NativeMeshPayloadBone>())
            .Where(bone => bone != null && !string.IsNullOrWhiteSpace(bone.path))
            .GroupBy(bone => bone.path, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        foreach (string path in CollectPayloadBonePaths(new[] { record }))
        {
            if (!payloadBonesByPath.TryGetValue(path, out var payloadBone))
            {
                continue;
            }

            var target = ResolveAvatarTransform(avatarRoot, path);
            if (target == null)
            {
                target = ResolveBoneByName(targetRenderer, GetLastPathSegment(path));
            }

            if (target == null)
            {
                MCBLogger.LogWarning($"[NativeMeshPayload] Could not resolve bone transform '{path}' for renderer '{targetRenderer.name}'.");
                continue;
            }

            SetBone(avatarRoot, target, path, payloadBone.localPosition, payloadBone.localRotation, payloadBone.localScale, "Apply Native Mesh Bone Pose", payload.units != null && payload.units.Converts);
        }
    }

    private static HashSet<string> CollectPayloadBonePaths(IEnumerable<NativeMeshPayloadRenderer> renderers)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var renderer in renderers ?? Enumerable.Empty<NativeMeshPayloadRenderer>())
        {
            if (renderer == null)
            {
                continue;
            }

            AddPathAndAncestors(paths, renderer.rootBonePath);
            foreach (string bonePath in renderer.bonePaths ?? new List<string>())
            {
                AddPathAndAncestors(paths, bonePath);
            }
        }

        return paths;
    }

    private static void AddPathAndAncestors(HashSet<string> paths, string path)
    {
        if (paths == null || string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        string[] parts = path.Split('/');
        string current = "";
        foreach (string rawPart in parts)
        {
            string part = rawPart.Trim();
            if (string.IsNullOrEmpty(part))
            {
                continue;
            }

            current = string.IsNullOrEmpty(current) ? part : $"{current}/{part}";
            paths.Add(current);
        }
    }

    private static Transform[] ResolveBoneArray(Transform avatarRoot, List<string> bonePaths, SkinnedMeshRenderer targetRenderer)
    {
        if (avatarRoot == null || bonePaths == null || bonePaths.Count == 0)
        {
            return Array.Empty<Transform>();
        }

        var result = new List<Transform>(bonePaths.Count);
        for (int i = 0; i < bonePaths.Count; i++)
        {
            string path = bonePaths[i];
            var bone = ResolveAvatarTransform(avatarRoot, path);
            if (bone == null)
            {
                bone = ResolveBoneByName(targetRenderer, GetLastPathSegment(path));
            }
            if (bone == null)
            {
                return Array.Empty<Transform>();
            }

            result.Add(bone);
        }

        return result.ToArray();
    }

    private static Transform ResolveBoneByName(SkinnedMeshRenderer renderer, string boneName)
    {
        if (renderer == null || string.IsNullOrWhiteSpace(boneName))
        {
            return null;
        }

        var matches = (renderer.bones ?? Array.Empty<Transform>())
            .Where(bone => bone != null && string.Equals(bone.name, boneName, StringComparison.Ordinal)).Distinct().Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    internal static SkinnedMeshRenderer ResolveAvatarRenderer(Transform avatarRoot, NativeMeshPayloadRenderer record)
    {
        if (avatarRoot == null || record == null || record.avatarPath == null) return null;
        // Mesh/renderer names are not identities: clothing can be the only remaining mesh named "Body".
        // An empty recorded path is a renderer on the avatar root; a missing path must be remapped explicitly.
        var target = record.avatarPath.Length == 0 ? avatarRoot : FindTransformByRelativePath(avatarRoot, record.avatarPath);
        var renderer = target != null ? target.GetComponent<SkinnedMeshRenderer>() : null;
        if (record.avatarPath.Length == 0) return renderer;
        // The avatar's own renderer at that path, else its one own renderer named like it (a "Meshes/Body", "Body.001"):
        // an outfit's "Body" skinned to the outfit's armature never stands in for it.
        var skeleton = OwnSkeleton.ForAvatar(avatarRoot);
        var own = skeleton.ResolveRenderer(record.avatarPath.Trim('/'), out string ambiguous);
        if (ambiguous != null) throw new InvalidOperationException(ambiguous);
        return own;
    }

    private static string GetRelativePath(Transform root, Transform target)
    {
        var parts = new List<string>();
        for (var t = target; t != null && t != root; t = t.parent) parts.Add(t.name);
        parts.Reverse();
        return string.Join("/", parts);
    }

    private static IEnumerable<ModelFileData> GetSourceFilesForPatch(CustomBaseVersion version, ModelFileData patch)
    {
        if (version?.sourceFiles == null || patch == null)
        {
            yield break;
        }

        if (patch.sourceModelFileId.HasValue)
        {
            var source = version.sourceFiles.FirstOrDefault(file => file != null && file.id == patch.sourceModelFileId.Value);
            if (source != null)
            {
                yield return source;
                yield break;
            }
        }

        string sourcePath = null;
        if (patch.metadata != null &&
            patch.metadata.TryGetValue("sourcePath", out object sourcePathValue))
        {
            sourcePath = sourcePathValue?.ToString();
        }

        if (!string.IsNullOrWhiteSpace(sourcePath))
        {
            var source = version.sourceFiles.FirstOrDefault(file =>
                file != null &&
                SourceFileMatchesPath(file, MCBUtils.ToUnityPath(sourcePath)));
            if (source != null)
            {
                yield return source;
                yield break;
            }
        }
    }

    private static IEnumerable<ModelFileData> GetAdvancedPatchFiles(CustomBaseVersion version)
    {
        return version?.versionFiles?
            .Where(file => file != null &&
                           string.Equals(file.role, "PATCH", StringComparison.OrdinalIgnoreCase) &&
                           IsAdvancedMeshPatchTransform(file.transform)) ??
               Enumerable.Empty<ModelFileData>();
    }

    private static IEnumerable<SkinnedMeshRenderer> ResolveRenderersForSource(Transform avatarRoot, ModelFileData source)
    {
        if (avatarRoot == null || source == null)
        {
            yield break;
        }

        foreach (var entry in source.smrPaths ?? new List<ModelFileSmrPathData>())
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.avatarPath))
            {
                continue;
            }

            var transform = FindTransformByRelativePath(avatarRoot, entry.avatarPath);
            var renderer = transform != null ? transform.GetComponent<SkinnedMeshRenderer>() : null;
            if (renderer != null)
            {
                yield return renderer;
            }
        }
    }

    /// <summary>
    /// Whether a payload transform path is a renderer's own object (the version's "Body"), not a bone. The payload's
    /// transform lists hold every object of the version's model, but a renderer's object keeps the person's place and
    /// parent (<see cref="ApplyPayloadToAvatar"/>): it is never looked for in the armature, so not finding it there is
    /// nothing to warn about.
    /// </summary>
    internal static bool IsRendererObject(Transform avatarRoot, NativeMeshPayloadAsset payload, string path)
    {
        string trimmed = (path ?? string.Empty).Trim('/');
        if (trimmed.Length == 0) return false;
        bool Same(string other) => string.Equals((other ?? string.Empty).Trim('/'), trimmed, StringComparison.Ordinal);
        if (payload?.renderers != null && payload.renderers.Any(r => r != null && (Same(r.fbxMeshPath) || Same(r.avatarPath)))) return true;
        var at = avatarRoot != null ? avatarRoot.Find(trimmed) : null;
        return at != null && at.GetComponent<Renderer>() != null;
    }

    /// <summary>
    /// The avatar's transform for a version skeleton path, inside its own armature only (never an outfit's copy, a logic
    /// proxy or a clothing bone). A bone the version adds (absent from the avatar's original model) is only ever the bone
    /// MCB created for it.
    /// </summary>
    private static Transform ResolveAvatarTransform(Transform avatarRoot, string path)
    {
        if (avatarRoot == null)
        {
            return null;
        }
        if (string.IsNullOrWhiteSpace(path)) return avatarRoot;
        string trimmed = path.Trim('/');
        var skeleton = OwnSkeleton.ForAvatar(avatarRoot);
        var lookup = skeleton.Lookup ??= new BoneLookup(avatarRoot);
        if (lookup.Owner != null)
        {
            // A bone MCB created for the version: named so, under the bone its parent path resolves to (the avatar's
            // armature may be named otherwise than the version's, "Armature.004").
            string name = GetLastPathSegment(trimmed);
            var generated = lookup.Generated(name);
            if (generated != null)
            {
                int slash = trimmed.LastIndexOf('/');
                var parent = slash < 0 ? avatarRoot : ResolveAvatarTransform(avatarRoot, trimmed.Substring(0, slash));
                foreach (var bone in generated)
                    if (bone != null && bone.parent == parent && bone.IsChildOf(avatarRoot)) return bone;
            }
            if (lookup.ModelNames != null && !lookup.ModelNames.Contains(name)) return null;
        }
        return skeleton.ResolveBone(trimmed);
    }

    /// <summary>
    /// What finding a version's bone on the avatar reads, once per <see cref="OwnSkeleton.Scope"/>: read again for each bone
    /// it was most of an install's time (hundreds of bones, each reading the names of hundreds of others).
    /// </summary>
    internal sealed class BoneLookup
    {
        public readonly MyCustomBase Owner;
        /// <summary>The names in the avatar's original model; null without one.</summary>
        public readonly HashSet<string> ModelNames;
        private Dictionary<string, List<Transform>> generated;
        private int counted = -1;

        public BoneLookup(Transform avatarRoot)
        {
            Owner = avatarRoot.GetComponentInChildren<MyCustomBase>(true);
            ModelNames = Owner != null ? OriginalModelNames(Owner) : null;
        }

        /// <summary>The bones MCB added under this name, in the order it added them; null when there are none.</summary>
        public List<Transform> Generated(string name)
        {
            // The install adds bones while it looks others up.
            if (counted != Owner.nativeMeshGeneratedBones.Count)
            {
                counted = Owner.nativeMeshGeneratedBones.Count;
                generated = Owner.nativeMeshGeneratedBones.Where(b => b != null).GroupBy(b => b.name, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.Select(b => b.transform).ToList(), StringComparer.Ordinal);
            }
            return generated.TryGetValue(name, out var bones) ? bones : null;
        }
    }

    // The transform names of the avatar's original model (the bones a version can find on the avatar); null without one.
    private static HashSet<string> OriginalModelNames(MyCustomBase owner)
    {
        var model = (owner.versionOriginalModels != null && owner.versionOriginalModels.Count > 0 ? owner.versionOriginalModels : owner.baseFbxFiles)
            ?.FirstOrDefault(m => m != null);
        if (model == null) return null;
        return new HashSet<string>(model.GetComponentsInChildren<Transform>(true).Select(t => t.name), StringComparer.Ordinal);
    }

    private static Transform FindTransformByRelativePath(Transform root, string relativePath)
    {
        if (root == null)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return root;
        }

        Transform current = root;
        foreach (string rawPart in relativePath.Split('/'))
        {
            string part = rawPart.Trim();
            if (string.IsNullOrWhiteSpace(part))
            {
                continue;
            }

            current = current.Find(part);
            if (current == null)
            {
                return null;
            }
        }

        return current;
    }

    private static string GetRelativeTransformPath(Transform root, Transform target)
    {
        if (root == null || target == null || target == root)
        {
            return string.Empty;
        }

        var parts = new List<string>();
        Transform current = target;
        while (current != null && current != root)
        {
            parts.Add(current.name);
            current = current.parent;
        }

        parts.Reverse();
        return string.Join("/", parts);
    }
}
#endif
