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
/// blendshape count, triangle count, material slot count, measured compressed size of the
/// base meshes (from temporary mesh-only LZMA AssetBundles), and loaded mesh memory.
///
/// Strictly isolated from the creator's scene avatar: reads ONLY the paired base meshes
/// resolved by the version's own renderer bindings. Creator textures, avatar materials,
/// clothing, accessories, logic prefabs, audio, and optional effects are never included.
/// </summary>
public static class CustomBaseStatsService
{
    // Matches Unity's Mesh.AddBlendShapeFrame and NativeMeshPayloadService.SparseVectorEpsilon (1e-5):
    // sub-1e-5 floating-point dust from DCC exports is discarded when Unity packs sparse BlendShapeVertex data.
    private const float BlendShapeDeltaEpsilonSqr = 1e-10f;

    // Test seams (null in production).
    internal static Func<string, AssetBundleBuild[], BuildAssetBundleOptions, BuildTarget, AssetBundleManifest> BundleBuilderForTests;
    internal static Func<float, string, bool> ProgressReporterForTests;
    internal static Action<string> TempFolderCleanerForTests;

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
        bool origHasDownload = true;
        bool customHasDownload = true;

        foreach (var entry in packageEntries ?? Enumerable.Empty<FileManagerService.ModelFilePackageEntry>())
        {
            if (entry == null) continue;
            if (entry.originalBaseStats == null || entry.customBaseStats == null)
            {
                return null;
            }
            AddTo(original, entry.originalBaseStats, ref origHasDownload);
            AddTo(custom, entry.customBaseStats, ref customHasDownload);
            hasAny = true;
        }

