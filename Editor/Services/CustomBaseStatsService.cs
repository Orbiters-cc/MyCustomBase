#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Orbiters.Toolkit.Editor.VRChat.Budget;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Computes base-only stats comparing the default original base to a custom base version:
/// blendshape count, polygon (triangle) count, material slot count, estimated VRChat download size
/// contribution, and estimated loaded RAM contribution.
///
/// Strictly isolated from the creator's scene avatar: reads ONLY the original base model(s),
/// the custom base model(s) (matching the exact renderer bindings transferred on apply), and any
/// logic prefab / custom veins texture explicitly packaged with the version. Creator textures,
/// avatar materials, clothing, and accessories are never inspected.
///
/// Download and RAM formulas reuse My Avatar's DownloadSize model (VertexBytes, ShapeBytes,
/// ClipBytes, Vertices=0.33, Shapes=0.20, Clips=0.50, Shown=0.951), calibrated against real
/// Unity 2022.3.22f1 LZMA/Uncompressed AssetBundles and Profiler.GetRuntimeMemorySizeLong.
/// </summary>
public static class CustomBaseStatsService
{
    // My Avatar DownloadSize ratios (orbiters.myavatar/Editor/Optimization/DownloadSize.cs).
    internal const float VertexCompression = 0.33f;
    // Position-only blendshapes (dn=0, dt=0, e.g. MCB advanced mesh payloads and BlendShapeNormals=None FBXs):
    // 24 of 40 bytes per moved vertex are zeros; measured within ~8.4% of Unity LZMA AssetBundles.
    internal const float ShapePosOnlyCompression = 0.20f;
    // Full normal+tangent blendshapes (non-zero dn/dt): all 40 bytes carry float entropy;
    // measured 0.34-0.49 across real Unity LZMA AssetBundles.
    internal const float ShapeWithNormalsCompression = 0.42f;
    internal const float ClipCompression = 0.50f;
    // VRChat displays avatar download size ~5% under the built .vrca bundle.
    internal const float ShownScale = 0.951f;

    // Matches Unity's Mesh.AddBlendShapeFrame and NativeMeshPayloadService.SparseVectorEpsilon (1e-5):
    // sub-1e-5 floating-point dust from DCC exports is discarded when Unity packs sparse BlendShapeVertex data.
    private const float BlendShapeDeltaEpsilonSqr = 1e-10f;

    private const long PerComponentDownload = 300L;
    private const long RawComponentRam = 1024L;
    private const long RawClipHeader = 256L;

