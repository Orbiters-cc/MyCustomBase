#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

public static class SmrPathService
{
    private class FbxRendererLookup
    {
        public Transform root;
        public Dictionary<string, List<SkinnedMeshRenderer>> renderersByMeshName =
            new Dictionary<string, List<SkinnedMeshRenderer>>(StringComparer.Ordinal);
    }

    private class SmrPathCacheEntry
    {
        public int revision;
        public Dictionary<string, List<ModelFileSmrPathData>> pathsByFbx;
    }

    private static readonly Dictionary<string, SmrPathCacheEntry> SmrPathCache =
        new Dictionary<string, SmrPathCacheEntry>(StringComparer.Ordinal);

    private static int cacheRevision = 1;
    private static bool invalidationHooked;

    public static Dictionary<string, List<ModelFileSmrPathData>> CollectSmrPathsByFbx(Transform avatarRoot, IEnumerable<string> fbxPaths)
    {
        var result = new Dictionary<string, List<ModelFileSmrPathData>>(StringComparer.OrdinalIgnoreCase);
        if (avatarRoot == null) return result;

        EnsureInvalidationHooked();

        var targetPaths = new HashSet<string>(
            (fbxPaths ?? Enumerable.Empty<string>())
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(MCBUtils.ToUnityPath),
            StringComparer.OrdinalIgnoreCase);

        if (targetPaths.Count == 0)
        {
            return result;
        }

        string cacheKey = BuildCacheKey(avatarRoot, targetPaths);
        if (SmrPathCache.TryGetValue(cacheKey, out var cached) && cached.revision == cacheRevision)
        {
            return CloneMap(cached.pathsByFbx);
        }

        foreach (string path in targetPaths)
        {
            result[path] = new List<ModelFileSmrPathData>();
        }

        var fbxLookups = new Dictionary<string, FbxRendererLookup>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in targetPaths)
        {
            fbxLookups[path] = BuildFbxRendererLookup(path);
        }

        foreach (var smr in avatarRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr == null || smr.sharedMesh == null) continue;

            string meshAssetPath = MCBUtils.ToUnityPath(AssetDatabase.GetAssetPath(smr.sharedMesh));
            if (string.IsNullOrWhiteSpace(meshAssetPath) || !targetPaths.Contains(meshAssetPath)) continue;

            if (!result.TryGetValue(meshAssetPath, out var entries))
            {
                entries = new List<ModelFileSmrPathData>();
                result[meshAssetPath] = entries;
            }