        if (!hasAny) return null;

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
        MeasureModelPair(
            originalModel,
            customModel,
            smrPaths,
            stripNonDynamicCustomNormals,
            keepDynamicNormalShape,
            out originalStats,
            out customStats,
            out _);
    }

    public static void MeasureModelPair(
        GameObject originalModel,
        GameObject customModel,
        IEnumerable<ModelFileSmrPathData> smrPaths,
        bool stripNonDynamicCustomNormals,
        Func<string, bool> keepDynamicNormalShape,
        out CustomBaseStatValues originalStats,
        out CustomBaseStatValues customStats,
        out string downloadOmissionReason)
    {
        var origMeshes = ResolveStrictModelMeshes(originalModel, smrPaths, "original");
        var customMeshes = ResolveStrictModelMeshes(customModel, smrPaths, "custom");
        if (smrPaths != null && smrPaths.Any(e => e != null) && origMeshes.Count != customMeshes.Count)
        {
            throw new InvalidDataException("Renderer bindings did not resolve to the same number of meshes on both models.");
        }

        MeasureMeshPair(
            origMeshes,
            customMeshes,
            stripNonDynamicCustomNormals: stripNonDynamicCustomNormals,
            keepDynamicNormalShape: keepDynamicNormalShape,
            assumeCustomReadable: stripNonDynamicCustomNormals,
            out originalStats,
            out customStats,
            out downloadOmissionReason);
    }

    internal static void MeasureMeshPair(
        IReadOnlyList<Mesh> originalMeshes,
        IReadOnlyList<Mesh> customMeshes,
        bool stripNonDynamicCustomNormals,
        Func<string, bool> keepDynamicNormalShape,
        bool assumeCustomReadable,
        out CustomBaseStatValues originalStats,
        out CustomBaseStatValues customStats,
        out string downloadOmissionReason)
    {
        downloadOmissionReason = null;
        string tempReadableDir = null;
        var tempReadableModels = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);
        var preparedOrig = new List<Mesh>();
        var preparedCustom = new List<Mesh>();
        var ownedClones = new List<Mesh>();

        try
        {
            originalStats = MeasureCountsAndMemory(
                originalMeshes,
                stripNonDynamicNormals: false,
                keepDynamicNormalShape: null,
                assumeReadable: false,
                ref tempReadableDir,
                tempReadableModels,
                preparedOrig,
                ownedClones);

            customStats = MeasureCountsAndMemory(
                customMeshes,
                stripNonDynamicNormals: stripNonDynamicCustomNormals,
                keepDynamicNormalShape: keepDynamicNormalShape,
                assumeReadable: assumeCustomReadable,
                ref tempReadableDir,
                tempReadableModels,
                preparedCustom,
                ownedClones);

            if (TryMeasureMeshBundles(new IReadOnlyList<Mesh>[] { preparedOrig, preparedCustom }, out long[] bundleSizes, out string bundleError))
            {
                originalStats.downloadBytes = bundleSizes[0];
                customStats.downloadBytes = bundleSizes[1];
            }
            else
            {
                originalStats.downloadBytes = null;
                customStats.downloadBytes = null;
                downloadOmissionReason = bundleError;
            }
        }
        finally
        {
            for (int i = 0; i < ownedClones.Count; i++)
            {
                if (ownedClones[i] != null) UnityEngine.Object.DestroyImmediate(ownedClones[i]);
            }
            SafeDeleteTemporaryImport(tempReadableDir);
        }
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
        bool origHasDownload = true;
        bool customHasDownload = true;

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

                AddTo(original, origPart, ref origHasDownload);
                AddTo(custom, customPart, ref customHasDownload);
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

    /// <summary>Measures a list of meshes directly (used by build, calibration, and unit tests).</summary>
    public static CustomBaseStatValues MeasureMeshList(
        IEnumerable<Mesh> meshes,
        bool stripNonDynamicNormals = false,
        Func<string, bool> keepDynamicNormalShape = null,
        bool assumeReadable = false)
    {
        return MeasureMeshList(meshes, stripNonDynamicNormals, keepDynamicNormalShape, assumeReadable, out _);
    }

    public static CustomBaseStatValues MeasureMeshList(
        IEnumerable<Mesh> meshes,
        bool stripNonDynamicNormals,
        Func<string, bool> keepDynamicNormalShape,
        bool assumeReadable,
        out string downloadOmissionReason)
    {
        downloadOmissionReason = null;
        var list = (meshes ?? Enumerable.Empty<Mesh>()).Where(m => m != null).ToList();
        if (list.Count == 0)
        {
            return new CustomBaseStatValues { downloadBytes = 0L };
        }

        string tempReadableDir = null;
        var tempReadableModels = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);
        var preparedMeshes = new List<Mesh>();
        var ownedClones = new List<Mesh>();

        try
        {
            var result = MeasureCountsAndMemory(
                list,
                stripNonDynamicNormals,
                keepDynamicNormalShape,
                assumeReadable,
                ref tempReadableDir,
                tempReadableModels,
                preparedMeshes,
                ownedClones);

            if (TryMeasureMeshBundles(new IReadOnlyList<Mesh>[] { preparedMeshes }, out long[] sizes, out string bundleError))
            {
                result.downloadBytes = sizes[0];
            }
            else
            {
                result.downloadBytes = null;
                downloadOmissionReason = bundleError;
            }
            return result;
        }
        finally
        {
            for (int i = 0; i < ownedClones.Count; i++)
            {
                if (ownedClones[i] != null) UnityEngine.Object.DestroyImmediate(ownedClones[i]);
            }
            SafeDeleteTemporaryImport(tempReadableDir);
        }
    }

    private static CustomBaseStatValues MeasureCountsAndMemory(
        IReadOnlyList<Mesh> meshes,
        bool stripNonDynamicNormals,
        Func<string, bool> keepDynamicNormalShape,
        bool assumeReadable,
        ref string tempReadableDir,
        Dictionary<string, GameObject> tempReadableModels,
        List<Mesh> preparedMeshesForBundle,
        List<Mesh> ownedClones)
    {
        var result = new CustomBaseStatValues();
        long ramBytes = 0L;

        foreach (var rawMesh in meshes ?? Array.Empty<Mesh>())
        {
            if (rawMesh == null) continue;

            // Blendshapes, triangles, and material slots are exact counts on the mesh.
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
            long shapeRawBytes = MeasureBlendShapeMemory(mesh, stripNonDynamicNormals, keepDynamicNormalShape);
            bool runtimeReadable = assumeReadable || originallyReadable;
            ramBytes += vertexBytes * (runtimeReadable ? 2L : 1L) + shapeRawBytes;

            if (stripNonDynamicNormals && mesh.blendShapeCount > 0)
            {
                var strippedClone = CloneMeshWithStrippedNormals(mesh, keepDynamicNormalShape);
                ownedClones.Add(strippedClone);
                preparedMeshesForBundle.Add(strippedClone);
            }
            else
            {
                preparedMeshesForBundle.Add(mesh);
            }
        }

        result.ramBytes = Math.Max(0L, ramBytes);
        return result;
    }

    private static Mesh CloneMeshWithStrippedNormals(Mesh source, Func<string, bool> keepDynamicNormalShape)
    {
        var clone = UnityEngine.Object.Instantiate(source);
        clone.name = source.name;
        int shapeCount = source.blendShapeCount;
        int n = source.vertexCount;
        if (shapeCount <= 0 || n <= 0 || !source.isReadable)
        {
            return clone;
        }

        clone.ClearBlendShapes();
        var dv = new Vector3[n];
        var dn = new Vector3[n];
        var dt = new Vector3[n];

        for (int shape = 0; shape < shapeCount; shape++)
        {
            string shapeName = source.GetBlendShapeName(shape) ?? string.Empty;
            bool keepNormals = keepDynamicNormalShape != null && keepDynamicNormalShape(shapeName);
            int frameCount = source.GetBlendShapeFrameCount(shape);
            for (int frame = 0; frame < frameCount; frame++)
            {
                float weight = source.GetBlendShapeFrameWeight(shape, frame);
                Array.Clear(dv, 0, n);
                if (keepNormals)
                {
                    Array.Clear(dn, 0, n);
                    Array.Clear(dt, 0, n);
                    source.GetBlendShapeFrameVertices(shape, frame, dv, dn, dt);
                    clone.AddBlendShapeFrame(shapeName, weight, dv, dn, dt);
                }
                else
                {
                    source.GetBlendShapeFrameVertices(shape, frame, dv, null, null);
                    clone.AddBlendShapeFrame(shapeName, weight, dv, null, null);
                }
            }
        }
        return clone;
    }

    /// <summary>
    /// Builds temporary mesh-only LZMA AssetBundles for each non-empty mesh group using the active
    /// build target (without switching build target or modifying the scene), measures exact bundle
    /// file lengths in bytes, and removes every temporary asset, meta file, and bundle folder.
    /// </summary>
    internal static bool TryMeasureMeshBundles(
        IReadOnlyList<IReadOnlyList<Mesh>> groups,
        out long[] bundleSizes,
        out string failureReason,
        bool showProgress = true)
    {
        failureReason = null;
        int groupCount = groups?.Count ?? 0;
        bundleSizes = new long[groupCount];
        if (groupCount == 0)
        {
            return true;
        }

        bool anyMeshes = false;
        for (int g = 0; g < groupCount; g++)
        {
            if (groups[g] != null && groups[g].Count > 0)
            {
                anyMeshes = true;
                break;
            }
        }
        if (!anyMeshes)
        {
            return true;
        }

        string tempRootUnityPath = MCBUtils.CombineUnityPath(MCBUtils.ASSETS_BASE_FOLDER, "generated", "statsBundleTemp");
        string generatedUnityPath = MCBUtils.CombineUnityPath(MCBUtils.ASSETS_BASE_FOLDER, "generated");
        string mcbRootUnityPath = MCBUtils.ToUnityPath(MCBUtils.ASSETS_BASE_FOLDER);
        bool hadMcbRoot = Directory.Exists(Path.GetFullPath(mcbRootUnityPath));
        bool hadGenerated = Directory.Exists(Path.GetFullPath(generatedUnityPath));
        bool hadTempRoot = Directory.Exists(Path.GetFullPath(tempRootUnityPath));

        // Deterministic staging path and deterministic per-slot GUIDs ensure identical meshes
        // always produce byte-for-byte identical LZMA AssetBundles across publish and backfill.
        string tempAssetDir = MCBUtils.CombineUnityPath(tempRootUnityPath, "work");
        string bundleOutDir = Path.Combine(Path.GetTempPath(), "mcb_stats_bundle_" + Guid.NewGuid().ToString("N"));
        var unpersistedClones = new List<Mesh>();
        bool assetEditingStarted = false;

        try
        {
            if (ReportBundleProgress(showProgress, 0.10f, "Preparing temporary base meshes for size measurement..."))
            {
                failureReason = "Compressed mesh size measurement was cancelled.";
                return false;
            }

            if (Directory.Exists(Path.GetFullPath(tempAssetDir)))
            {
                SafeDeleteTemporaryImport(tempAssetDir);
            }
            Directory.CreateDirectory(Path.GetFullPath(tempAssetDir));
            Directory.CreateDirectory(bundleOutDir);

            var builds = new List<AssetBundleBuild>();
            var buildGroupIndices = new List<int>();
            var createdAssets = new List<(string unityPath, string deterministicGuid)>();

            AssetDatabase.StartAssetEditing();
            assetEditingStarted = true;
            try
            {
                for (int g = 0; g < groupCount; g++)
                {
                    var group = groups[g];
                    if (group == null || group.Count == 0)
                    {
                        bundleSizes[g] = 0L;
                        continue;
                    }

                    var assetNames = new List<string>(group.Count);
                    for (int m = 0; m < group.Count; m++)
                    {
                        var sourceMesh = group[m];
                        if (sourceMesh == null) continue;

                        var clone = UnityEngine.Object.Instantiate(sourceMesh);
                        clone.name = string.IsNullOrEmpty(sourceMesh.name) ? $"Mesh_{g}_{m}" : sourceMesh.name;
                        unpersistedClones.Add(clone);

                        string assetPath = MCBUtils.CombineUnityPath(tempAssetDir, $"g{g}_m{m}.asset");
                        AssetDatabase.CreateAsset(clone, assetPath);
                        unpersistedClones.Remove(clone);
                        assetNames.Add(assetPath);
                        // Fixed 32-hex GUID per (group, meshIndex) so bundle CAB hashes are deterministic.
                        createdAssets.Add((assetPath, $"00000000000040008000{(g & 0xFFFF):x4}{(m & 0xFFFFFFFF):x8}"));
                    }

                    if (assetNames.Count > 0)
                    {
                        builds.Add(new AssetBundleBuild
                        {
                            assetBundleName = $"mcb_stats_{g}.ab",
                            assetNames = assetNames.ToArray()
                        });
                        buildGroupIndices.Add(g);
                    }
                }
            }
            finally
            {
                if (assetEditingStarted)
                {
                    AssetDatabase.StopAssetEditing();
                    assetEditingStarted = false;
                }
            }

            AssetDatabase.SaveAssets();

            // Rewrite each temporary mesh's .meta GUID to its deterministic slot GUID and reimport once.
            bool rewroteMeta = false;
            foreach (var item in createdAssets)
            {
                string metaPath = Path.GetFullPath(item.unityPath) + ".meta";
                if (!File.Exists(metaPath)) continue;
                string metaText = File.ReadAllText(metaPath);
                string updated = System.Text.RegularExpressions.Regex.Replace(
                    metaText,
                    @"(?m)^guid: [0-9a-f]{32}",
                    "guid: " + item.deterministicGuid);
                if (!string.Equals(updated, metaText, StringComparison.Ordinal))
                {
                    File.WriteAllText(metaPath, updated);
                    rewroteMeta = true;
                }
            }
            if (rewroteMeta)
            {
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            }

            if (ReportBundleProgress(showProgress, 0.45f, "Building temporary mesh-only AssetBundles (LZMA)..."))
            {
                failureReason = "Compressed mesh size measurement was cancelled.";
                return false;
            }

            if (builds.Count == 0)
            {
                return true;
            }

            BuildTarget target = EditorUserBuildSettings.activeBuildTarget;
            var builder = BundleBuilderForTests ?? BuildPipeline.BuildAssetBundles;
            var manifest = builder(bundleOutDir, builds.ToArray(), BuildAssetBundleOptions.ForceRebuildAssetBundle, target);
            if (manifest == null)
            {
                failureReason = "Compressed mesh size could not be measured (Unity AssetBundle build failed).";
                return false;
            }

            if (ReportBundleProgress(showProgress, 0.90f, "Reading measured mesh bundle sizes..."))
            {
                failureReason = "Compressed mesh size measurement was cancelled.";
                return false;
            }

            for (int i = 0; i < builds.Count; i++)
            {
                string bundleFile = Path.Combine(bundleOutDir, builds[i].assetBundleName);
                if (!File.Exists(bundleFile))
                {
                    failureReason = $"Compressed mesh size could not be measured (missing temporary bundle '{builds[i].assetBundleName}').";
                    return false;
                }
                bundleSizes[buildGroupIndices[i]] = new FileInfo(bundleFile).Length;
            }

            return true;
        }
        catch (Exception ex)
        {
            failureReason = $"Compressed mesh size could not be measured: {ex.Message}";
            MCBLogger.LogWarning($"[MCB] {failureReason}");
            return false;
        }
        finally
        {
            if (assetEditingStarted)
            {
                try { AssetDatabase.StopAssetEditing(); } catch { }
            }
            for (int i = 0; i < unpersistedClones.Count; i++)
            {
                if (unpersistedClones[i] != null) UnityEngine.Object.DestroyImmediate(unpersistedClones[i]);
            }
            if (showProgress && ProgressReporterForTests == null)
            {
                try { EditorUtility.ClearProgressBar(); } catch { }
            }
            SafeDeleteTemporaryImport(tempAssetDir);
            if (!hadTempRoot) TryPruneEmptyAssetFolder(tempRootUnityPath);
            if (!hadGenerated) TryPruneEmptyAssetFolder(generatedUnityPath);
            if (!hadMcbRoot) TryPruneEmptyAssetFolder(mcbRootUnityPath);
            SafeDeleteFilesystemDirectory(bundleOutDir);
        }
    }

    private static bool ReportBundleProgress(bool showProgress, float progress, string info)
    {
        if (!showProgress) return false;
        if (ProgressReporterForTests != null)
        {
            return ProgressReporterForTests(progress, info);
        }
        return EditorUtility.DisplayCancelableProgressBar("Measuring Base Stats", info, progress);
    }

    internal static void SafeDeleteTemporaryImport(string unityFolderPath)
    {
        if (string.IsNullOrWhiteSpace(unityFolderPath)) return;
        try
        {
            if (TempFolderCleanerForTests != null)
            {
                TempFolderCleanerForTests(unityFolderPath);
                return;
            }
            FileManagerService.DeleteTemporaryImport(unityFolderPath);
        }
        catch (Exception ex)
        {
            MCBLogger.LogWarning($"[MCB] Could not clean up temporary stats folder '{unityFolderPath}': {ex.Message}");
        }
    }

    private static void TryPruneEmptyAssetFolder(string unityFolderPath)
    {
        if (string.IsNullOrWhiteSpace(unityFolderPath)) return;
        try
        {
            string fullPath = Path.GetFullPath(unityFolderPath);
            if (Directory.Exists(fullPath) && !Directory.EnumerateFileSystemEntries(fullPath).Any())
            {
                SafeDeleteTemporaryImport(unityFolderPath);
            }
        }
        catch (Exception ex)
        {
            MCBLogger.LogWarning($"[MCB] Could not prune empty temporary folder '{unityFolderPath}': {ex.Message}");
        }
    }

    private static void SafeDeleteFilesystemDirectory(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return;
        try
        {
            if (Directory.Exists(fullPath))
            {
                Directory.Delete(fullPath, recursive: true);
            }
        }
        catch (Exception ex)
        {
            MCBLogger.LogWarning($"[MCB] Could not delete temporary bundle output '{fullPath}': {ex.Message}");
        }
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

    internal static long MeasureBlendShapeMemory(
        Mesh mesh,
        bool stripNonDynamicNormals,
        Func<string, bool> keepDynamicNormalShape)
    {
        long rawBytes = 0L;
        if (mesh == null || mesh.blendShapeCount == 0 || !mesh.isReadable) return 0L;

        int n = mesh.vertexCount;
        if (n <= 0) return 0L;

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
                if (keepNormals)
                {
                    for (int v = 0; v < n; v++)
                    {
                        bool hasNt = dn[v].sqrMagnitude > BlendShapeDeltaEpsilonSqr || dt[v].sqrMagnitude > BlendShapeDeltaEpsilonSqr;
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
                rawBytes += moved * 40L + 64L;
            }
        }
        return rawBytes;
    }

    private static CustomBaseStatValues MeasurePreparedPayload(NativeMeshPayloadService.PreparedPayloadAssetData prepared)
    {
        if (prepared?.renderers == null) return new CustomBaseStatValues();
        var tempMeshes = new List<Mesh>();
        try
        {
            foreach (var renderer in prepared.renderers)
            {
                if (renderer?.mesh == null) continue;
                tempMeshes.Add(NativeMeshPayloadService.CreateMeshFromPreparedData(renderer.mesh));
            }
            return MeasureMeshList(tempMeshes, stripNonDynamicNormals: false, keepDynamicNormalShape: null, assumeReadable: true);
        }
        finally
        {
            for (int i = 0; i < tempMeshes.Count; i++)
            {
                if (tempMeshes[i] != null) UnityEngine.Object.DestroyImmediate(tempMeshes[i]);
            }
        }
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

    private static void AddTo(CustomBaseStatValues acc, CustomBaseStatValues part, ref bool hasDownload)
    {
        if (acc == null || part == null) return;
        acc.blendshapes += part.blendshapes;
        acc.polygons += part.polygons;
        acc.materials += part.materials;
        if (hasDownload && part.downloadBytes.HasValue)
        {
            acc.downloadBytes = (acc.downloadBytes ?? 0L) + part.downloadBytes.Value;
        }
        else
        {
            hasDownload = false;
            acc.downloadBytes = null;
        }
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

    /// <summary>Compact single-line summary for MCB's version details and publish panels.</summary>
    internal static string FormatCompactSummary(CustomBaseStats stats)
    {
        if (stats?.original == null || stats.custom == null) return null;
        var d = stats.delta ?? CustomBaseStats.FromComparison(stats.original, stats.custom).delta;
        string downloadPart = d.downloadBytes.HasValue
            ? $"Compressed base meshes {FormatSignedMiB(d.downloadBytes.Value)}"
            : "Compressed base meshes omitted";
        return string.Format(
            CultureInfo.InvariantCulture,
            "Blendshapes {0:N0} -> {1:N0} ({2})  |  Triangles {3:N0} -> {4:N0} ({5})  |  Material slots {6:N0} -> {7:N0} ({8})  |  {9}  |  Loaded mesh memory {10}",
            stats.original.blendshapes, stats.custom.blendshapes, FormatSignedInt(d.blendshapes),
            stats.original.polygons, stats.custom.polygons, FormatSignedInt(d.polygons),
            stats.original.materials, stats.custom.materials, FormatSignedInt(d.materials),
            downloadPart,
            FormatSignedMiB(d.ramBytes));
    }

    private static string FormatSignedInt(int value)
    {
        if (value > 0) return "+" + value.ToString("N0", CultureInfo.InvariantCulture);
        return value.ToString("N0", CultureInfo.InvariantCulture);
    }

    private static string FormatSignedMiB(long bytes)
    {
        double mib = Math.Round(bytes / (1024d * 1024d), 1);
        if (Math.Abs(mib) < 0.05) return "0.0 MiB";
        return (mib > 0 ? "+" : "") + mib.ToString("0.0", CultureInfo.InvariantCulture) + " MiB";
    }
}
#endif
