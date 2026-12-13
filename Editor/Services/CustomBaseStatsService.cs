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
using UnityEngine.UIElements;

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

    // Must stay aligned with backend/src/services/mcbVersionStatsService.js STAT_BOUNDS so uploads are never rejected.
    internal const int MaxServerBlendshapes = 50000;
    internal const int MaxServerPolygons = 50000000;
    internal const int MaxServerMaterials = 5000;
    internal const long MaxServerDownloadBytes = 2L * 1024L * 1024L * 1024L;
    internal const long MaxServerRamBytes = 8L * 1024L * 1024L * 1024L;

    /// <summary>
    /// The largest file one temporary mesh may make for MCB to measure its download size. Unity writes a mesh asset in one
    /// block and crashes past 2 GiB: in a Force Text project the text form is what counts, about four times the data
    /// (Ultirex V5.1's body, 129,368 vertices x 503 blendshapes: 664 MB of data, about 2.3 GB of text, crashed Unity
    /// 2022.3 in its YAML writer). Over the limit the download size is left out; the counts and loaded mesh memory are
    /// still measured.
    /// </summary>
    internal const long MaxMeasurableMeshBytes = 1L << 30;
    /// <summary>The most mesh data (as held in memory) one measurement copies and bundles in all, original and custom together.</summary>
    internal const long MaxMeasurableTotalBytes = 2L << 30;
    /// <summary>
    /// A blendshape vertex written as text, at most: three vectors of up to 15-character floats plus its index and keys.
    /// Unity's own files average about 150 bytes (Rexouium 1.6's body: 23 MB of data, 80.6 MB of text).
    /// </summary>
    internal const long TextBytesPerShapeVertex = 256L;

    // Test seams (null in production).
    internal static long? MaxMeasurableMeshBytesForTests;
    internal static long? MaxMeasurableTotalBytesForTests;
    /// <summary>Folder of the "measuring" and "stopped Unity" records; the project's Library/MCB in production.</summary>
    internal static string MeasuringRecordFolderForTests;
    internal static Func<string, AssetBundleBuild[], BuildAssetBundleOptions, BuildTarget, AssetBundleManifest> BundleBuilderForTests;
    internal static Func<float, string, bool> ProgressReporterForTests;

    /// <summary>Why the compressed sizes are missing when the creator pressed Cancel on "Measuring Base Stats".</summary>
    internal const string MeasurementCancelledReason = "Compressed mesh size measurement was cancelled.";

    /// <summary>
    /// Why a base stats backfill must send nothing, or null to send it. Cancel means cancel: the page keeps what it shows.
    /// A measurement that lost its compressed sizes does not replace stored figures that have them; a version without
    /// stats still gets the figures that could be measured.
    /// </summary>
    internal static string BackfillRefusal(CustomBaseStats computed, string omissionReason, CustomBaseStats stored)
    {
        const string kept = "Nothing was sent: the asset page keeps its current figures.";
        if (omissionReason == MeasurementCancelledReason) return "Measuring was cancelled. " + kept;
        bool lostDownload = computed?.delta?.downloadBytes == null && stored?.delta?.downloadBytes != null;
        if (lostDownload)
        {
            string why = string.IsNullOrWhiteSpace(omissionReason) ? "The compressed sizes could not be measured." : omissionReason;
            return why + " " + kept;
        }
        return null;
    }
    internal static Action<string> TempFolderCleanerForTests;

    /// <summary>
    /// Validates computed stats against server bounds so an upload is never rejected due to an out-of-range
    /// local measurement. Out-of-range download size omits only downloadBytes; out-of-range required counts
    /// or loaded mesh memory omit the entire comparison.
    /// </summary>
    internal static CustomBaseStats SanitizeForServerBounds(CustomBaseStats stats, ref string omissionReason)
    {
        if (stats?.original == null || stats.custom == null)
        {
            return null;
        }

        if (!RequiredWithinBounds(stats.original) || !RequiredWithinBounds(stats.custom))
        {
            omissionReason = "Base stats exceed server bounds and were omitted.";
            return null;
        }

        bool downloadOutOfRange =
            (stats.original.downloadBytes.HasValue && (stats.original.downloadBytes.Value < 0L || stats.original.downloadBytes.Value > MaxServerDownloadBytes)) ||
            (stats.custom.downloadBytes.HasValue && (stats.custom.downloadBytes.Value < 0L || stats.custom.downloadBytes.Value > MaxServerDownloadBytes));

        if (downloadOutOfRange)
        {
            var orig = CloneValues(stats.original);
            var cust = CloneValues(stats.custom);
            orig.downloadBytes = null;
            cust.downloadBytes = null;
            omissionReason = string.IsNullOrWhiteSpace(omissionReason)
                ? "Compressed base mesh size exceeds server bounds and was omitted."
                : omissionReason;
            return CustomBaseStats.FromComparison(orig, cust, stats.sourceVersionKey);
        }

        return CustomBaseStats.FromComparison(stats.original, stats.custom, stats.sourceVersionKey);
    }

    private static bool RequiredWithinBounds(CustomBaseStatValues values)
    {
        if (values == null) return false;
        return values.blendshapes >= 0 && values.blendshapes <= MaxServerBlendshapes &&
               values.polygons >= 0 && values.polygons <= MaxServerPolygons &&
               values.materials >= 0 && values.materials <= MaxServerMaterials &&
               values.ramBytes >= 0L && values.ramBytes <= MaxServerRamBytes;
    }

    /// <summary>
    /// Formats the publish preview shown beside the Publish button and in the confirmation dialog,
    /// explaining either the exact comparison that will be sent or why stats (or download size) are omitted.
    /// </summary>
    internal static string FormatPublishPreview(CustomBaseVersion version, out HelpBoxMessageType messageType)
    {
        if (version == null)
        {
            messageType = HelpBoxMessageType.Info;
            return null;
        }

        if (version.stats != null)
        {
            string summary = FormatCompactSummary(version.stats);
            if (!string.IsNullOrWhiteSpace(version.statsUnavailableReason))
            {
                messageType = HelpBoxMessageType.Warning;
                return $"Base stats to send: {summary}\nNote: {version.statsUnavailableReason}";
            }
            messageType = HelpBoxMessageType.Info;
            return $"Base stats to send: {summary}";
        }

        messageType = HelpBoxMessageType.Warning;
        string reason = !string.IsNullOrWhiteSpace(version.statsUnavailableReason)
            ? version.statsUnavailableReason
            : "Base stats could not be measured for this build.";
        return $"No base stats will be sent (publishing will proceed without them): {reason}";
    }

    /// <summary>
    /// Computes base-only stats for a freshly built version in <paramref name="stagingFolderUnityPath"/>
    /// and attaches <see cref="CustomBaseVersion.stats"/> or <see cref="CustomBaseVersion.statsUnavailableReason"/>.
    /// Never throws: measurement or cleanup failures omit stats while allowing build and publish to succeed.
    /// </summary>
    internal static void PopulateBuiltVersionStatsSafe(
        string stagingFolderUnityPath,
        CustomBaseVersion metadata,
        IList<FileManagerService.ModelFilePackageEntry> packageEntries)
    {
        if (metadata == null) return;
        metadata.stats = null;
        metadata.statsUnavailableReason = null;

        try
        {
            var stats = ComputeForBuiltVersion(stagingFolderUnityPath, metadata, packageEntries, out string omissionReason);
            stats = SanitizeForServerBounds(stats, ref omissionReason);
            metadata.stats = stats;
            if (stats == null)
            {
                metadata.statsUnavailableReason = !string.IsNullOrWhiteSpace(omissionReason)
                    ? omissionReason
                    : "Base stats could not be measured for this build.";
            }
            else if (!string.IsNullOrWhiteSpace(omissionReason))
            {
                metadata.statsUnavailableReason = omissionReason;
            }
        }
        catch (Exception ex)
        {
            metadata.stats = null;
            metadata.statsUnavailableReason = ex.Message;
            MCBLogger.LogWarning($"[MCB] Could not compute custom base stats for build v{metadata.version}: {ex.Message}");
        }
    }

    /// <summary>
    /// Computes base-only stats for a built staging folder through the same patch measurement path used by backfill.
    /// </summary>
    internal static CustomBaseStats ComputeForBuiltVersion(
        string stagingFolderUnityPath,
        CustomBaseVersion metadata,
        IList<FileManagerService.ModelFilePackageEntry> packageEntries,
        out string downloadOmissionReason)
    {
        var patches = BuildPatchesForStaging(stagingFolderUnityPath, metadata, packageEntries);
        return MeasurePatches(patches, metadata?.sourceVersionKey, out downloadOmissionReason);
    }

    /// <summary>
    /// Builds the exact list of delivered mesh patches in <paramref name="stagingFolderUnityPath"/>,
    /// mirroring <see cref="VersionActions.ResolveModelPatches"/> so publish and backfill measure identical inputs.
    /// </summary>
    internal static List<VersionActions.VersionModelPatch> BuildPatchesForStaging(
        string stagingFolderUnityPath,
        CustomBaseVersion metadata,
        IList<FileManagerService.ModelFilePackageEntry> packageEntries)
    {
        var result = new List<VersionActions.VersionModelPatch>();
        if (string.IsNullOrWhiteSpace(stagingFolderUnityPath) || metadata == null)
        {
            return result;
        }

        var entries = (packageEntries ?? Array.Empty<FileManagerService.ModelFilePackageEntry>())
            .Where(e => e != null)
            .ToList();
        var sources = (metadata.sourceFiles ?? Array.Empty<ModelFileData>())
            .Where(s => s != null)
            .ToList();

        foreach (var patchFile in metadata.versionFiles ?? Array.Empty<ModelFileData>())
        {
            if (patchFile == null || !string.Equals(patchFile.role, "PATCH", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            bool advanced = NativeMeshPayloadService.IsAdvancedMeshPatchTransform(patchFile.transform);
            if (!advanced && !ModelFileTransforms.IsFbxReplacementTransform(patchFile.transform))
            {
                // Skip non-mesh patches (such as DirectAsset avatar-only entries) to match ResolveModelPatches.
                continue;
            }

            bool isPlain = NativeMeshPayloadService.IsPlainPayloadTransform(patchFile.transform);
            string patchSourcePath = ReadMetadataString(patchFile.metadata, "sourcePath");
            string patchSourceHash = ReadMetadataString(patchFile.metadata, "sourceHash");

            ModelFileData sourceFile = ResolveSourceFileForBuiltPatch(sources, patchFile, patchSourcePath, patchSourceHash);
            var matchedEntry = ResolvePackageEntryForBuiltPatch(entries, sourceFile, patchSourcePath, patchSourceHash, patchFile);

            string targetFbxPath = matchedEntry != null && !string.IsNullOrWhiteSpace(matchedEntry.localTargetPath)
                ? MCBUtils.ToUnityPath(matchedEntry.localTargetPath)
                : StripOriginalBaseSuffix(matchedEntry?.sourceFbxPath ?? sourceFile?.path ?? patchSourcePath);
            string originalFbxPath = isPlain
                ? null
                : (matchedEntry != null && !string.IsNullOrWhiteSpace(matchedEntry.sourceFbxPath)
                    ? matchedEntry.sourceFbxPath
                    : ResolveExistingOriginalFilePath(targetFbxPath));
            string binFileName = string.IsNullOrWhiteSpace(patchFile.path) ? null : Path.GetFileName(patchFile.path);
            string binPath = string.IsNullOrWhiteSpace(binFileName)
                ? null
                : MCBUtils.CombineUnityPath(stagingFolderUnityPath, binFileName);

            result.Add(new VersionActions.VersionModelPatch
            {
                Patch = patchFile,
                Source = sourceFile,
                AdvancedMesh = advanced,
                Hdiff = ModelFileTransforms.IsHdiffFbxReplacementTransform(patchFile.transform),
                TargetFbxPath = targetFbxPath,
                BinPath = binPath,
                OriginalFbxPath = originalFbxPath
            });
        }

        return result;
    }

    private static string ReadMetadataString(Dictionary<string, object> metadata, string key)
    {
        if (metadata != null && metadata.TryGetValue(key, out object value))
        {
            return value?.ToString();
        }
        return null;
    }

    private static ModelFileData ResolveSourceFileForBuiltPatch(
        List<ModelFileData> sources,
        ModelFileData patchFile,
        string sourcePath,
        string sourceHash)
    {
        if (patchFile?.sourceModelFileId.HasValue == true && patchFile.sourceModelFileId.Value > 0)
        {
            var byId = sources.FirstOrDefault(s => s.id == patchFile.sourceModelFileId.Value);
            if (byId != null) return byId;
        }
        if (!string.IsNullOrWhiteSpace(sourcePath) && !string.IsNullOrWhiteSpace(sourceHash))
        {
            string normPath = MCBUtils.ToUnityPath(sourcePath);
            var exact = sources.FirstOrDefault(s =>
                string.Equals(MCBUtils.ToUnityPath(s.path), normPath, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(s.hash, sourceHash, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;
        }
        if (!string.IsNullOrWhiteSpace(sourcePath))
        {
            string normPath = MCBUtils.ToUnityPath(sourcePath);
            var byPath = sources.FirstOrDefault(s =>
                string.Equals(MCBUtils.ToUnityPath(s.path), normPath, StringComparison.OrdinalIgnoreCase));
            if (byPath != null) return byPath;
        }
        if (!string.IsNullOrWhiteSpace(sourceHash))
        {
            var byHash = sources.FirstOrDefault(s =>
                string.Equals(s.hash, sourceHash, StringComparison.OrdinalIgnoreCase));
            if (byHash != null) return byHash;
        }
        return sources.Count == 1 ? sources[0] : null;
    }

    private static FileManagerService.ModelFilePackageEntry ResolvePackageEntryForBuiltPatch(
        List<FileManagerService.ModelFilePackageEntry> entries,
        ModelFileData sourceFile,
        string sourcePath,
        string sourceHash,
        ModelFileData patchFile)
    {
        string patchName = string.IsNullOrWhiteSpace(patchFile?.path) ? null : Path.GetFileName(patchFile.path);
        if (!string.IsNullOrWhiteSpace(patchName))
        {
            var byPart = entries.FirstOrDefault(e =>
                string.Equals(Path.GetFileName(e.binUnityPath), patchName, StringComparison.OrdinalIgnoreCase) ||
                (e.payloadParts != null && e.payloadParts.Any(p =>
                    p?.variants != null && p.variants.Any(v =>
                        string.Equals(Path.GetFileName(v?.path), patchName, StringComparison.OrdinalIgnoreCase)))));
            if (byPart != null) return byPart;
        }

        string wantHash = !string.IsNullOrWhiteSpace(sourceFile?.hash) ? sourceFile.hash : sourceHash;
        string wantPath = MCBUtils.ToUnityPath(!string.IsNullOrWhiteSpace(sourceFile?.path) ? sourceFile.path : sourcePath);

        if (!string.IsNullOrWhiteSpace(wantPath) && !string.IsNullOrWhiteSpace(wantHash))
        {
            var exact = entries.FirstOrDefault(e =>
                string.Equals(e.sourceHash, wantHash, StringComparison.OrdinalIgnoreCase) &&
                (string.Equals(MCBUtils.ToUnityPath(e.localTargetPath), wantPath, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(StripOriginalBaseSuffix(e.sourceFbxPath), wantPath, StringComparison.OrdinalIgnoreCase)));
            if (exact != null) return exact;
        }
        if (!string.IsNullOrWhiteSpace(wantHash))
        {
            var byHash = entries.FirstOrDefault(e => string.Equals(e.sourceHash, wantHash, StringComparison.OrdinalIgnoreCase));
            if (byHash != null) return byHash;
        }
        if (!string.IsNullOrWhiteSpace(wantPath))
        {
            var byPath = entries.FirstOrDefault(e =>
                string.Equals(MCBUtils.ToUnityPath(e.localTargetPath), wantPath, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(StripOriginalBaseSuffix(e.sourceFbxPath), wantPath, StringComparison.OrdinalIgnoreCase));
            if (byPath != null) return byPath;
        }
        return entries.Count == 1 ? entries[0] : null;
    }

    private static string ResolveExistingOriginalFilePath(string targetFbxPath)
    {
        if (string.IsNullOrWhiteSpace(targetFbxPath)) return null;
        string fullTarget = Path.GetFullPath(targetFbxPath);
        string backup = FileManagerService.GetOriginalBasePath(fullTarget);
        if (File.Exists(backup)) return backup;
        return File.Exists(fullTarget) ? fullTarget : null;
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
        var customReadableFlags = new bool[customMeshes?.Count ?? 0];
        for (int i = 0; i < customReadableFlags.Length; i++) customReadableFlags[i] = assumeCustomReadable;
        MeasureMeshPairWithFlags(
            originalMeshes,
            customMeshes,
            stripNonDynamicCustomNormals,
            keepDynamicNormalShape,
            customReadableFlags,
            out originalStats,
            out customStats,
            out downloadOmissionReason);
    }

    internal static void MeasureMeshPairWithFlags(
        IReadOnlyList<Mesh> originalMeshes,
        IReadOnlyList<Mesh> customMeshes,
        bool stripNonDynamicCustomNormals,
        Func<string, bool> keepDynamicNormalShape,
        IReadOnlyList<bool> customAssumeReadablePerMesh,
        out CustomBaseStatValues originalStats,
        out CustomBaseStatValues customStats,
        out string downloadOmissionReason)
    {
        downloadOmissionReason = null;
        string tempReadableDir = null;
        var tempReadableModels = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);
        var preparedOrig = new List<Mesh>();
        var preparedCustom = new List<Mesh>();
        var origBytes = new List<MeshDataSize>();
        var customBytes = new List<MeshDataSize>();
        var ownedClones = new List<Mesh>();

        try
        {
            originalStats = MeasureCountsAndMemory(
                originalMeshes,
                stripNonDynamicNormals: false,
                keepDynamicNormalShape: null,
                assumeReadablePerMesh: null,
                defaultAssumeReadable: false,
                ref tempReadableDir,
                tempReadableModels,
                preparedOrig,
                ownedClones,
                origBytes);

            customStats = MeasureCountsAndMemory(
                customMeshes,
                stripNonDynamicNormals: stripNonDynamicCustomNormals,
                keepDynamicNormalShape: keepDynamicNormalShape,
                assumeReadablePerMesh: customAssumeReadablePerMesh,
                defaultAssumeReadable: false,
                ref tempReadableDir,
                tempReadableModels,
                preparedCustom,
                ownedClones,
                customBytes);

            if (TryMeasureMeshBundles(new IReadOnlyList<Mesh>[] { preparedOrig, preparedCustom }, out long[] bundleSizes, out string bundleError,
                    knownMeshSizes: new IReadOnlyList<MeshDataSize>[] { origBytes, customBytes }))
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
    /// Uses the exact same <see cref="MeasurePatches"/> path as version builds.
    /// </summary>
    public static CustomBaseStats ComputeForStoredVersion(VersionActions actions, CustomBaseVersion version)
    {
        return ComputeForStoredVersion(actions, version, out _);
    }

    public static CustomBaseStats ComputeForStoredVersion(
        VersionActions actions,
        CustomBaseVersion version,
        out string downloadOmissionReason)
    {
        if (actions == null) throw new ArgumentNullException(nameof(actions));
        if (version == null) throw new ArgumentNullException(nameof(version));

        var patches = actions.ResolveModelPatches(version);
        if (patches == null || patches.Count == 0)
        {
            throw new InvalidOperationException("This version does not contain mesh patches to measure.");
        }

        var measured = MeasurePatches(patches, version.sourceVersionKey, out downloadOmissionReason);
        return SanitizeForServerBounds(measured, ref downloadOmissionReason);
    }

    /// <summary>
    /// The original base as members install it, for its figures: mesh compression off and Read/Write on, as the custom side
    /// is measured (generated meshes are uncompressed and readable). A creator's local tweak of those two settings on their
    /// copy of the original would otherwise move the default base's figures and the delta (measured on Novabeast: High
    /// compression -41% compressed size, Read/Write off -32% mesh memory). The creator's own settings are not changed.
    /// </summary>
    internal static GameObject LoadOriginalModelForStats(string fbxUnityPath, out string temporaryFolder, Action<string> owns = null) =>
        FileManagerService.LoadOriginalModel(fbxUnityPath, out temporaryFolder, ShippedMeasurementSettings, owns);

    /// <summary>Deletes a temporary import of <see cref="LoadOriginalModelForStats"/>, and its parent folder once empty.</summary>
    internal static void ReleaseOriginalModelForStats(string temporaryFolder)
    {
        if (string.IsNullOrWhiteSpace(temporaryFolder)) return;
        SafeDeleteTemporaryImport(temporaryFolder);
        TryPruneEmptyAssetFolder(Path.GetDirectoryName(temporaryFolder)?.Replace('\\', '/'));
    }

    internal static string ShippedMeasurementSettings(string metaText)
    {
        metaText = System.Text.RegularExpressions.Regex.Replace(metaText, @"(?m)^(\s*meshCompression:\s*)[1-9]\b", "${1}0");
        return System.Text.RegularExpressions.Regex.Replace(metaText, @"(?m)^(\s*isReadable:\s*)0\b", "${1}1");
    }

    /// <summary>
    /// Single unified measurement function shared by both version publish and backfill.
    /// Pairs each delivered base renderer 1-to-1 with its verified original renderer (never double-counting
    /// split renderer patches and never falling back to unmatched renderers), materializes generated payload
    /// meshes identically to apply, and measures counts, loaded mesh memory, and compressed LZMA bundle sizes.
    /// </summary>
    internal static CustomBaseStats MeasurePatches(
        IReadOnlyList<VersionActions.VersionModelPatch> patches,
        string sourceVersionKey,
        out string downloadOmissionReason)
    {
        downloadOmissionReason = null;
        if (patches == null || patches.Count == 0)
        {
            throw new InvalidOperationException("This version does not contain mesh patches to measure.");
        }

        var loadedOrigModels = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);
        // Every file this measurement writes, listed on disk before it is written: removed at the end, and at the next editor
        // start when Unity died meanwhile (the import helpers are shared, so only these exact paths).
        var owned = new StatsTemporaryFiles(MeasuringRecordFolder);
        var tempGeneratedMeshes = new List<Mesh>();

        var originalMeshes = new List<Mesh>();
        var customMeshes = new List<Mesh>();
        var customAssumeReadable = new List<bool>();
        var claimedOriginalRenderers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // What is prepared (imports, generated meshes, their scans) can take Unity down too: recorded like the bundling, so
        // a measurement that stopped Unity there is not tried again.
        string preparation = PreparationFingerprint(patches, sourceVersionKey);
        if (StoppedUnityBefore(preparation))
        {
            throw new InvalidOperationException("Base figures could not be measured for this version: preparing its meshes stopped Unity the last " +
                "time, so MCB does not try again. The version goes on without base figures.");
        }

        try
        {
            WriteMeasuringRecord(preparation);
            foreach (var patch in patches)
            {
                if (patch?.Patch == null)
                {
                    throw new InvalidDataException("Version contains an invalid mesh patch entry.");
                }

                string origUnityPath = !string.IsNullOrWhiteSpace(patch.TargetFbxPath)
                    ? MCBUtils.ToUnityPath(patch.TargetFbxPath)
                    : StripOriginalBaseSuffix(patch.OriginalFbxPath);
                if (string.IsNullOrWhiteSpace(origUnityPath))
                {
                    throw new FileNotFoundException($"Original base model path is missing for patch '{patch.Patch.path}'.");
                }

                bool isPlain = NativeMeshPayloadService.IsPlainPayloadTransform(patch.Patch.transform);
                string verifiedKeyPath = VerifyOriginalFileForPatch(patch, origUnityPath, isPlain);

                if (!loadedOrigModels.TryGetValue(origUnityPath, out var origModel))
                {
                    origModel = LoadOriginalModelForStats(origUnityPath, out _, owned.Folder);
                    if (origModel == null)
                    {
                        throw new FileNotFoundException($"Original base model '{origUnityPath}' could not be loaded.");
                    }
                    loadedOrigModels[origUnityPath] = origModel;
                }

                if (string.IsNullOrWhiteSpace(patch.BinPath) || !File.Exists(Path.GetFullPath(patch.BinPath)))
                {
                    throw new FileNotFoundException($"Patch file '{patch.Patch.path}' is not downloaded. Download the version first, then try again.");
                }

                if (patch.AdvancedMesh)
                {
                    string keyPath = isPlain ? null : verifiedKeyPath;
                    var prepared = NativeMeshPayloadService.ReadPayloadForPreview(patch.Patch, patch.BinPath, keyPath);
                    if (prepared?.renderers == null || prepared.renderers.Count == 0)
                    {
                        throw new InvalidDataException($"Advanced mesh payload '{patch.Patch.path}' contains no renderers.");
                    }
                    if (!isPlain &&
                        !string.IsNullOrWhiteSpace(prepared.sourceFbxHash) &&
                        !string.IsNullOrWhiteSpace(patch.Source?.hash) &&
                        !string.Equals(prepared.sourceFbxHash, patch.Source.hash, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException($"Payload '{patch.Patch.path}' does not match the original base model hash.");
                    }

                    foreach (var delivered in prepared.renderers)
                    {
                        if (delivered?.mesh == null)
                        {
                            throw new InvalidDataException($"Advanced mesh payload '{patch.Patch.path}' contains an empty renderer mesh.");
                        }

                        var binding = ResolveBindingForDeliveredRenderer(patch.Source, delivered);
                        var origSmr = NativeMeshPayloadService.ResolveCustomRenderer(origModel.transform, binding);
                        if (origSmr == null || origSmr.sharedMesh == null)
                        {
                            throw new InvalidDataException($"Could not find original renderer '{DescribeBinding(binding)}' on '{origUnityPath}'.");
                        }

                        string claimKey = $"{origUnityPath}|{origSmr.GetInstanceID()}";
                        if (!claimedOriginalRenderers.Add(claimKey))
                        {
                            throw new InvalidDataException($"Original renderer '{origSmr.name}' on '{origUnityPath}' was matched more than once across delivered patches.");
                        }

                        Mesh generatedMesh = NativeMeshPayloadService.CreateMeshFromPreparedData(delivered.mesh);
                        tempGeneratedMeshes.Add(generatedMesh);

                        originalMeshes.Add(origSmr.sharedMesh);
                        customMeshes.Add(generatedMesh);
                        customAssumeReadable.Add(true);
                    }
                }
                else
                {
                    byte[] decodedBytes = VersionFbxExport.Decode(patch);
                    string tempFbxFile = Path.Combine(Path.GetTempPath(), $"mcb_stats_{Guid.NewGuid():N}.fbx");
                    owned.File(tempFbxFile);
                    File.WriteAllBytes(tempFbxFile, decodedBytes);

                    var customModel = NativeMeshPayloadService.ImportExternalFbxForPayload(tempFbxFile, out _, owned.Import);
                    if (customModel == null)
                    {
                        throw new InvalidDataException($"Decoded FBX for '{origUnityPath}' could not be imported.");
                    }

                    var smrPaths = patch.Source?.smrPaths;
                    var origSide = ResolveStrictModelRenderers(origModel, smrPaths, "original");
                    var customSide = ResolveStrictModelRenderers(customModel, smrPaths, "custom");
                    if (smrPaths != null && smrPaths.Any(e => e != null) && origSide.Count != customSide.Count)
                    {
                        throw new InvalidDataException($"Renderer bindings did not resolve to the same number of meshes on '{origUnityPath}'.");
                    }

                    foreach (var origSmr in origSide)
                    {
                        string claimKey = $"{origUnityPath}|{origSmr.GetInstanceID()}";
                        if (!claimedOriginalRenderers.Add(claimKey))
                        {
                            throw new InvalidDataException($"Original renderer '{origSmr.name}' on '{origUnityPath}' was matched more than once.");
                        }
                        originalMeshes.Add(origSmr.sharedMesh);
                    }
                    foreach (var customSmr in customSide)
                    {
                        customMeshes.Add(customSmr.sharedMesh);
                        customAssumeReadable.Add(false);
                    }
                }
            }

            if (originalMeshes.Count == 0 || customMeshes.Count == 0)
            {
                throw new InvalidOperationException("No measurable base meshes were found for this version.");
            }

            MeasureMeshPairWithFlags(
                originalMeshes,
                customMeshes,
                stripNonDynamicCustomNormals: false,
                keepDynamicNormalShape: null,
                customAssumeReadable,
                out var origStats,
                out var customStats,
                out downloadOmissionReason);

            return CustomBaseStats.FromComparison(origStats, customStats, sourceVersionKey);
        }
        finally
        {
            for (int i = 0; i < tempGeneratedMeshes.Count; i++)
            {
                if (tempGeneratedMeshes[i] != null) UnityEngine.Object.DestroyImmediate(tempGeneratedMeshes[i]);
            }
            owned.Release();
            ClearMeasuringRecord();
        }
    }

    /// <summary>
    /// What a measurement's preparation works from: the version, and each patch with its file's size and time. The same
    /// input gives the same fingerprint at every try, before anything is imported.
    /// </summary>
    internal static string PreparationFingerprint(IReadOnlyList<VersionActions.VersionModelPatch> patches, string sourceVersionKey)
    {
        var parts = new List<string> { "prepare", sourceVersionKey ?? "" };
        foreach (var patch in patches ?? Array.Empty<VersionActions.VersionModelPatch>())
        {
            string bin = patch?.BinPath;
            var info = !string.IsNullOrWhiteSpace(bin) ? new FileInfo(Path.GetFullPath(bin)) : null;
            parts.Add((patch?.Patch?.path ?? "") + ":" + (info != null && info.Exists ? info.Length + ":" + info.LastWriteTimeUtc.Ticks : "-"));
        }
        return string.Join("|", parts);
    }

    private static string VerifyOriginalFileForPatch(
        VersionActions.VersionModelPatch patch,
        string origUnityPath,
        bool isPlain)
    {
        if (isPlain)
        {
            string plainPath = ResolveExistingOriginalFilePath(origUnityPath);
            if (string.IsNullOrWhiteSpace(plainPath))
            {
                throw new FileNotFoundException($"Original base model '{origUnityPath}' was not found.");
            }
            return plainPath;
        }

        string keyPath = !string.IsNullOrWhiteSpace(patch.OriginalFbxPath)
            ? Path.GetFullPath(patch.OriginalFbxPath)
            : ResolveExistingOriginalFilePath(origUnityPath);
        if (string.IsNullOrWhiteSpace(keyPath) || !File.Exists(keyPath))
        {
            throw new FileNotFoundException($"Original base model '{origUnityPath}' was not found.");
        }

        string expectedHash = patch.Source?.hash;
        if (string.IsNullOrWhiteSpace(expectedHash))
        {
            expectedHash = ReadMetadataString(patch.Patch?.metadata, "sourceHash");
        }
        if (string.IsNullOrWhiteSpace(expectedHash))
        {
            throw new InvalidDataException($"Original base hash metadata is missing for '{origUnityPath}'.");
        }

        string actualHash = ContentHash.Proof(keyPath);
        if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Original base model '{origUnityPath}' does not match this version's original file hash.");
        }

        return keyPath;
    }

    private static ModelFileSmrPathData ResolveBindingForDeliveredRenderer(
        ModelFileData source,
        NativeMeshPayloadService.PreparedPayloadRendererData delivered)
    {
        var smrPaths = source?.smrPaths;
        if (smrPaths != null && smrPaths.Count > 0)
        {
            if (!string.IsNullOrWhiteSpace(delivered.avatarPath))
            {
                var byAvatar = smrPaths.FirstOrDefault(s => s != null && string.Equals(s.avatarPath, delivered.avatarPath, StringComparison.Ordinal));
                if (byAvatar != null) return byAvatar;
            }
            if (!string.IsNullOrWhiteSpace(delivered.fbxMeshPath))
            {
                var byFbx = smrPaths.FirstOrDefault(s => s != null && string.Equals(s.fbxMeshPath, delivered.fbxMeshPath, StringComparison.Ordinal));
                if (byFbx != null) return byFbx;
            }
            if (!string.IsNullOrWhiteSpace(delivered.meshName))
            {
                var byMesh = smrPaths.FirstOrDefault(s => s != null && string.Equals(s.meshName, delivered.meshName, StringComparison.Ordinal));
                if (byMesh != null) return byMesh;
            }
            if (!string.IsNullOrWhiteSpace(delivered.rendererName))
            {
                var byRenderer = smrPaths.FirstOrDefault(s => s != null && string.Equals(s.rendererName, delivered.rendererName, StringComparison.Ordinal));
                if (byRenderer != null) return byRenderer;
            }
        }

        return new ModelFileSmrPathData
        {
            avatarPath = delivered.avatarPath,
            fbxMeshPath = delivered.fbxMeshPath,
            meshName = delivered.meshName,
            rendererName = delivered.rendererName
        };
    }

    internal static List<SkinnedMeshRenderer> ResolveStrictModelRenderers(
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

        var renderers = new List<SkinnedMeshRenderer>();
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
                    renderers.Add(smr);
                }
            }
            return renderers;
        }

        foreach (var smr in modelRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr == null || smr.sharedMesh == null) continue;
            if (seenRenderers.Add(smr.GetInstanceID()))
            {
                renderers.Add(smr);
            }
        }

        if (renderers.Count == 0)
        {
            throw new InvalidDataException($"No skinned base meshes were found on the {sideLabel} model.");
        }

        return renderers;
    }

    internal static List<Mesh> ResolveStrictModelMeshes(
        GameObject modelRoot,
        IEnumerable<ModelFileSmrPathData> smrPaths,
        string sideLabel)
    {
        return ResolveStrictModelRenderers(modelRoot, smrPaths, sideLabel)
            .Select(smr => smr.sharedMesh)
            .ToList();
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
        var preparedBytes = new List<MeshDataSize>();
        var ownedClones = new List<Mesh>();

        try
        {
            var result = MeasureCountsAndMemory(
                list,
                stripNonDynamicNormals,
                keepDynamicNormalShape,
                assumeReadablePerMesh: null,
                defaultAssumeReadable: assumeReadable,
                ref tempReadableDir,
                tempReadableModels,
                preparedMeshes,
                ownedClones,
                preparedBytes);

            if (TryMeasureMeshBundles(new IReadOnlyList<Mesh>[] { preparedMeshes }, out long[] sizes, out string bundleError,
                    knownMeshSizes: new IReadOnlyList<MeshDataSize>[] { preparedBytes }))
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
        IReadOnlyList<bool> assumeReadablePerMesh,
        bool defaultAssumeReadable,
        ref string tempReadableDir,
        Dictionary<string, GameObject> tempReadableModels,
        List<Mesh> preparedMeshesForBundle,
        List<Mesh> ownedClones,
        List<MeshDataSize> preparedMeshSizes = null)
    {
        var result = new CustomBaseStatValues();
        long ramBytes = 0L;

        int meshCount = meshes?.Count ?? 0;
        for (int index = 0; index < meshCount; index++)
        {
            var rawMesh = meshes[index];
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
            bool assumeReadable = assumeReadablePerMesh != null && index < assumeReadablePerMesh.Count
                ? assumeReadablePerMesh[index]
                : defaultAssumeReadable;
            bool runtimeReadable = assumeReadable || originallyReadable;
            ramBytes += vertexBytes * (runtimeReadable ? 2L : 1L) + shapeRawBytes;

            var whole = stripNonDynamicNormals && mesh.blendShapeCount > 0
                ? new MeshDataSize(vertexBytes, MeasureBlendShapeMemory(mesh, false, null))
                : new MeshDataSize(vertexBytes, shapeRawBytes);
            if (stripNonDynamicNormals && mesh.blendShapeCount > 0 && whole.Written(WritesText) <= MeasurableMeshLimit)
            {
                var strippedClone = CloneMeshWithStrippedNormals(mesh, keepDynamicNormalShape);
                ownedClones.Add(strippedClone);
                preparedMeshesForBundle.Add(strippedClone);
                preparedMeshSizes?.Add(new MeshDataSize(vertexBytes, shapeRawBytes));
            }
            else
            {
                // Too large to copy: kept as it is, and the size check before bundling leaves the download size out.
                preparedMeshesForBundle.Add(mesh);
                preparedMeshSizes?.Add(whole);
            }
        }

        result.ramBytes = Math.Max(0L, ramBytes);
        return result;
    }

    private static Mesh CloneMeshWithStrippedNormals(Mesh source, Func<string, bool> keepDynamicNormalShape)
    {
        var clone = UnityEngine.Object.Instantiate(source);
        clone.hideFlags = HideFlags.None;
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
    /// Meshes too large for Unity to copy and write safely, or meshes whose measurement stopped Unity before, are not
    /// measured: it returns false with the reason, and the caller sends the download size as missing.
    /// <paramref name="knownMeshSizes"/> gives each mesh's data size when the caller has measured it already.
    /// </summary>
    internal static bool TryMeasureMeshBundles(
        IReadOnlyList<IReadOnlyList<Mesh>> groups,
        out long[] bundleSizes,
        out string failureReason,
        bool showProgress = true,
        IReadOnlyList<IReadOnlyList<MeshDataSize>> knownMeshSizes = null)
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

        // Before anything is copied or written: a mesh Unity cannot copy or write would crash the editor, not throw.
        string fingerprint;
        try
        {
            failureReason = OverMeasurableLimit(groups, knownMeshSizes, out fingerprint);
            if (failureReason == null && StoppedUnityBefore(fingerprint))
            {
                failureReason = DownloadNotMeasured +
                    "measuring it stopped Unity the last time these meshes were measured, so MCB does not try again. " + OtherFiguresSent;
            }
        }
        catch (Exception ex)
        {
            fingerprint = null;
            failureReason = $"Compressed mesh size could not be measured: {ex.Message}";
        }
        if (failureReason != null)
        {
            MCBLogger.LogWarning($"[MCB] {failureReason}");
            return false;
        }

        string tempRootUnityPath = MCBUtils.CombineUnityPath(MCBUtils.ASSETS_BASE_FOLDER, "generated", "statsBundleTemp");
        string generatedUnityPath = MCBUtils.CombineUnityPath(MCBUtils.ASSETS_BASE_FOLDER, "generated");
        string mcbRootUnityPath = MCBUtils.ToUnityPath(MCBUtils.ASSETS_BASE_FOLDER);
        bool hadMcbRoot = Directory.Exists(Path.GetFullPath(mcbRootUnityPath));
        bool hadGenerated = Directory.Exists(Path.GetFullPath(generatedUnityPath));
        bool hadTempRoot = Directory.Exists(Path.GetFullPath(tempRootUnityPath));

        // A fixed staging path and fixed asset names: identical meshes give identical bundles on publish and backfill.
        string tempAssetDir = MCBUtils.CombineUnityPath(tempRootUnityPath, "work");
        string bundleOutDir = Path.Combine(Path.GetTempPath(), "mcb_stats_bundle_" + Guid.NewGuid().ToString("N"));
        var unpersistedClones = new List<Mesh>();

        try
        {
            if (ReportBundleProgress(showProgress, 0.10f, "Preparing temporary base meshes for size measurement..."))
            {
                failureReason = MeasurementCancelledReason;
                return false;
            }

            if (Directory.Exists(Path.GetFullPath(tempAssetDir)))
            {
                SafeDeleteTemporaryImport(tempAssetDir);
            }
            EnsureUnityAssetFolder(tempAssetDir);
            Directory.CreateDirectory(bundleOutDir);
            WriteMeasuringRecord(fingerprint);

            var builds = new List<AssetBundleBuild>();
            var buildGroupIndices = new List<int>();

            // Only these meshes are written and imported (CreateAsset): never a project refresh, which could import the
            // creator's other pending files or reload scripts mid-build, and never SaveAssets, which would write their
            // unsaved assets. They are written in the project's own format: a binary file imported into a Force Text
            // project is rewritten as text on import anyway.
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
                    clone.hideFlags = HideFlags.None;
                    clone.name = string.IsNullOrEmpty(sourceMesh.name) ? $"Mesh_{g}_{m}" : sourceMesh.name;
                    unpersistedClones.Add(clone);

                    string assetPath = MCBUtils.CombineUnityPath(tempAssetDir, $"g{g}_m{m}.asset");
                    AssetDatabase.CreateAsset(clone, assetPath);
                    unpersistedClones.Remove(clone);
                    assetNames.Add(assetPath);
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

            if (ReportBundleProgress(showProgress, 0.45f, "Building temporary mesh-only AssetBundles (LZMA)..."))
            {
                failureReason = MeasurementCancelledReason;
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
                failureReason = MeasurementCancelledReason;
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
            for (int i = 0; i < unpersistedClones.Count; i++)
            {
                if (unpersistedClones[i] != null && !EditorUtility.IsPersistent(unpersistedClones[i]))
                {
                    UnityEngine.Object.DestroyImmediate(unpersistedClones[i]);
                }
            }
            if (showProgress && ProgressReporterForTests == null)
            {
                try { EditorUtility.ClearProgressBar(); } catch { }
            }
            SafeDeleteTemporaryImport(tempAssetDir);
            ClearMeasuringRecord();
            if (!hadTempRoot) TryPruneEmptyAssetFolder(tempRootUnityPath);
            if (!hadGenerated) TryPruneEmptyAssetFolder(generatedUnityPath);
            if (!hadMcbRoot) TryPruneEmptyAssetFolder(mcbRootUnityPath);
            SafeDeleteFilesystemDirectory(bundleOutDir);
        }
    }

    private const string InterruptedCleanupKey = "MCB.BaseStats.InterruptedCleanupDone";

    // A measurement cut short by an editor crash leaves its temporary meshes and readable model copies in the project.
    [InitializeOnLoadMethod]
    private static void ScheduleInterruptedMeasurementCleanup()
    {
        if (SessionState.GetBool(InterruptedCleanupKey, false)) return;
        SessionState.SetBool(InterruptedCleanupKey, true);
        EditorApplication.delayCall += CleanUpInterruptedMeasurements;
    }

    /// <summary>
    /// Removes what an interrupted measurement left: the folders that measuring creates and deletes itself, and the model
    /// copies and decoded FBX files it listed before writing them (<see cref="StatsTemporaryFiles"/>).
    /// </summary>
    internal static void CleanUpInterruptedMeasurements()
    {
        RememberInterruptedMeasurement();
        StatsTemporaryFiles.Recover(MeasuringRecordFolder);
        foreach (string name in new[] { "statsBundleTemp", "statsTemp" })
        {
            string folder = MCBUtils.CombineUnityPath(MCBUtils.ASSETS_BASE_FOLDER, "generated", name);
            string full = Path.GetFullPath(folder);
            if (Directory.Exists(full) || File.Exists(full + ".meta"))
            {
                SafeDeleteTemporaryImport(folder);
                if (File.Exists(full + ".meta")) File.Delete(full + ".meta");
            }
        }
        CleanUpStaleStatsBundleFolders(Path.GetTempPath(), DateTime.UtcNow);
    }

    /// <summary>
    /// Removes the system temp folders ("mcb_stats_bundle_*") that killed measurements left. A folder written in the last
    /// 12 hours may belong to another editor measuring right now, so it stays.
    /// </summary>
    internal static void CleanUpStaleStatsBundleFolders(string tempRoot, DateTime nowUtc)
    {
        try
        {
            if (string.IsNullOrEmpty(tempRoot) || !Directory.Exists(tempRoot)) return;
            foreach (string dir in Directory.GetDirectories(tempRoot, "mcb_stats_bundle_*"))
            {
                if (nowUtc - Directory.GetLastWriteTimeUtc(dir) < TimeSpan.FromHours(12)) continue;
                SafeDeleteFilesystemDirectory(dir);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal const string DownloadNotMeasured = "The download size could not be measured for this version: ";
    internal const string OtherFiguresSent = "The other figures are sent, and the asset page shows no download size.";

    private static long MeasurableMeshLimit => MaxMeasurableMeshBytesForTests ?? MaxMeasurableMeshBytes;
    private static long MeasurableTotalLimit => MaxMeasurableTotalBytesForTests ?? MaxMeasurableTotalBytes;

    /// <summary>A mesh's data as Unity holds it: vertex streams, indices and bind poses; and blendshape deltas.</summary>
    internal readonly struct MeshDataSize
    {
        public readonly long Vertex;
        public readonly long Shapes;
        public MeshDataSize(long vertex, long shapes) { Vertex = vertex; Shapes = shapes; }
        public long Data => Vertex + Shapes;
        /// <summary>The asset file it makes, at most: as text, vertex data is written in hex and each blendshape vertex in words.</summary>
        public long Written(bool text) => text ? Vertex * 2L + Shapes / 40L * TextBytesPerShapeVertex + 65536L : Data + 65536L;
    }

    /// <summary>Temporary meshes are written as text unless the project forces binary (Mixed keeps new text-mode files possible).</summary>
    internal static bool WritesText => EditorSettings.serializationMode != SerializationMode.ForceBinary;

    /// <summary>The asset file a temporary copy of <paramref name="mesh"/> makes, at most, in this project.</summary>
    internal static long WrittenBytesEstimate(Mesh mesh) => SizeOf(mesh).Written(WritesText);

    internal static long MeshDataBytes(Mesh mesh) => SizeOf(mesh).Data;

    private static MeshDataSize SizeOf(Mesh mesh)
    {
        if (mesh == null) return default;
        long shapes;
        if (mesh.blendShapeCount == 0) shapes = 0L;
        else if (mesh.isReadable) shapes = MeasureBlendShapeMemory(mesh, false, null);
        else
        {
            // Unreadable: the most it can hold (every vertex in every frame).
            long frames = 0L;
            for (int i = 0; i < mesh.blendShapeCount; i++) frames += mesh.GetBlendShapeFrameCount(i);
            shapes = frames * ((long)mesh.vertexCount * 40L + 64L);
        }
        return new MeshDataSize(VertexBytes(mesh), shapes);
    }

    /// <summary>
    /// Why the meshes are too large to measure safely, or null. Also gives the meshes' fingerprint, which names what an
    /// interrupted measurement was measuring.
    /// </summary>
    internal static string OverMeasurableLimit(
        IReadOnlyList<IReadOnlyList<Mesh>> groups,
        IReadOnlyList<IReadOnlyList<MeshDataSize>> knownMeshSizes,
        out string fingerprint)
    {
        var parts = new List<string>();
        long total = 0L;
        Mesh largest = null;
        long largestBytes = -1L;
        bool text = WritesText;
        for (int g = 0; g < (groups?.Count ?? 0); g++)
        {
            var group = groups[g];
            if (group == null) continue;
            var known = knownMeshSizes != null && g < knownMeshSizes.Count ? knownMeshSizes[g] : null;
            for (int m = 0; m < group.Count; m++)
            {
                var mesh = group[m];
                if (mesh == null) continue;
                var size = known != null && known.Count == group.Count ? known[m] : SizeOf(mesh);
                long bytes = size.Written(text);
                total += size.Data;
                if (bytes > largestBytes) { largestBytes = bytes; largest = mesh; }
                parts.Add($"{g}:{mesh.name}:{mesh.vertexCount}:{mesh.blendShapeCount}:{size.Data}");
            }
        }
        fingerprint = string.Join("|", parts);

        if (largest != null && largestBytes > MeasurableMeshLimit)
        {
            return DownloadNotMeasured +
                $"the mesh '{ShownName(largest)}' ({largest.vertexCount:N0} vertices, {largest.blendShapeCount:N0} blendshapes) would make a " +
                $"{FormatMegabytes(largestBytes)} temporary file, more than the {FormatMegabytes(MeasurableMeshLimit)} Unity can write without risking a crash. " +
                OtherFiguresSent;
        }
        if (total > MeasurableTotalLimit)
        {
            return DownloadNotMeasured +
                $"the base meshes hold {FormatMegabytes(total)} of mesh data together, more than the {FormatMegabytes(MeasurableTotalLimit)} " +
                "MCB can measure without risking a Unity crash. " + OtherFiguresSent;
        }
        return null;
    }

    // A version's generated mesh is named "<renderer>_raw:<hash>": the creator knows it by the renderer's name.
    internal static string ShownName(Mesh mesh)
    {
        string name = mesh?.name ?? "";
        int colon = name.IndexOf(':');
        if (colon > 0) name = name.Substring(0, colon);
        if (name.EndsWith("_raw", StringComparison.Ordinal) && name.Length > 4) name = name.Substring(0, name.Length - 4);
        return name;
    }

    private static string FormatMegabytes(long bytes) =>
        (bytes / (1024d * 1024d)).ToString("N0", CultureInfo.InvariantCulture) + " MB";

    private static string MeasuringRecordFolder =>
        MeasuringRecordFolderForTests ?? Path.Combine(Path.GetFullPath("Library"), "MCB");
    private static string MeasuringRecordPath => Path.Combine(MeasuringRecordFolder, "BaseStatsMeasuring.txt");
    private static string StoppedUnityRecordPath => Path.Combine(MeasuringRecordFolder, "BaseStatsStoppedUnity.txt");

    // Written just before the meshes are copied and bundled, removed when that ends in any way Unity survives. Found at
    // the next editor start, it means Unity died while measuring: those meshes are then never measured again.
    private static void WriteMeasuringRecord(string fingerprint)
    {
        if (string.IsNullOrEmpty(fingerprint)) return;
        try
        {
            Directory.CreateDirectory(MeasuringRecordFolder);
            File.WriteAllText(MeasuringRecordPath, fingerprint);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void ClearMeasuringRecord()
    {
        try { if (File.Exists(MeasuringRecordPath)) File.Delete(MeasuringRecordPath); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static bool StoppedUnityBefore(string fingerprint)
    {
        if (string.IsNullOrEmpty(fingerprint)) return false;
        try
        {
            return File.Exists(StoppedUnityRecordPath) &&
                File.ReadAllLines(StoppedUnityRecordPath).Any(line => string.Equals(line, fingerprint, StringComparison.Ordinal));
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal static void RememberInterruptedMeasurement()
    {
        try
        {
            if (!File.Exists(MeasuringRecordPath)) return;
            string fingerprint = File.ReadAllText(MeasuringRecordPath).Trim();
            if (fingerprint.Length > 0 && !StoppedUnityBefore(fingerprint))
            {
                File.AppendAllText(StoppedUnityRecordPath, fingerprint + "\n");
            }
            File.Delete(MeasuringRecordPath);
            MCBLogger.LogWarning("[MCB] Unity stopped while MCB was measuring the download size of a custom base. " +
                "Those meshes will not be measured again: their builds go on without a download size.");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void EnsureUnityAssetFolder(string unityFolderPath)
    {
        string normalized = MCBUtils.ToUnityPath(unityFolderPath).TrimEnd('/');
        if (string.IsNullOrWhiteSpace(normalized) || AssetDatabase.IsValidFolder(normalized)) return;

        string[] parts = normalized.Split('/');
        string current = parts[0];
        for (int i = 1; i < parts.Length; i++)
        {
            string next = current + "/" + parts[i];
            if (!AssetDatabase.IsValidFolder(next))
            {
                AssetDatabase.CreateFolder(current, parts[i]);
            }
            current = next;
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
/// <summary>
/// The files one base measurement writes outside its own temporary folders: copies of the original model
/// (generated/originalBaseImports), decoded FBX files in the system's temp folder and their imports
/// (advancedMeshBuildTemp/externalFbxImports). Each is listed in Library/MCB/BaseStatsFiles.txt before it is written, so
/// that the measurement removes exactly those when it ends, and the next editor start removes them when Unity died
/// meanwhile. The helpers that write them are shared with installs: nothing else in their folders is touched.
/// </summary>
internal sealed class StatsTemporaryFiles
{
    private const string FolderKind = "folder", ImportKind = "import", FileKind = "file";
    private readonly string ledger;
    private readonly List<(string kind, string path)> entries = new List<(string, string)>();

    internal StatsTemporaryFiles(string recordFolder) { ledger = LedgerPath(recordFolder); }

    private static string LedgerPath(string recordFolder) => Path.Combine(recordFolder, "BaseStatsFiles.txt");

    /// <summary>A temporary import folder in the project (a model copy), before it is created.</summary>
    internal void Folder(string unityPath) => Own(FolderKind, unityPath);
    /// <summary>A temporary imported model in the project, before it is written.</summary>
    internal void Import(string unityPath) => Own(ImportKind, unityPath);
    /// <summary>A file outside the project (the system's temp folder), before it is written.</summary>
    internal void File(string fullPath) => Own(FileKind, fullPath);

    private void Own(string kind, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        entries.Add((kind, path));
        // Listed before the first byte is written: a crash right after leaves nothing unlisted.
        Directory.CreateDirectory(Path.GetDirectoryName(ledger));
        System.IO.File.AppendAllText(ledger, kind + "|" + path + "\n");
    }

    /// <summary>Removes every file listed by this measurement, then the list.</summary>
    internal void Release()
    {
        foreach (var (kind, path) in entries.AsEnumerable().Reverse()) Remove(kind, path);
        entries.Clear();
        try { if (System.IO.File.Exists(ledger)) System.IO.File.Delete(ledger); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>At an editor start: removes what a measurement Unity died in had listed. Returns how many it removed.</summary>
    internal static int Recover(string recordFolder)
    {
        string ledger = LedgerPath(recordFolder);
        int removed = 0;
        try
        {
            if (!System.IO.File.Exists(ledger)) return 0;
            foreach (string line in System.IO.File.ReadAllLines(ledger).Reverse())
            {
                int bar = line.IndexOf('|');
                if (bar <= 0) continue;
                Remove(line.Substring(0, bar), line.Substring(bar + 1));
                removed++;
            }
            System.IO.File.Delete(ledger);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return removed;
    }

    private static void Remove(string kind, string path)
    {
        try
        {
            switch (kind)
            {
                case FolderKind: CustomBaseStatsService.ReleaseOriginalModelForStats(path); break;
                case ImportKind: NativeMeshPayloadService.DeleteTemporaryImportedFbx(path); break;
                case FileKind: if (System.IO.File.Exists(path)) System.IO.File.Delete(path); break;
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            MCBLogger.LogWarning($"[MCB] Could not remove the temporary file '{path}' of a base measurement: {ex.Message}");
        }
    }
}
#endif