    /// <summary>
    /// Populates base-only original and custom stats on <paramref name="entry"/> during version packaging,
    /// while any temporary external FBX import is still loaded.
    /// </summary>
    internal static void PopulateEntryStats(
        FileManagerService.ModelFilePackageEntry entry,
        GameObject customModelOverride,
        bool includeDynamicNormalsBody,
        bool includeDynamicNormalsFlexing,
        IReadOnlyList<MeshBlendshapeSelection> dynamicNormalSelections)
    {
        if (entry == null) return;

        string sourceUnityPath = !string.IsNullOrWhiteSpace(entry.localTargetPath)
            ? MCBUtils.ToUnityPath(entry.localTargetPath)
            : StripOriginalBaseSuffix(entry.sourceFbxPath);
        if (string.IsNullOrWhiteSpace(sourceUnityPath)) return;

        string origTempFolder = null;
        string customTempPath = null;
        try
        {
            var originalModel = FileManagerService.LoadOriginalModel(sourceUnityPath, out origTempFolder);
            if (originalModel == null) return;

            GameObject customModel = customModelOverride != null ? customModelOverride : entry.customFbx;
            if (customModel == null && !string.IsNullOrWhiteSpace(entry.externalCustomFbxPath) && File.Exists(entry.externalCustomFbxPath))
            {
                customModel = NativeMeshPayloadService.ImportExternalFbxForPayload(entry.externalCustomFbxPath, out customTempPath);
            }

            // Avatar-only entry with no mesh replacement: original and custom meshes are identical (0 mesh delta).
            if (customModel == null)
            {
                var origOnly = MeasureModelRenderers(originalModel, entry.smrPaths, stripNonDynamicNormals: false, keepDynamicNormalShape: null, assumeReadable: false);
                entry.originalBaseStats = origOnly;
                entry.customBaseStats = CloneValues(origOnly);
                return;
            }

            var keptDynamic = BuildDynamicNormalPredicate(
                entry.useAdvancedMeshReplacement,
                includeDynamicNormalsBody,
                includeDynamicNormalsFlexing,
                dynamicNormalSelections);

            MeasureModelPair(
                originalModel,
                customModel,
                entry.smrPaths,
                stripNonDynamicCustomNormals: entry.useAdvancedMeshReplacement,
                keepDynamicNormalShape: keptDynamic,
                out var origStats,
                out var customStats);

            entry.originalBaseStats = origStats;
            entry.customBaseStats = customStats;
        }
        catch (Exception ex)
        {
            MCBLogger.LogWarning($"[MCB] Could not compute custom base stats for '{sourceUnityPath}': {ex.Message}");
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(customTempPath))
            {
                NativeMeshPayloadService.DeleteTemporaryImportedFbx(customTempPath);
            }
            FileManagerService.DeleteTemporaryImport(origTempFolder);
        }
    }

    /// <summary>
    /// Aggregates base-only stats for a version build across its model entries and explicitly packaged extras.
    /// Returns null if no model entries produced stats.
    /// </summary>
    public static CustomBaseStats ComputeForBuild(
        IEnumerable<FileManagerService.ModelFilePackageEntry> packageEntries,
        GameObject logicPrefab,
        bool includeCustomVeins,
        Texture2D customVeinsTexture,
        IEnumerable<string> additionalAnimationAssetPaths)
    {
        var original = new CustomBaseStatValues();
        var custom = new CustomBaseStatValues();
        bool hasAny = false;

        foreach (var entry in packageEntries ?? Enumerable.Empty<FileManagerService.ModelFilePackageEntry>())
        {
            if (entry == null) continue;
            if (entry.originalBaseStats == null || entry.customBaseStats == null)
            {
                return null;
            }
            AddTo(original, entry.originalBaseStats);
            AddTo(custom, entry.customBaseStats);
            hasAny = true;
        }

        if (!hasAny) return null;

        AddVersionExtras(custom, logicPrefab, includeCustomVeins, customVeinsTexture, additionalAnimationAssetPaths);
        return CustomBaseStats.FromComparison(original, custom);
    }

    /// <summary>
    /// Computes base-only stats directly from an original base model and a custom base model,
    /// selecting only the base SkinnedMeshRenderers mapped by <paramref name="smrPaths"/>.
    /// Never inspects scene materials, scene textures, or accessories.
    /// </summary>
    public static void MeasureModelPair(
        GameObject originalModel,
        GameObject customModel,
        IEnumerable<ModelFileSmrPathData> smrPaths,
        bool stripNonDynamicCustomNormals,
        Func<string, bool> keepDynamicNormalShape,
        out CustomBaseStatValues originalStats,
        out CustomBaseStatValues customStats)
    {
        var origMeshes = ResolveStrictModelMeshes(originalModel, smrPaths, "original");
        var customMeshes = ResolveStrictModelMeshes(customModel, smrPaths, "custom");
        if (smrPaths != null && smrPaths.Any(e => e != null) && origMeshes.Count != customMeshes.Count)
        {
            throw new InvalidDataException("Renderer bindings did not resolve to the same number of meshes on both models.");
        }

        originalStats = MeasureMeshList(
            origMeshes,
            stripNonDynamicNormals: false,
            keepDynamicNormalShape: null,
            assumeReadable: false);

        customStats = MeasureMeshList(
            customMeshes,
            stripNonDynamicNormals: stripNonDynamicCustomNormals,
            keepDynamicNormalShape: keepDynamicNormalShape,
            assumeReadable: stripNonDynamicCustomNormals);
    }

    /// <summary>
    /// Computes base-only stats for an already-published downloaded version so creators can backfill
    /// stats onto existing versions without re-uploading a package.
    /// </summary>
    public static CustomBaseStats ComputeForStoredVersion(VersionActions actions, CustomBaseVersion version)
    {
        if (actions == null) throw new ArgumentNullException(nameof(actions));
        if (version == null) throw new ArgumentNullException(nameof(version));

        var patches = actions.ResolveModelPatches(version);
        if (patches == null || patches.Count == 0)
        {
            throw new InvalidOperationException("This version does not contain mesh patches to measure.");
        }

        var original = new CustomBaseStatValues();
        var custom = new CustomBaseStatValues();
        bool measuredAny = false;

        foreach (var patch in patches)
        {
            if (patch == null) continue;
            string origPath = !string.IsNullOrWhiteSpace(patch.TargetFbxPath)
                ? MCBUtils.ToUnityPath(patch.TargetFbxPath)
                : StripOriginalBaseSuffix(patch.OriginalFbxPath);
            if (string.IsNullOrWhiteSpace(origPath)) continue;

            string origTemp = null;
            string decodedTemp = null;
            try
            {
                var origModel = FileManagerService.LoadOriginalModel(origPath, out origTemp);
                if (origModel == null)
                {
                    throw new FileNotFoundException($"Original base model '{origPath}' could not be loaded.");
                }

                var smrPaths = version.sourceFiles?
                    .FirstOrDefault(s => s != null && string.Equals(MCBUtils.ToUnityPath(s.path), origPath, StringComparison.OrdinalIgnoreCase))
                    ?.smrPaths;

                var origPart = MeasureModelRenderers(origModel, smrPaths, stripNonDynamicNormals: false, keepDynamicNormalShape: null, assumeReadable: false);
                CustomBaseStatValues customPart;

                if (patch.AdvancedMesh)
                {
                    var cached = NativeMeshPayloadService.FindCachedPayload(version, patch.Patch);
                    if (cached != null)
                    {
                        var meshes = (cached.renderers ?? new List<NativeMeshPayloadRenderer>())
                            .Where(r => r?.mesh != null)
                            .Select(r => r.mesh)
                            .ToList();
                        customPart = MeasureMeshList(meshes, stripNonDynamicNormals: false, keepDynamicNormalShape: null, assumeReadable: true);
                    }
                    else
                    {
                        if (string.IsNullOrWhiteSpace(patch.BinPath) || !File.Exists(patch.BinPath))
                        {
                            throw new FileNotFoundException($"Version {version.version} is not downloaded. Download it first, then submit its base stats.");
                        }
                        string keyPath = NativeMeshPayloadService.IsPlainPayloadTransform(patch.Patch?.transform) ? null : patch.OriginalFbxPath;
                        var prepared = NativeMeshPayloadService.ReadPayloadForPreview(patch.Patch, patch.BinPath, keyPath);
                        customPart = MeasurePreparedPayload(prepared);
                    }
                }
                else
                {
                    byte[] decodedBytes = VersionFbxExport.Decode(patch);
                    string tempFbxFile = Path.Combine(Path.GetTempPath(), $"mcb_stats_{Guid.NewGuid():N}.fbx");
                    try
                    {
                        File.WriteAllBytes(tempFbxFile, decodedBytes);
                        var customModel = NativeMeshPayloadService.ImportExternalFbxForPayload(tempFbxFile, out decodedTemp);
                        if (customModel == null)
                        {
                            throw new InvalidDataException($"Decoded FBX for '{origPath}' could not be imported.");
                        }
                        customPart = MeasureModelRenderers(customModel, smrPaths, stripNonDynamicNormals: false, keepDynamicNormalShape: null, assumeReadable: false);
                    }
                    finally
                    {
                        try { if (File.Exists(tempFbxFile)) File.Delete(tempFbxFile); } catch (IOException) { }
                    }
                }

                AddTo(original, origPart);
                AddTo(custom, customPart);
                measuredAny = true;
            }
            finally
            {
                if (!string.IsNullOrWhiteSpace(decodedTemp))
                {
                    NativeMeshPayloadService.DeleteTemporaryImportedFbx(decodedTemp);
                }
                FileManagerService.DeleteTemporaryImport(origTemp);
            }
        }

        if (!measuredAny)
        {
            throw new InvalidOperationException("No measurable base meshes were found for this version.");
        }

        string versionFolder = MCBUtils.GetVersionDataPath(version);
        GameObject logicPrefab = null;
        if (!string.IsNullOrWhiteSpace(versionFolder))
        {
            string logicPath = MCBUtils.CombineUnityPath(versionFolder, "mcb logic.prefab");
            logicPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(logicPath);
        }
        bool hasVeins = ExtraCustomizationUtils.HasFlag(version.extraCustomization, "customVeins");
        Texture2D veinsTex = null;
        if (hasVeins)
        {
            string veinsPath = MCBUtils.GetVersionVeinsTexturePath(version);
            if (!string.IsNullOrWhiteSpace(veinsPath))
            {
                veinsTex = AssetDatabase.LoadAssetAtPath<Texture2D>(veinsPath);
            }
        }
        AddVersionExtras(custom, logicPrefab, hasVeins, veinsTex, null);
        return CustomBaseStats.FromComparison(original, custom);
    }

    internal static List<Mesh> ResolveStrictModelMeshes(
        GameObject modelRoot,
        IEnumerable<ModelFileSmrPathData> smrPaths,
        string sideLabel)
    {
        if (modelRoot == null)
        {
            throw new InvalidDataException($"The {sideLabel} base model could not be loaded.");
        }

        var mappings = (smrPaths ?? Enumerable.Empty<ModelFileSmrPathData>())
            .Where(e => e != null)
            .ToList();

        var meshes = new List<Mesh>();
        var seenRenderers = new HashSet<int>();
        if (mappings.Count > 0)
        {
            foreach (var entry in mappings)
            {
                var smr = NativeMeshPayloadService.ResolveCustomRenderer(modelRoot.transform, entry);
                if (smr == null || smr.sharedMesh == null)
                {
                    throw new InvalidDataException($"Could not find renderer '{DescribeBinding(entry)}' on the {sideLabel} model.");
                }
                if (seenRenderers.Add(smr.GetInstanceID()))
                {
                    meshes.Add(smr.sharedMesh);
                }
            }
            return meshes;
        }

        foreach (var smr in modelRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr == null || smr.sharedMesh == null) continue;
            if (seenRenderers.Add(smr.GetInstanceID()))
            {
                meshes.Add(smr.sharedMesh);
            }
        }

        if (meshes.Count == 0)
        {
            throw new InvalidDataException($"No skinned base meshes were found on the {sideLabel} model.");
        }

        return meshes;
    }

    internal static string DescribeBinding(ModelFileSmrPathData entry)
    {
        if (entry == null) return "<unknown>";
        if (!string.IsNullOrWhiteSpace(entry.avatarPath)) return entry.avatarPath;
        if (!string.IsNullOrWhiteSpace(entry.fbxMeshPath)) return entry.fbxMeshPath;
        if (!string.IsNullOrWhiteSpace(entry.meshName)) return entry.meshName;
        if (!string.IsNullOrWhiteSpace(entry.rendererName)) return entry.rendererName;
        return "<unnamed>";
    }

    internal static CustomBaseStatValues MeasureModelRenderers(
        GameObject modelRoot,
        IEnumerable<ModelFileSmrPathData> smrPaths,
        bool stripNonDynamicNormals,
        Func<string, bool> keepDynamicNormalShape,
        bool assumeReadable,
        string sideLabel = "base")
    {
        var meshes = ResolveStrictModelMeshes(modelRoot, smrPaths, sideLabel);
        return MeasureMeshList(meshes, stripNonDynamicNormals, keepDynamicNormalShape, assumeReadable);
    }

    /// <summary>Measures a list of meshes directly (used by build, stored payload, and unit tests).</summary>
    public static CustomBaseStatValues MeasureMeshList(
        IEnumerable<Mesh> meshes,
        bool stripNonDynamicNormals = false,
        Func<string, bool> keepDynamicNormalShape = null,
        bool assumeReadable = false)
    {
        var result = new CustomBaseStatValues();
        if (meshes == null) return result;

        double bundleBytes = 0d;
        long ramBytes = 0L;
        string tempReadableDir = null;
        var tempReadableModels = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var rawMesh in meshes)
            {
                if (rawMesh == null) continue;

                // Blendshapes, polygons, and material slots are exact counts on the mesh.
                result.blendshapes += rawMesh.blendShapeCount;
                result.polygons += RankContributors.Triangles(rawMesh);
                result.materials += rawMesh.subMeshCount;

                // If an imported FBX mesh is non-readable (e.g. Rexouium original), load a temporary
                // readable copy so we never mutate the creator's original FBX .meta on disk.
                Mesh mesh = rawMesh;
                bool originallyReadable = rawMesh.isReadable;
                if (!rawMesh.isReadable && rawMesh.blendShapeCount > 0)
                {
                    mesh = LoadTemporaryReadableMesh(rawMesh, ref tempReadableDir, tempReadableModels);
                    if (mesh == null || !mesh.isReadable)
                    {
                        throw new InvalidDataException($"Base mesh '{rawMesh.name}' is not readable and a temporary readable copy could not be loaded.");
                    }
                }

                long vertexBytes = VertexBytes(mesh);
                MeasureBlendShapes(
                    mesh,
                    stripNonDynamicNormals,
                    keepDynamicNormalShape,
                    out long shapeRawBytes,
                    out double shapeCompressedBytes);

                bundleBytes += vertexBytes * VertexCompression + shapeCompressedBytes;
                bool runtimeReadable = assumeReadable || originallyReadable;
                ramBytes += vertexBytes * (runtimeReadable ? 2L : 1L) + shapeRawBytes;
            }
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(tempReadableDir))
            {
                FileManagerService.DeleteTemporaryImport(tempReadableDir);
            }
        }

        result.downloadBytes = Math.Max(0L, (long)Math.Round(bundleBytes * ShownScale));
        result.ramBytes = Math.Max(0L, ramBytes);
        return result;
    }

    internal static long VertexBytes(Mesh mesh)
    {
        if (mesh == null) return 0L;
        long vertices = 0L;
        for (int stream = 0; stream < mesh.vertexBufferCount; stream++)
        {
            vertices += (long)mesh.vertexCount * mesh.GetVertexBufferStride(stream);
        }
        long indices = 0L;
        for (int i = 0; i < mesh.subMeshCount; i++)
        {
            indices += mesh.GetIndexCount(i);
        }
        int indexStride = mesh.indexFormat == IndexFormat.UInt32 ? 4 : 2;
        long bindposes = (mesh.bindposes?.Length ?? 0) * 64L;
        return vertices + indices * indexStride + bindposes;
    }

    internal static void MeasureBlendShapes(
        Mesh mesh,
        bool stripNonDynamicNormals,
        Func<string, bool> keepDynamicNormalShape,
        out long rawBytes,
        out double compressedBytes)
    {
        rawBytes = 0L;
        compressedBytes = 0d;
        if (mesh == null || mesh.blendShapeCount == 0 || !mesh.isReadable) return;

        int n = mesh.vertexCount;
        if (n <= 0) return;

        var dv = new Vector3[n];
        var dn = new Vector3[n];
        var dt = new Vector3[n];

        for (int shape = 0; shape < mesh.blendShapeCount; shape++)
        {
            string shapeName = mesh.GetBlendShapeName(shape) ?? string.Empty;
            bool keepNormals = !stripNonDynamicNormals ||
                (keepDynamicNormalShape != null && keepDynamicNormalShape(shapeName));
            int frameCount = mesh.GetBlendShapeFrameCount(shape);

            for (int frame = 0; frame < frameCount; frame++)
            {
                Array.Clear(dv, 0, n);
                if (keepNormals)
                {
                    Array.Clear(dn, 0, n);
                    Array.Clear(dt, 0, n);
                    mesh.GetBlendShapeFrameVertices(shape, frame, dv, dn, dt);
                }
                else
                {
                    mesh.GetBlendShapeFrameVertices(shape, frame, dv, null, null);
                }

                long moved = 0L;
                bool anyNormalOrTangent = false;
                if (keepNormals)
                {
                    for (int v = 0; v < n; v++)
                    {
                        bool hasNt = dn[v].sqrMagnitude > BlendShapeDeltaEpsilonSqr || dt[v].sqrMagnitude > BlendShapeDeltaEpsilonSqr;
                        if (hasNt) anyNormalOrTangent = true;
                        if (dv[v].sqrMagnitude > BlendShapeDeltaEpsilonSqr || hasNt) moved++;
                    }
                }
                else
                {
                    for (int v = 0; v < n; v++)
                    {
                        if (dv[v].sqrMagnitude > BlendShapeDeltaEpsilonSqr) moved++;
                    }
                }

                // Unity BlendShapeVertex: Vector3 deltaPos + Vector3 deltaNormal + Vector3 deltaTangent + uint index = 40 B + 64 B frame header.
                long frameRaw = moved * 40L + 64L;
                rawBytes += frameRaw;
                float ratio = anyNormalOrTangent ? ShapeWithNormalsCompression : ShapePosOnlyCompression;
                compressedBytes += frameRaw * ratio;
            }
        }
    }

    private static CustomBaseStatValues MeasurePreparedPayload(NativeMeshPayloadService.PreparedPayloadAssetData prepared)
    {
        var result = new CustomBaseStatValues();
        if (prepared?.renderers == null) return result;

        double bundleBytes = 0d;
        long ramBytes = 0L;

        foreach (var renderer in prepared.renderers)
        {
            var mesh = renderer?.mesh;
            if (mesh == null) continue;

            int vertexCount = mesh.vertices?.Length ?? 0;
            int stride = 12; // position
            if (mesh.normals != null && mesh.normals.Length == vertexCount) stride += 12;
            if (mesh.tangents != null && mesh.tangents.Length == vertexCount) stride += 16;
            if (mesh.colors != null && mesh.colors.Length == vertexCount) stride += 4;
            if (mesh.uvs != null)
            {
                for (int ch = 0; ch < mesh.uvs.Length; ch++)
                {
                    if (mesh.uvs[ch] != null && mesh.uvs[ch].Count == vertexCount) stride += 16;
                }
            }
            if (mesh.boneWeights != null && mesh.boneWeights.Length == vertexCount) stride += 32;

            long indices = 0L;
            int polygons = 0;
            int subMeshes = mesh.subMeshes?.Count ?? 0;
            for (int s = 0; s < subMeshes; s++)
            {
                var sub = mesh.subMeshes[s];
                long idx = sub?.indices?.Length ?? 0;
                indices += idx;
                if (sub != null)
                {
                    if (sub.topology == MeshTopology.Triangles) polygons += (int)(idx / 3);
                    else if (sub.topology == MeshTopology.Quads) polygons += (int)(idx / 4 * 2);
                }
            }

            result.polygons += polygons;
            result.materials += subMeshes;
            result.blendshapes += mesh.blendShapes?.Count ?? 0;

            int indexStride = mesh.indexFormat == IndexFormat.UInt32 ? 4 : 2;
            long vertexBytes = (long)vertexCount * stride + indices * indexStride + (mesh.bindposes?.Length ?? 0) * 64L;

            long shapeRawBytes = 0L;
            double shapeCompressedBytes = 0d;
            if (mesh.blendShapes != null)
            {
                foreach (var shape in mesh.blendShapes)
                {
                    if (shape?.frames == null) continue;
                    foreach (var frame in shape.frames)
                    {
                        if (frame == null) continue;
                        var movedIndices = new HashSet<int>();
                        if (frame.vertices?.entries != null) foreach (var d in frame.vertices.entries) movedIndices.Add(d.index);
                        bool hasNt = false;
                        if (frame.normals?.entries != null && frame.normals.entries.Length > 0)
                        {
                            hasNt = true;
                            foreach (var d in frame.normals.entries) movedIndices.Add(d.index);
                        }
                        if (frame.tangents?.entries != null && frame.tangents.entries.Length > 0)
                        {
                            hasNt = true;
                            foreach (var d in frame.tangents.entries) movedIndices.Add(d.index);
                        }
                        long frameRaw = movedIndices.Count * 40L + 64L;
                        shapeRawBytes += frameRaw;
                        shapeCompressedBytes += frameRaw * (hasNt ? ShapeWithNormalsCompression : ShapePosOnlyCompression);
                    }
                }
            }

            bundleBytes += vertexBytes * VertexCompression + shapeCompressedBytes;
            // Prepared payloads materialize as readable Mesh assets (CPU + GPU buffers).
            ramBytes += vertexBytes * 2L + shapeRawBytes;
        }

        result.downloadBytes = Math.Max(0L, (long)Math.Round(bundleBytes * ShownScale));
        result.ramBytes = Math.Max(0L, ramBytes);
        return result;
    }

    private static void AddVersionExtras(
        CustomBaseStatValues target,
        GameObject logicPrefab,
        bool includeCustomVeins,
        Texture2D customVeinsTexture,
        IEnumerable<string> additionalAnimationAssetPaths)
    {
        if (target == null) return;

        double extraBundle = 0d;
        long extraRam = 0L;
        var seenClips = new HashSet<AnimationClip>();

        if (logicPrefab != null)
        {
            int components = logicPrefab.GetComponentsInChildren<Component>(true).Length;
            extraBundle += components * PerComponentDownload;
            extraRam += components * RawComponentRam;

            foreach (var animator in logicPrefab.GetComponentsInChildren<Animator>(true))
            {
                if (animator?.runtimeAnimatorController == null) continue;
                foreach (var clip in animator.runtimeAnimatorController.animationClips)
                {
                    if (clip != null && seenClips.Add(clip))
                    {
                        long raw = ClipBytes(clip);
                        extraBundle += raw * ClipCompression;
                        extraRam += raw;
                    }
                }
            }

            // Collect animation clips referenced by VRCFury or other serialized logic components on the prefab.
            string prefabPath = AssetDatabase.GetAssetPath(logicPrefab);
            if (!string.IsNullOrEmpty(prefabPath))
            {
                foreach (string dep in AssetDatabase.GetDependencies(prefabPath, true))
                {
                    var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(dep);
                    if (clip != null && seenClips.Add(clip))
                    {
                        long raw = ClipBytes(clip);
                        extraBundle += raw * ClipCompression;
                        extraRam += raw;
                    }
                }
            }

            var seenAudio = new HashSet<AudioClip>();
            foreach (var source in logicPrefab.GetComponentsInChildren<AudioSource>(true))
            {
                if (source?.clip == null || !seenAudio.Add(source.clip)) continue;
                long soundBytes = SoundBytes(source.clip);
                extraBundle += soundBytes;
                extraRam += soundBytes;
            }
        }

        foreach (string animPath in additionalAnimationAssetPaths ?? Enumerable.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(animPath)) continue;
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(animPath);
            if (clip != null && seenClips.Add(clip))
            {
                long raw = ClipBytes(clip);
                extraBundle += raw * ClipCompression;
                extraRam += raw;
            }
        }

        if (includeCustomVeins && customVeinsTexture != null)
        {
            EstimateTexture(customVeinsTexture, out long texBundle, out long texRam);
            extraBundle += texBundle;
            extraRam += texRam;
        }

        target.downloadBytes += Math.Max(0L, (long)Math.Round(extraBundle * ShownScale));
        target.ramBytes += Math.Max(0L, extraRam);
    }

    // Matches My Avatar DownloadSize.ClipBytes.
    private static long ClipBytes(AnimationClip clip)
    {
        if (clip == null) return 0L;
        long bytes = RawClipHeader;
        foreach (var binding in AnimationUtility.GetCurveBindings(clip))
        {
            var curve = AnimationUtility.GetEditorCurve(clip, binding);
            bytes += 48L + (curve != null ? curve.length * 16L : 0L);
        }
        foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
        {
            var keys = AnimationUtility.GetObjectReferenceCurve(clip, binding);
            bytes += 48L + (keys != null ? keys.Length * 8L : 0L);
        }
        return bytes;
    }

    private static long SoundBytes(AudioClip clip)
    {
        if (clip == null) return 0L;
        var importer = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(clip)) as AudioImporter;
        float seconds = clip.length;
        if (importer == null) return (long)(seconds * 16000f);
        var settings = importer.defaultSampleSettings;
        if (settings.compressionFormat == AudioCompressionFormat.PCM)
            return (long)(seconds * clip.frequency * clip.channels * 2f);
        if (settings.compressionFormat == AudioCompressionFormat.ADPCM)
            return (long)(seconds * clip.frequency * clip.channels / 2f);
        return (long)(seconds * clip.channels * (64000f + 256000f * settings.quality) / 8f);
    }

    // Estimates a single explicitly-shipped texture (e.g. optional custom veins normal map) using BC5/DXT5 block sizing.
    private static void EstimateTexture(Texture2D texture, out long bundleBytes, out long ramBytes)
    {
        bundleBytes = 0L;
        ramBytes = 0L;
        if (texture == null) return;
        int w = Math.Max(1, texture.width);
        int h = Math.Max(1, texture.height);
        bool mips = texture.mipmapCount > 1;
        // Normal maps (BC5/DXT5) use 1 byte per pixel; mip chain adds ~1/3.
        double raw = (double)w * h * (mips ? (4.0 / 3.0) : 1.0);
        ramBytes = (long)Math.Round(raw);
        // Conservative BC5 LZMA ratio matching My Avatar's mid-entropy normal map estimate (~0.35x).
        bundleBytes = (long)Math.Round(raw * 0.35);
    }

    private static Mesh LoadTemporaryReadableMesh(
        Mesh originalMesh,
        ref string tempDir,
        Dictionary<string, GameObject> loadedModels)
    {
        string assetPath = AssetDatabase.GetAssetPath(originalMesh);
        if (string.IsNullOrWhiteSpace(assetPath) || !(AssetImporter.GetAtPath(assetPath) is ModelImporter))
        {
            return null;
        }

        if (!loadedModels.TryGetValue(assetPath, out var tempModel))
        {
            string fullSrc = Path.GetFullPath(assetPath);
            if (!File.Exists(fullSrc)) return null;

            if (string.IsNullOrWhiteSpace(tempDir))
            {
                tempDir = MCBUtils.CombineUnityPath(MCBUtils.ASSETS_BASE_FOLDER, "generated", "statsTemp", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path.GetFullPath(tempDir));
            }

            string copyUnityPath = MCBUtils.CombineUnityPath(tempDir, Path.GetFileName(assetPath));
            string copyFullPath = Path.GetFullPath(copyUnityPath);
            File.Copy(fullSrc, copyFullPath, overwrite: true);

            string srcMeta = fullSrc + ".meta";
            if (File.Exists(srcMeta))
            {
                string metaText = File.ReadAllText(srcMeta);
                metaText = System.Text.RegularExpressions.Regex.Replace(metaText, @"(?m)^guid: [0-9a-f]{32}", "guid: " + GUID.Generate());
                metaText = System.Text.RegularExpressions.Regex.Replace(metaText, @"(?m)^(\s*isReadable:\s*)0\b", "${1}1");
                File.WriteAllText(copyFullPath + ".meta", metaText);
            }

            AssetDatabase.ImportAsset(copyUnityPath, ImportAssetOptions.ForceSynchronousImport);
            var importer = AssetImporter.GetAtPath(copyUnityPath) as ModelImporter;
            if (importer != null && !importer.isReadable)
            {
                importer.isReadable = true;
                importer.SaveAndReimport();
            }

            tempModel = AssetDatabase.LoadAssetAtPath<GameObject>(copyUnityPath);
            loadedModels[assetPath] = tempModel;
        }

        if (tempModel == null) return null;
        foreach (var smr in tempModel.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr?.sharedMesh != null &&
                string.Equals(smr.sharedMesh.name, originalMesh.name, StringComparison.Ordinal) &&
                smr.sharedMesh.vertexCount == originalMesh.vertexCount &&
                smr.sharedMesh.blendShapeCount == originalMesh.blendShapeCount)
            {
                return smr.sharedMesh;
            }
        }
        return null;
    }

    private static Func<string, bool> BuildDynamicNormalPredicate(
        bool useAdvancedMesh,
        bool includeBody,
        bool includeFlexing,
        IReadOnlyList<MeshBlendshapeSelection> selections)
    {
        if (!useAdvancedMesh) return null;
        var explicitNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (selections != null)
        {
            foreach (var sel in selections)
            {
                if (sel?.names == null) continue;
                foreach (string name in sel.names)
                {
                    if (!string.IsNullOrWhiteSpace(name)) explicitNames.Add(name);
                }
            }
        }
        if (explicitNames.Count > 0)
        {
            return shapeName => !string.IsNullOrEmpty(shapeName) && explicitNames.Contains(shapeName);
        }
        if (includeBody || includeFlexing)
        {
            return shapeName => !string.IsNullOrEmpty(shapeName) &&
                ((includeBody && shapeName.IndexOf("muscle", StringComparison.OrdinalIgnoreCase) >= 0) ||
                 (includeFlexing && shapeName.IndexOf("flex", StringComparison.OrdinalIgnoreCase) >= 0));
        }
        return null;
    }

    private static void AddTo(CustomBaseStatValues acc, CustomBaseStatValues part)
    {
        if (acc == null || part == null) return;
        acc.blendshapes += part.blendshapes;
        acc.polygons += part.polygons;
        acc.materials += part.materials;
        acc.downloadBytes += part.downloadBytes;
        acc.ramBytes += part.ramBytes;
    }

    private static CustomBaseStatValues CloneValues(CustomBaseStatValues src)
    {
        if (src == null) return new CustomBaseStatValues();
        return new CustomBaseStatValues
        {
            blendshapes = src.blendshapes,
            polygons = src.polygons,
            materials = src.materials,
            downloadBytes = src.downloadBytes,
            ramBytes = src.ramBytes
        };
    }

    private static string StripOriginalBaseSuffix(string path)
    {
        string normalized = MCBUtils.ToUnityPath(path);
        return !string.IsNullOrWhiteSpace(normalized) &&
               normalized.EndsWith(FileManagerService.OriginalBaseSuffix, StringComparison.OrdinalIgnoreCase)
            ? normalized.Substring(0, normalized.Length - FileManagerService.OriginalBaseSuffix.Length)
            : normalized;
    }

    /// <summary>Compact single-line summary for MCB's version details panel.</summary>
    internal static string FormatCompactSummary(CustomBaseStats stats)
    {
        if (stats?.original == null || stats.custom == null) return null;
        var d = stats.delta ?? CustomBaseStats.FromComparison(stats.original, stats.custom).delta;
        return string.Format(
            CultureInfo.InvariantCulture,
            "Blendshapes {0:N0} -> {1:N0} ({2})  |  Polygons {3:N0} -> {4:N0} ({5})  |  Materials {6:N0} -> {7:N0} ({8})  |  Download {9}  |  RAM {10}",
            stats.original.blendshapes, stats.custom.blendshapes, FormatSignedInt(d.blendshapes),
            stats.original.polygons, stats.custom.polygons, FormatSignedInt(d.polygons),
            stats.original.materials, stats.custom.materials, FormatSignedInt(d.materials),
            FormatSignedMb(d.downloadBytes),
            FormatSignedMb(d.ramBytes));
    }

    private static string FormatSignedInt(int value)
    {
        if (value > 0) return "+" + value.ToString("N0", CultureInfo.InvariantCulture);
        return value.ToString("N0", CultureInfo.InvariantCulture);
    }

    private static string FormatSignedMb(long bytes)
    {
        double mb = Math.Round(bytes / (1024d * 1024d), 1);
        if (Math.Abs(mb) < 0.05) return "0.0 MB";
        return (mb > 0 ? "+" : "") + mb.ToString("0.0", CultureInfo.InvariantCulture) + " MB";
    }
}
#endif