            fbxLookups.TryGetValue(meshAssetPath, out var lookup);
            var fbxRenderer = FindBestFbxRenderer(lookup, smr.sharedMesh.name, smr.transform.name);
            entries.Add(new ModelFileSmrPathData
            {
                avatarPath = GetRelativeTransformPath(avatarRoot, smr.transform),
                fbxMeshPath = fbxRenderer != null ? GetRelativeTransformPath(lookup?.root, fbxRenderer.transform) : "",
                meshName = smr.sharedMesh.name,
                rendererName = smr.transform.name
            });
        }

        foreach (string path in result.Keys.ToList())
        {
            result[path] = result[path]
                .Where(entry => entry != null && entry.avatarPath != null)
                .GroupBy(entry => entry.avatarPath, StringComparer.Ordinal)
                .Select(group => group.First())
                .OrderBy(entry => entry.avatarPath, StringComparer.Ordinal)
                .ToList();
        }

        SmrPathCache[cacheKey] = new SmrPathCacheEntry
        {
            revision = cacheRevision,
            pathsByFbx = CloneMap(result)
        };

        return result;
    }

    public static void InvalidateCache()
    {
        cacheRevision++;
        SmrPathCache.Clear();
    }

    public static List<ModelFileSmrPathData> CollectSmrPathsForFbx(Transform avatarRoot, string fbxPath)
    {
        string unityPath = MCBUtils.ToUnityPath(fbxPath);
        var map = CollectSmrPathsByFbx(avatarRoot, new[] { unityPath });
        return map.TryGetValue(unityPath, out var entries) ? entries : new List<ModelFileSmrPathData>();
    }

    // Renderer ownership must survive a mesh swap. A Body with generated dynamic normals
    // or a native payload no longer has an FBX mesh asset path, even though it is still
    // the same renderer from that model. Build from the model hierarchy, then overlay
    // proven live bindings for renamed/moved renderers.
    public static List<ModelFileSmrPathData> CollectModelRendererBindings(
        Transform avatarRoot, string fbxPath, GameObject sourceFbx, GameObject customFbx = null)
    {
        if (avatarRoot == null || sourceFbx == null) return new List<ModelFileSmrPathData>();
        var live = CollectSmrPathsForFbx(avatarRoot, fbxPath);
        if (customFbx != null)
            live.AddRange(CollectSmrPathsForFbx(avatarRoot, AssetDatabase.GetAssetPath(customFbx)));
        var result = new List<ModelFileSmrPathData>();
        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in sourceFbx.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (source.sharedMesh == null) continue;
            string modelPath = GetRelativeTransformPath(sourceFbx.transform, source.transform);
            var binding = live.FirstOrDefault(entry => entry.fbxMeshPath == modelPath);
            Transform target = binding != null ? FindTransformByRelativePath(avatarRoot, binding.avatarPath) : null;
            if (target == null) target = FindTransformByRelativePath(avatarRoot, modelPath);
            if (target == null) target = FindUniqueTransformByName(avatarRoot, source.name);
            var renderer = target != null ? target.GetComponent<SkinnedMeshRenderer>() : null;
            if (renderer == null)
                throw new InvalidOperationException($"Cannot locate target renderer '{modelPath}' from '{fbxPath}'. Resolve its avatar association before building.");
            string avatarPath = GetRelativeTransformPath(avatarRoot, target);
            if (!targets.Add(avatarPath))
                throw new InvalidOperationException($"Multiple model renderers resolve to '{avatarPath}'. Resolve the ambiguous avatar association before building.");
            result.Add(new ModelFileSmrPathData
            {
                avatarPath = avatarPath,
                fbxMeshPath = modelPath,
                meshName = source.sharedMesh.name,
                rendererName = source.name
            });
        }
        return result;
    }

    /// <param name="notRefreshed">Gets the avatar paths of the renderers <paramref name="smrPaths"/> name that are on the
    /// avatar but kept their mesh: the FBX has none for them.</param>
    public static int RefreshTargetMeshesFromFbx(
        Transform avatarRoot,
        string fbxPath,
        IEnumerable<ModelFileSmrPathData> smrPaths,
        bool allowNameFallback = true,
        IEnumerable<string> meshNamesToRefresh = null,
        List<string> notRefreshed = null)
    {
        if (avatarRoot == null || string.IsNullOrWhiteSpace(fbxPath)) return 0;

        string unityFbxPath = MCBUtils.ToUnityPath(fbxPath);
        var fbxRoot = GetFbxRoot(unityFbxPath);
        if (fbxRoot == null) return 0;
        var meshNameFilter = BuildMeshNameFilter(meshNamesToRefresh);

        var entries = (smrPaths ?? Enumerable.Empty<ModelFileSmrPathData>())
            .Where(entry => entry != null && entry.avatarPath != null)
            .ToList();
        if (meshNameFilter.Count > 0)
        {
            entries = entries
                .Where(entry => EntryMatchesMeshFilter(entry, meshNameFilter))
                .ToList();
        }

        if (entries.Count > 0)
        {
            int refreshedCount = 0;
            var refreshedRenderers = new HashSet<SkinnedMeshRenderer>();
            var missed = new List<(SkinnedMeshRenderer renderer, string path)>();
            foreach (var entry in entries)
            {
                var targetTransform = FindTransformByRelativePath(avatarRoot, entry.avatarPath);
                var targetSmr = targetTransform != null ? targetTransform.GetComponent<SkinnedMeshRenderer>() : null;
                if (targetSmr == null) continue;

                Mesh replacementMesh = ResolveFbxMesh(fbxRoot.transform, entry);
                if (replacementMesh == null)
                {
                    missed.Add((targetSmr, entry.avatarPath));
                    continue;
                }

                Undo.RecordObject(targetSmr, "Refresh Mesh from FBX");
                DescriptorFaceShapes.Assign(targetSmr, replacementMesh);
                EditorUtility.SetDirty(targetSmr);
                refreshedRenderers.Add(targetSmr);
                refreshedCount++;
            }

            // A renderer named twice (the asset's record and the avatar's own binding) counts once it got its mesh.
            notRefreshed?.AddRange(missed.Where(m => !refreshedRenderers.Contains(m.renderer)).Select(m => m.path).Distinct(StringComparer.Ordinal));
            return refreshedCount;
        }

        if (!allowNameFallback) return 0;
        return RefreshTargetMeshesByCurrentMeshName(avatarRoot, unityFbxPath, fbxRoot, meshNameFilter);
    }

    /// <param name="skipMissingRenderers">Renderers the user deleted or renamed on the avatar are left out (and listed in
    /// <paramref name="missingRenderers"/>) instead of stopping the restoration.</param>
    public static int RestoreTargetStateFromFbx(
        Transform avatarRoot,
        string fbxPath,
        IEnumerable<ModelFileSmrPathData> smrPaths,
        Func<SkinnedMeshRenderer, bool> preserveMesh = null,
        bool skipMissingRenderers = false,
        List<string> missingRenderers = null)
    {
        if (avatarRoot == null || string.IsNullOrWhiteSpace(fbxPath)) return 0;

        var fbxRoot = GetFbxRoot(MCBUtils.ToUnityPath(fbxPath));
        return fbxRoot == null
            ? 0
            : RestoreTargetStateFromFbxRoot(avatarRoot, fbxRoot.transform, smrPaths, preserveMesh, skipMissingRenderers, missingRenderers);
    }

    internal static int RestoreTargetStateFromFbxRoot(
        Transform avatarRoot,
        Transform fbxRoot,
        IEnumerable<ModelFileSmrPathData> smrPaths,
        Func<SkinnedMeshRenderer, bool> preserveMesh = null,
        bool skipMissingRenderers = false,
        List<string> missingRenderers = null)
    {
        if (avatarRoot == null || fbxRoot == null) return 0;

        var mappedEntries = (smrPaths ?? Enumerable.Empty<ModelFileSmrPathData>())
            .Where(value => value != null && value.avatarPath != null)
            .ToList();
        var skeleton = OwnSkeleton.Resolve(avatarRoot, fbxRoot);
        if (skeleton.Failure != null) throw new InvalidOperationException(skeleton.Failure);
        var plannedTargetIds = new HashSet<int>();
        var plans = new List<RendererRestorePlan>();
        if (mappedEntries.Count > 0)
        {
            foreach (var entry in mappedEntries)
            {
                var targetRenderer = skeleton.ResolveRenderer(entry.avatarPath, out string ambiguous);
                if (ambiguous != null) throw new InvalidOperationException(ambiguous);
                var sourceRenderer = ResolveFbxRenderer(fbxRoot, entry);
                if (targetRenderer == null && sourceRenderer != null && skipMissingRenderers)
                {
                    missingRenderers?.Add(entry.avatarPath);
                    continue;
                }
                if (targetRenderer == null || sourceRenderer == null)
                {
                    MCBLogger.LogWarning(
                        $"[SmrPathService] Could not safely restore mapped renderer avatarPath='{entry.avatarPath}' fbxPath='{entry.fbxMeshPath}'. No renderer state was changed for this FBX.");
                    return 0;
                }
                if (!plannedTargetIds.Add(targetRenderer.GetInstanceID()))
                {
                    MCBLogger.LogWarning(
                        $"[SmrPathService] Mapped renderer avatarPath='{entry.avatarPath}' resolves to a duplicate target. No renderer state was changed for this FBX.");
                    return 0;
                }

                if (!TryCreateRendererRestorePlan(avatarRoot, fbxRoot, skeleton, targetRenderer, sourceRenderer, out var plan))
                {
                    return 0;
                }
                plans.Add(plan);
            }
        }
        else
        {
            // Older versions can have no source smrPaths. The avatar was instantiated from the
            // source FBX, so hierarchy paths are the authoritative fallback even when the current
            // mesh is a generated native payload or DynamicNormals asset with a different name.
            foreach (var sourceRenderer in fbxRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (sourceRenderer == null || sourceRenderer.sharedMesh == null) continue;

                string rendererPath = GetRelativeTransformPath(fbxRoot, sourceRenderer.transform);
                var targetRenderer = skeleton.ResolveRenderer(rendererPath, out string ambiguous);
                if (ambiguous != null) throw new InvalidOperationException(ambiguous);

                if (targetRenderer == null)
                {
                    if (skipMissingRenderers) continue;
                    MCBLogger.LogWarning(
                        $"[SmrPathService] Could not find avatar renderer for source path '{rendererPath}'. No renderer state was changed for this FBX.");
                    return 0;
                }
                if (!plannedTargetIds.Add(targetRenderer.GetInstanceID()))
                {
                    MCBLogger.LogWarning(
                        $"[SmrPathService] Source renderer path '{rendererPath}' resolves to a duplicate avatar target. No renderer state was changed for this FBX.");
                    return 0;
                }
                if (!TryCreateRendererRestorePlan(avatarRoot, fbxRoot, skeleton, targetRenderer, sourceRenderer, out var plan))
                {
                    return 0;
                }
                plans.Add(plan);
            }
        }

        foreach (var plan in plans)
        {
            if (preserveMesh == null || !preserveMesh(plan.target)) ApplyRendererRestorePlan(plan);
        }
        return plans.Count;
    }

    public static int RestoreTargetTransformHierarchyFromFbx(Transform avatarRoot, string fbxPath)
        => RestoreTargetTransformHierarchyFromFbx(avatarRoot, fbxPath, out _);

    public static int RestoreTargetTransformHierarchyFromFbx(Transform avatarRoot, string fbxPath, out string failure)
    {
        failure = $"The avatar or canonical FBX '{fbxPath}' could not be loaded.";
        if (avatarRoot == null || string.IsNullOrWhiteSpace(fbxPath)) return 0;

        var fbxRoot = GetFbxRoot(MCBUtils.ToUnityPath(fbxPath));
        return fbxRoot == null
            ? 0
            : RestoreTargetTransformHierarchyFromFbxRoot(avatarRoot, fbxRoot.transform, out failure, fbxPath);
    }

    /// <summary>
    /// Puts the avatar's FBX transforms back in the FBX's hierarchy and pose. Each transform is found under its already
    /// restored FBX parent, so same-named logic objects (e.g. "mcb logic/Target Bones/Left arm") never stand in for a bone,
    /// and a bone a custom version moved under another parent (a shoulder under ChestUp) returns to its FBX parent.
    /// </summary>
    internal static int RestoreTargetTransformHierarchyFromFbxRoot(Transform avatarRoot, Transform fbxRoot)
        => RestoreTargetTransformHierarchyFromFbxRoot(avatarRoot, fbxRoot, out _);

    internal static int RestoreTargetTransformHierarchyFromFbxRoot(Transform avatarRoot, Transform fbxRoot, out string failure, string modelPath = null)
    {
        failure = "The avatar or canonical FBX could not be loaded.";
        if (avatarRoot == null || fbxRoot == null) return 0;
        failure = $"Canonical FBX '{modelPath ?? fbxRoot.name}' contains no transforms to restore.";

        // The avatar's own armature only: an outfit's copy of the base skeleton, a decoy "Armature (1)" or a clothing bone
        // of the same name is never taken for a bone of the model.
        var skeleton = OwnSkeleton.Resolve(avatarRoot, fbxRoot);
        if (skeleton.Failure != null)
        {
            failure = skeleton.Failure;
            MCBLogger.LogWarning("[SmrPathService] " + failure);
            return 0;
        }
        var plans = new List<TransformRestorePlan>();
        var skipped = new List<string>(skeleton.Skipped);
        foreach (var sourceTransform in fbxRoot.GetComponentsInChildren<Transform>(true))
        {
            if (sourceTransform == null || sourceTransform == fbxRoot) continue;
            var target = skeleton[sourceTransform];
            if (target == null) continue;
            var parent = skeleton[sourceTransform.parent];
            if (parent == null) continue;
            if (parent == target || (parent != target.parent && parent.IsChildOf(target)))
            {
                string path = GetRelativeTransformPath(fbxRoot, sourceTransform);
                failure = $"Your avatar's '{GetRelativeTransformPath(avatarRoot, target)}' holds '{GetRelativeTransformPath(avatarRoot, parent)}', "
                    + $"but in the base model '{modelPath ?? fbxRoot.name}' it is the other way round ('{path}'). Nothing was changed. "
                    + "Move one of them back where the base has it and try again (this is a hierarchy cycle).";
                MCBLogger.LogWarning("[SmrPathService] " + failure);
                return 0;
            }
            plans.Add(new TransformRestorePlan
            {
                target = target,
                source = sourceTransform,
                parent = parent
            });
        }

        if (skipped.Count > 0)
            MCBLogger.Log($"[SmrPathService] Skipped {skipped.Count} transforms absent or already mapped on the avatar from canonical FBX '{modelPath ?? fbxRoot.name}': {string.Join(", ", skipped)}.");
        if (plans.Count == 0 && skipped.Count > 0)
            failure = $"None of the base model's bones ('{skipped[0]}' and the rest of '{modelPath ?? fbxRoot.name}') could be found on your avatar. "
                + "Nothing was changed. Check that this avatar really uses that base (its armature and body are where the base has them).";

        // An armature the person rescaled with its bones (100 to 1, the bones' positions 100 times larger: the same body in
        // other units) keeps its scale: the model's rest is written in the person's units, so nothing hanging on a bone (a
        // collider, a contact, a PhysBone) changes size.
        var armaturePlan = skeleton.Armature != null ? plans.FirstOrDefault(p => p.target == skeleton.Armature) : null;
        float units = armaturePlan == null ? 1f : PersonUnits(skeleton.Armature, armaturePlan.source.localScale,
            plans.Where(p => p != armaturePlan && p.source.IsChildOf(armaturePlan.source)).Select(p => (p.target, p.source.localPosition)));
        if (units != 1f)
            MCBLogger.Log($"[SmrPathService] Your armature is at scale {skeleton.Armature.localScale.x} with its bones in the same units: the base's rest is put back in them (x{units}).");

        // The model's top-level objects (its armature) are placed relative to the avatar's root, whatever objects of the
        // person's hold them (root/Model at 2/Armature at 50 stays at 50, the same 100 as the model's). Worked out before
        // anything is written: objects above the armature that would skew it refuse the whole restoration.
        var placed = new Dictionary<TransformRestorePlan, (Vector3 position, Quaternion rotation, Vector3 scale)>();
        foreach (var plan in plans)
        {
            if (plan.source.parent != fbxRoot || plan.target.parent == plan.parent && plan.parent == avatarRoot) continue;
            if (plan.source.GetComponent<Renderer>() != null && plan.target.GetComponent<Renderer>() != null) continue;
            bool keepScale = units != 1f && plan == armaturePlan;
            if (!RootPlacement.TryLocal(avatarRoot, plan.target, plan.source.localPosition, plan.source.localRotation, plan.source.localScale, keepScale,
                    out var p, out var r, out var sc))
            {
                failure = RootPlacement.UnevenMessage(avatarRoot, plan.target) + " Nothing was changed. Give it the same scale on all three axes (Inspector, Transform), then try again.";
                MCBLogger.LogWarning("[SmrPathService] " + failure);
                return 0;
            }
            placed[plan] = (p, r, sc);
        }

        foreach (var plan in plans)
        {
            // The objects holding the renderers stay where the person put them (a "Meshes" folder, a moved body).
            if (plan.source.GetComponent<Renderer>() != null && plan.target.GetComponent<Renderer>() != null) continue;
            bool inUnits = units != 1f && armaturePlan != null && plan.source != armaturePlan.source && plan.source.IsChildOf(armaturePlan.source);
            var personScale = plan == armaturePlan ? plan.target.localScale : Vector3.one;
            // The model's top-level objects (its armature) stay where the avatar has them (root/Model/Armature).
            if (plan.target.parent != plan.parent && plan.source.parent != fbxRoot)
            {
                // A version moved this bone; the original model's hierarchy is the reset state.
                VersionPoseLedgerService.UnpackFor(plan.target);
                Undo.SetTransformParent(plan.target, plan.parent, "Restore FBX Transform Hierarchy");
            }
            Undo.RecordObject(plan.target, "Restore FBX Transform State");
            if (placed.TryGetValue(plan, out var top))
            {
                plan.target.localPosition = top.position;
                plan.target.localRotation = top.rotation;
                plan.target.localScale = top.scale;
            }
            else
            {
                plan.target.localPosition = inUnits ? plan.source.localPosition * units : plan.source.localPosition;
                plan.target.localRotation = plan.source.localRotation;
                plan.target.localScale = units != 1f && plan == armaturePlan ? personScale : plan.source.localScale;
            }
            EditorUtility.SetDirty(plan.target);
        }

        if (plans.Count > 0) failure = null;
        return plans.Count;
    }

    /// <summary>
    /// How many of the person's units make one of the model's under the armature: the model's armature scale over the
    /// person's, when the person rescaled the armature with its bones (the bones' local positions grew by as much as the
    /// armature shrank, within 1%: the same body). 1 otherwise: an armature scaled on its own (a bigger avatar) is a pose,
    /// carried like any other.
    /// </summary>
    internal static float PersonUnits(Transform armature, Vector3 modelScale, IEnumerable<(Transform bone, Vector3 modelPosition)> below)
    {
        if (armature == null) return 1f;
        var scale = armature.localScale;
        bool Uniform(Vector3 s) => s.x > 0f && Mathf.Abs(s.y - s.x) <= 1e-4f * s.x && Mathf.Abs(s.z - s.x) <= 1e-4f * s.x;
        if (!Uniform(scale) || !Uniform(modelScale)) return 1f;
        double shrink = scale.x / (double)modelScale.x;
        if (Math.Abs(shrink - 1) <= 0.01) return 1f;
        var ratios = below.Where(b => b.bone != null && b.modelPosition.sqrMagnitude > 1e-12f)
            .Select(b => b.bone.localPosition.magnitude / (double)b.modelPosition.magnitude).OrderBy(r => r).ToList();
        if (ratios.Count == 0) return 1f;
        double grow = ratios[ratios.Count / 2];
        return Math.Abs(grow * shrink - 1) <= 0.01 ? modelScale.x / scale.x : 1f;
    }

    /// <summary>
    /// The models among <paramref name="modelPaths"/> the avatar renderers at <paramref name="rendererPaths"/> come from:
    /// the model the renderer is an instance of, else the model with a renderer at the same path, else the first model
    /// with a renderer of the same name.
    /// </summary>
    public static List<string> ResolveSourceModels(Transform avatarRoot, IEnumerable<string> rendererPaths, IList<string> modelPaths)
    {
        var result = new List<string>();
        if (avatarRoot == null || rendererPaths == null || modelPaths == null || modelPaths.Count == 0) return result;
        var models = modelPaths.Where(path => !string.IsNullOrWhiteSpace(path)).Select(MCBUtils.ToUnityPath)
            .Select(path => (path, root: GetFbxRoot(path))).Where(model => model.root != null).ToList();
        foreach (string rendererPath in rendererPaths.Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.Ordinal))
        {
            var target = FindTransformByRelativePath(avatarRoot, rendererPath);
            var renderer = target != null ? target.GetComponent<SkinnedMeshRenderer>() : null;
            var source = renderer != null ? PrefabUtility.GetCorrespondingObjectFromOriginalSource(renderer) : null;
            string sourcePath = source != null ? MCBUtils.ToUnityPath(AssetDatabase.GetAssetPath(source)) : null;
            string name = rendererPath.Substring(rendererPath.LastIndexOf('/') + 1);
            string match = models.Select(model => model.path).FirstOrDefault(path => string.Equals(path, sourcePath, StringComparison.OrdinalIgnoreCase))
                ?? models.FirstOrDefault(model => FindTransformByRelativePath(model.root.transform, rendererPath)?.GetComponent<SkinnedMeshRenderer>() != null).path
                ?? models.FirstOrDefault(model => model.root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(r => r.name == name)).path;
            if (match != null && !result.Contains(match, StringComparer.OrdinalIgnoreCase)) result.Add(match);
        }
        return result;
    }

    private static Transform UniqueChild(Transform parent, string name)
    {
        Transform found = null;
        for (int i = 0; i < parent.childCount; i++)
        {
            var child = parent.GetChild(i);
            if (child.name != name) continue;
            if (found != null) return null;
            found = child;
        }
        return found;
    }

    public static List<ModelFileSmrPathData> ResolveSmrPathsForSource(
        CustomBaseVersion version,
        string sourceFbxPath,
        MyCustomBase target = null)
    {
        if (version?.sourceFiles == null || string.IsNullOrWhiteSpace(sourceFbxPath))
        {
            return new List<ModelFileSmrPathData>();
        }

        string normalized = MCBUtils.ToUnityPath(sourceFbxPath);
        var source = version.sourceFiles.FirstOrDefault(file =>
            file != null &&
            (string.Equals(MCBUtils.ToUnityPath(file.path), normalized, StringComparison.OrdinalIgnoreCase) ||
             (target != null && string.Equals(
                 AvatarPathOverrideService.ResolveLocalTargetPath(target, file, updateStoredPathFromGuid: false),
                 normalized,
                 StringComparison.OrdinalIgnoreCase))));

        return source?.smrPaths ?? new List<ModelFileSmrPathData>();
    }

    public static string GetRelativeTransformPath(Transform root, Transform target)
    {
        if (root == null || target == null) return string.Empty;
        if (target == root) return string.Empty;

        var segments = new List<string>();
        var current = target;
        while (current != null && current != root)
        {
            segments.Add(current.name);
            current = current.parent;
        }

        if (current != root) return string.Empty;
        segments.Reverse();
        return string.Join("/", segments);
    }

    private static Transform FindTransformByRelativePath(Transform root, string relativePath)
    {
        if (root == null) return null;
        if (string.IsNullOrWhiteSpace(relativePath)) return root;

        return OwnSkeleton.FindByPath(root, relativePath);
    }

    private static GameObject GetFbxRoot(string fbxPath)
    {
        return string.IsNullOrWhiteSpace(fbxPath)
            ? null
            : AssetDatabase.LoadAssetAtPath<GameObject>(MCBUtils.ToUnityPath(fbxPath));
    }

    private static SkinnedMeshRenderer FindBestFbxRenderer(FbxRendererLookup lookup, string meshName, string rendererName)
    {
        if (lookup == null || lookup.root == null || string.IsNullOrWhiteSpace(meshName)) return null;
        if (!lookup.renderersByMeshName.TryGetValue(meshName, out var candidates) || candidates == null || candidates.Count == 0) return null;

        return candidates.FirstOrDefault(smr => string.Equals(smr.transform.name, rendererName, StringComparison.Ordinal))
               ?? candidates.FirstOrDefault();
    }

    private static FbxRendererLookup BuildFbxRendererLookup(string fbxPath)
    {
        var lookup = new FbxRendererLookup();
        var fbxRoot = GetFbxRoot(fbxPath);
        if (fbxRoot == null)
        {
            return lookup;
        }

        lookup.root = fbxRoot.transform;
        foreach (var smr in fbxRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr == null || smr.sharedMesh == null || string.IsNullOrWhiteSpace(smr.sharedMesh.name)) continue;
            if (!lookup.renderersByMeshName.TryGetValue(smr.sharedMesh.name, out var renderers))
            {
                renderers = new List<SkinnedMeshRenderer>();
                lookup.renderersByMeshName[smr.sharedMesh.name] = renderers;
            }

            renderers.Add(smr);
        }

        return lookup;
    }

    private static void EnsureInvalidationHooked()
    {
        if (invalidationHooked) return;
        invalidationHooked = true;
        EditorApplication.hierarchyChanged += InvalidateCache;
        EditorApplication.projectChanged += InvalidateCache;
    }

    private static string BuildCacheKey(Transform avatarRoot, IEnumerable<string> targetPaths)
    {
        return avatarRoot.GetInstanceID() + "|" + string.Join("|",
            (targetPaths ?? Enumerable.Empty<string>())
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(MCBUtils.ToUnityPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase));
    }

    private static Dictionary<string, List<ModelFileSmrPathData>> CloneMap(Dictionary<string, List<ModelFileSmrPathData>> source)
    {
        var clone = new Dictionary<string, List<ModelFileSmrPathData>>(StringComparer.OrdinalIgnoreCase);
        if (source == null)
        {
            return clone;
        }

        foreach (var pair in source)
        {
            clone[pair.Key] = pair.Value != null
                ? pair.Value
                    .Where(entry => entry != null)
                    .Select(entry => new ModelFileSmrPathData
                    {
                        avatarPath = entry.avatarPath,
                        fbxMeshPath = entry.fbxMeshPath,
                        meshName = entry.meshName,
                        rendererName = entry.rendererName
                    })
                    .ToList()
                : new List<ModelFileSmrPathData>();
        }

        return clone;
    }

    private static HashSet<string> BuildMeshNameFilter(IEnumerable<string> meshNames)
    {
        return new HashSet<string>(
            (meshNames ?? Enumerable.Empty<string>())
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .SelectMany(MeshNameVariants),
            StringComparer.Ordinal);
    }

    private static IEnumerable<string> MeshNameVariants(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            yield break;
        }

        string trimmed = value.Trim();
        yield return trimmed;

        if (trimmed.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase))
        {
            yield return System.IO.Path.GetFileNameWithoutExtension(trimmed);
        }

        string fileName = System.IO.Path.GetFileName(trimmed.Replace('\\', '/'));
        if (!string.IsNullOrWhiteSpace(fileName) && !string.Equals(fileName, trimmed, StringComparison.Ordinal))
        {
            yield return fileName;
            if (fileName.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase))
            {
                yield return System.IO.Path.GetFileNameWithoutExtension(fileName);
            }
        }
    }

    private static bool EntryMatchesMeshFilter(ModelFileSmrPathData entry, HashSet<string> meshNameFilter)
    {
        if (entry == null || meshNameFilter == null || meshNameFilter.Count == 0)
        {
            return true;
        }

        foreach (string value in MeshNameVariants(entry.meshName))
        {
            if (meshNameFilter.Contains(value)) return true;
        }

        foreach (string value in MeshNameVariants(entry.rendererName))
        {
            if (meshNameFilter.Contains(value)) return true;
        }

        foreach (string value in MeshNameVariants(entry.fbxMeshPath))
        {
            if (meshNameFilter.Contains(value)) return true;
        }

        return false;
    }

    private static Mesh ResolveFbxMesh(Transform fbxRoot, ModelFileSmrPathData entry)
    {
        if (fbxRoot == null || entry == null) return null;

        var renderer = ResolveFbxRenderer(fbxRoot, entry);
        if (renderer != null && renderer.sharedMesh != null)
        {
            return renderer.sharedMesh;
        }

        if (!string.IsNullOrWhiteSpace(entry.fbxMeshPath))
        {
            var transform = FindTransformByRelativePath(fbxRoot, entry.fbxMeshPath);
            var mesh = ResolveMeshFromTransform(transform);
            if (mesh != null) return mesh;
        }

        if (!string.IsNullOrWhiteSpace(entry.meshName))
        {
            foreach (var smr in fbxRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr == null || smr.sharedMesh == null) continue;
                if (string.Equals(smr.sharedMesh.name, entry.meshName, StringComparison.Ordinal))
                {
                    return smr.sharedMesh;
                }
            }

            foreach (var meshFilter in fbxRoot.GetComponentsInChildren<MeshFilter>(true))
            {
                if (meshFilter == null || meshFilter.sharedMesh == null) continue;
                if (string.Equals(meshFilter.sharedMesh.name, entry.meshName, StringComparison.Ordinal))
                {
                    return meshFilter.sharedMesh;
                }
            }
        }

        return null;
    }

    private static SkinnedMeshRenderer ResolveFbxRenderer(Transform fbxRoot, ModelFileSmrPathData entry)
    {
        if (fbxRoot == null || entry == null) return null;

        if (!string.IsNullOrWhiteSpace(entry.fbxMeshPath))
        {
            var transform = FindTransformByRelativePath(fbxRoot, entry.fbxMeshPath);
            var renderer = transform != null ? transform.GetComponent<SkinnedMeshRenderer>() : null;
            if (renderer != null)
            {
                return renderer;
            }
        }

        var renderers = fbxRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        if (!string.IsNullOrWhiteSpace(entry.meshName))
        {
            var candidates = renderers
                .Where(value => value != null &&
                                value.sharedMesh != null &&
                                string.Equals(value.sharedMesh.name, entry.meshName, StringComparison.Ordinal))
                .ToList();
            var named = candidates.FirstOrDefault(value =>
                string.Equals(value.transform.name, entry.rendererName, StringComparison.Ordinal));
            if (named != null || candidates.Count == 1)
            {
                return named ?? candidates[0];
            }
        }

        if (!string.IsNullOrWhiteSpace(entry.rendererName))
        {
            var candidates = renderers
                .Where(value => value != null &&
                                string.Equals(value.transform.name, entry.rendererName, StringComparison.Ordinal))
                .Take(2)
                .ToList();
            return candidates.Count == 1 ? candidates[0] : null;
        }

        return null;
    }

    private static bool TryCreateRendererRestorePlan(
        Transform avatarRoot,
        Transform fbxRoot,
        OwnSkeleton skeleton,
        SkinnedMeshRenderer target,
        SkinnedMeshRenderer source,
        out RendererRestorePlan plan)
    {
        plan = null;
        if (avatarRoot == null || fbxRoot == null || target == null || source == null || source.sharedMesh == null)
        {
            return false;
        }

        var resolvedBones = new Transform[source.bones?.Length ?? 0];
        for (int i = 0; i < resolvedBones.Length; i++)
        {
            Transform sourceBone = source.bones[i];
            if (sourceBone == null)
            {
                resolvedBones[i] = null;
                continue;
            }

            string path = GetRelativeTransformPath(fbxRoot, sourceBone);
            resolvedBones[i] = sourceBone == fbxRoot ? avatarRoot : skeleton[sourceBone];
            if (resolvedBones[i] == null)
            {
                MCBLogger.LogWarning($"[SmrPathService] Could not safely restore renderer '{target.name}': source bone '{path}' was not found on the avatar.");
                return false;
            }
        }

        if (source.sharedMesh.bindposes != null &&
            source.sharedMesh.bindposes.Length > 0 &&
            source.sharedMesh.bindposes.Length != resolvedBones.Length)
        {
            MCBLogger.LogWarning(
                $"[SmrPathService] Could not safely restore renderer '{target.name}': source mesh has {source.sharedMesh.bindposes.Length} bindposes but the renderer has {resolvedBones.Length} bones.");
            return false;
        }

        Transform resolvedRootBone = null;
        if (source.rootBone != null)
        {
            string rootBonePath = GetRelativeTransformPath(fbxRoot, source.rootBone);
            resolvedRootBone = source.rootBone == fbxRoot ? avatarRoot : skeleton[source.rootBone];
            if (resolvedRootBone == null)
            {
                MCBLogger.LogWarning($"[SmrPathService] Could not safely restore renderer '{target.name}': source root bone '{rootBonePath}' was not found on the avatar.");
                return false;
            }
        }

        plan = new RendererRestorePlan
        {
            target = target,
            source = source,
            resolvedBones = resolvedBones,
            resolvedRootBone = resolvedRootBone
        };
        return true;
    }

    private static void ApplyRendererRestorePlan(RendererRestorePlan plan)
    {
        if (plan?.target == null || plan.source == null) return;

        // The renderer's own object keeps its parent and pose: only its mesh state is the model's.
        Undo.RecordObject(plan.target, "Restore FBX Renderer State");
        DescriptorFaceShapes.Assign(plan.target, plan.source.sharedMesh);
        plan.target.bones = plan.resolvedBones;
        plan.target.rootBone = plan.resolvedRootBone;
        // Bounds validation requires the restored bone palette to match this mesh.
        plan.target.localBounds = plan.source.localBounds;
        EditorUtility.SetDirty(plan.target);
    }

    private sealed class RendererRestorePlan
    {
        public SkinnedMeshRenderer target;
        public SkinnedMeshRenderer source;
        public Transform[] resolvedBones;
        public Transform resolvedRootBone;
    }

    private sealed class TransformRestorePlan
    {
        public Transform target;
        public Transform source;
        public Transform parent;
    }

    private static Transform FindUniqueTransformByName(Transform avatarRoot, string transformName)
    {
        if (avatarRoot == null || string.IsNullOrWhiteSpace(transformName)) return null;

        var matches = avatarRoot.GetComponentsInChildren<Transform>(true)
            .Where(value => value != null && string.Equals(value.name, transformName, StringComparison.Ordinal))
            .Take(2)
            .ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    private static Mesh ResolveMeshFromTransform(Transform transform)
    {
        if (transform == null) return null;

        var smr = transform.GetComponent<SkinnedMeshRenderer>();
        if (smr != null && smr.sharedMesh != null)
        {
            return smr.sharedMesh;
        }

        foreach (var childSmr in transform.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (childSmr != null && childSmr.sharedMesh != null)
            {
                return childSmr.sharedMesh;
            }
        }

        var meshFilter = transform.GetComponent<MeshFilter>();
        if (meshFilter != null && meshFilter.sharedMesh != null)
        {
            return meshFilter.sharedMesh;
        }

        foreach (var childMeshFilter in transform.GetComponentsInChildren<MeshFilter>(true))
        {
            if (childMeshFilter != null && childMeshFilter.sharedMesh != null)
            {
                return childMeshFilter.sharedMesh;
            }
        }

        return null;
    }

    private static int RefreshTargetMeshesByCurrentMeshName(Transform avatarRoot, string fbxPath, GameObject fbxRoot, HashSet<string> meshNameFilter)
    {
        var meshLookup = new Dictionary<string, Mesh>(StringComparer.Ordinal);
        foreach (var smr in fbxRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr == null || smr.sharedMesh == null || meshLookup.ContainsKey(smr.sharedMesh.name)) continue;
            meshLookup.Add(smr.sharedMesh.name, smr.sharedMesh);
        }

        foreach (var meshFilter in fbxRoot.GetComponentsInChildren<MeshFilter>(true))
        {
            if (meshFilter == null || meshFilter.sharedMesh == null || meshLookup.ContainsKey(meshFilter.sharedMesh.name)) continue;
            meshLookup.Add(meshFilter.sharedMesh.name, meshFilter.sharedMesh);
        }

        int refreshedCount = 0;
        foreach (var smr in avatarRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr == null || smr.sharedMesh == null) continue;
            if (meshNameFilter != null && meshNameFilter.Count > 0)
            {
                bool matchesFilter = meshNameFilter.Contains(smr.sharedMesh.name) || meshNameFilter.Contains(smr.transform.name);
                if (!matchesFilter) continue;
            }

            string currentAssetPath = MCBUtils.ToUnityPath(AssetDatabase.GetAssetPath(smr.sharedMesh));
            if (!string.Equals(currentAssetPath, fbxPath, StringComparison.OrdinalIgnoreCase)) continue;
            if (!meshLookup.TryGetValue(smr.sharedMesh.name, out var replacementMesh)) continue;

            Undo.RecordObject(smr, "Refresh Mesh from FBX");
            DescriptorFaceShapes.Assign(smr, replacementMesh);
            EditorUtility.SetDirty(smr);
            refreshedCount++;
        }

        return refreshedCount;
    }
}
#endif
