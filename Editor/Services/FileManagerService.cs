#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using UnityEditor;
using UnityEngine;
using CompressionLevel = System.IO.Compression.CompressionLevel;

public class FileManagerService
{
    public static void SetCreatorSourceFiles(MyCustomBase target, IList<GameObject> sourceFiles)
    {
        if (target == null) throw new ArgumentNullException(nameof(target));
        if (sourceFiles == null) throw new ArgumentNullException(nameof(sourceFiles));
        // The same files again (looked up at every selection): no Undo step and no edit of the avatar, which would tell
        // every tool that it changed.
        if (target.baseFbxFiles.SequenceEqual(sourceFiles) && target.modelFileBuildEntries.Count == sourceFiles.Count &&
            target.modelFileBuildEntries.All(entry => entry != null)) return;
        var previous = new Dictionary<GameObject, CreatorModelFileBuildEntry>();
        for (int i = 0; i < target.baseFbxFiles.Count; i++)
        {
            var source = target.baseFbxFiles[i];
            if (source != null && i < target.modelFileBuildEntries.Count)
                previous[source] = target.modelFileBuildEntries[i];
        }
        Undo.RecordObject(target, "Update creator source files");
        target.baseFbxFiles = sourceFiles.ToList();
        target.modelFileBuildEntries = sourceFiles.Select(source =>
            source != null && previous.TryGetValue(source, out var entry) && entry != null
                ? entry : new CreatorModelFileBuildEntry()).ToList();
        EditorUtility.SetDirty(target);
    }

    public const string OriginalBaseSuffix = ".originalbase";
    public const string OriginalSuffix = OriginalBaseSuffix;
    public const string PreMcbBackupPrefix = ".backup";

    public class ModelFilePackageEntry
    {
        public string sourceFbxPath;
        public string referenceSourcePath;
        public string localTargetPath;
        public AvatarPathOverrideEntry pathOverride;
        public GameObject customFbx;
        public string externalCustomFbxPath;
        public Avatar customBaseAvatar;
        public bool useAdvancedMeshReplacement;
        public bool useHdiffFbxDelta;
        public bool usedHdiffFbxDelta;
        public List<ModelFileSmrPathData> smrPaths;
        public string binUnityPath;
        public string avatarUnityPath;
        public string sourceHash;
        public string binHash;
        public string avatarHash;
        public string outputHash;
        public string patchTransform;
        public string payloadCompression;
        public List<MCBPayloadVariant> payloadVariants;
        public List<NativeMeshPayloadService.NativeMeshPayloadBuildResult> payloadParts;
        public int advancedRendererCount;
        // False writes a plain payload shared by every original (unprotected versions).
        public bool encryptPayload = true;
        // Original bone names the payload binds to, and each payload renderer's material slot names.
        public List<string> skeletonBones;
        public List<RendererSlotNames> rendererSlots;
        public HdiffService.BuildInfo hdiffBuildInfo;
        public string hdiffFallbackReason;
        // Base-only stats captured during version packaging (never from scene avatar accessories/textures).
        internal CustomBaseStatValues originalBaseStats;
        internal CustomBaseStatValues customBaseStats;
    }

    /// <summary>
    /// Copies <paramref name="sourcePath"/> to a temporary file next to <paramref name="destinationPath"/>, checks its hash,
    /// then moves it into place: a crash, a full disk or a changing source never leaves a truncated key or model behind.
    /// Without <paramref name="replaceExisting"/>, an existing destination makes the move throw an <see cref="IOException"/>.
    /// </summary>
    /// <param name="operation">Records the destination's hash: its bytes are the verified staged copy.</param>
    internal static void WriteVerifiedCopy(string sourcePath, string destinationPath, string expectedHash, bool replaceExisting,
        ContentHash.Operation operation = null)
    {
        if (string.IsNullOrWhiteSpace(expectedHash)) throw new ArgumentNullException(nameof(expectedHash));
        // Ends in "~": Unity never imports it, even when a refresh runs during the copy.
        string pendingPath = Orbiters.Toolkit.Storage.SafePaths.Sibling(destinationPath, "pending") + "~";
        try
        {
            File.Copy(sourcePath, pendingPath, false);
            // Read back, never from the cache: this checks the bytes that reached the disk.
            if (!string.Equals(MCBHashing.HashFile(pendingPath), expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"The staged copy of {Path.GetFileName(destinationPath)} failed hash verification.");
            }

            if (replaceExisting && File.Exists(destinationPath)) File.Replace(pendingPath, destinationPath, null);
            else File.Move(pendingPath, destinationPath);
            ContentHash.Remember(destinationPath, expectedHash);
            operation?.Record(destinationPath, expectedHash);
        }
        finally
        {
            if (File.Exists(pendingPath)) File.Delete(pendingPath);
        }
    }

    public void CreateBackup(string fbxPath, ContentHash.Operation operation = null)
    {
        if (string.IsNullOrEmpty(fbxPath) || !File.Exists(fbxPath)) return;
        string backupPath = GetOriginalBasePath(fbxPath);
        if (File.Exists(backupPath)) return;
        using var owned = ContentHash.Operation.Join(operation, out var op);
        string hash = ContentHash.Proof(fbxPath, op);
        WriteVerifiedCopy(fbxPath, backupPath, hash, replaceExisting: false, op);
        OriginalBaseLedger.SetOriginal(fbxPath, hash);
    }

    /// <summary>
    /// The hashes of a model and of its original-base backup (null without one), on worker threads, shown in MCB's
    /// progress bars while they are read.
    /// </summary>
    public static async System.Threading.Tasks.Task<(string currentHash, string originalHash)> HashModelAndBackupAsync(string fbxPath)
    {
        if (string.IsNullOrEmpty(fbxPath) || !File.Exists(fbxPath)) return (null, null);
        string originalPath = GetOriginalBasePath(fbxPath);
        var current = ContentHash.GetAsync(fbxPath, showProgress: true);
        var original = File.Exists(originalPath) ? ContentHash.GetAsync(originalPath, showProgress: true) : null;
        return (await current, original != null ? await original : null);
    }

    public bool BackupExists(string fbxPath)
    {
        return !string.IsNullOrEmpty(fbxPath) && File.Exists(GetOriginalBasePath(fbxPath));
    }

    public bool FbxMatchesBackupAtPath(string unityFbxPath) => FbxMatchesBackupAtPath(unityFbxPath, null);

    public bool FbxMatchesBackupAtPath(string unityFbxPath, ContentHash.Operation operation)
    {
        if (string.IsNullOrEmpty(unityFbxPath))
        {
            return false;
        }

        string unityPath = MCBUtils.ToUnityPath(unityFbxPath);
        string fullFbxPath = Path.GetFullPath(unityPath);
        string fullBackupPath = GetOriginalBasePath(fullFbxPath);
        return File.Exists(fullFbxPath) &&
               File.Exists(fullBackupPath) &&
               ContentHash.SameContent(fullFbxPath, fullBackupPath, operation);
    }

    public bool ReplaceFbxWithCustomCopy(string targetFbxPath, string customFbxPath, ContentHash.Operation operation = null)
    {
        using var owned = ContentHash.Operation.Join(operation, out var op);

        if (string.IsNullOrWhiteSpace(targetFbxPath)) throw new ArgumentNullException(nameof(targetFbxPath));
        if (string.IsNullOrWhiteSpace(customFbxPath)) throw new ArgumentNullException(nameof(customFbxPath));

        string targetUnityPath = MCBUtils.ToUnityPath(targetFbxPath);
        string customUnityPath = MCBUtils.ToUnityPath(customFbxPath);
        string targetFullPath = Path.GetFullPath(targetUnityPath);
        string customFullPath = Path.GetFullPath(customUnityPath);

        if (!File.Exists(targetFullPath))
            throw new FileNotFoundException("Target FBX file was not found.", targetFullPath);
        if (!File.Exists(customFullPath))
            throw new FileNotFoundException("Custom FBX file was not found.", customFullPath);

        if (string.Equals(targetFullPath, customFullPath, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string backupPath = GetOriginalBasePath(targetFullPath);
        if (!File.Exists(backupPath))
        {
            CreateBackup(targetFullPath, op);
            MCBLogger.Log($"[FileManager] Created original FBX backup: {backupPath}");
        }

        string customHash = ContentHash.Proof(customFullPath, op);
        // Every content MCB puts over the original is recorded, so a later base re-import can be told apart from it.
        OriginalBaseLedger.AddWritten(targetFullPath, customHash);
        if (ContentHash.SameContent(targetFullPath, customFullPath, op))
        {
            return false;
        }

        WriteVerifiedCopy(customFullPath, targetFullPath, customHash, replaceExisting: true, op);
        return true;
    }

    /// <summary>
    /// Records content MCB wrote over <paramref name="fbxPath"/> by other means than <see cref="ReplaceFbxWithCustomCopy"/>,
    /// so <see cref="RefreshStaleOriginalBackup"/> never mistakes it for a re-imported original.
    /// </summary>
    public void RecordWrittenFbx(string fbxPath, ContentHash.Operation operation = null)
    {
        string hash = ContentHash.Proof(fbxPath, operation);
        if (hash != null) OriginalBaseLedger.AddWritten(fbxPath, hash);
    }

    public void RestoreBackup(string fbxPath)
    {
        string backupPath = GetOriginalBasePath(fbxPath);
        if (!File.Exists(backupPath)) return;
        using var op = new ContentHash.Operation();
        string backupHash = VerifyBackup(fbxPath, backupPath, null, op);
        WriteVerifiedCopy(backupPath, fbxPath, backupHash, replaceExisting: true, op);
    }

    // Force-restore a specific FBX regardless of current selection/state.
    // The .originalbase file is the immutable default-base source and must remain in place.
    // A backup whose content changed since it was made (or differs from expectedOriginalHash) is refused, never restored.
    public void ForceRestoreBackupAtPath(string unityFbxPath, string expectedOriginalHash = null, ContentHash.Operation operation = null)
    {
        using var owned = ContentHash.Operation.Join(operation, out var op);

        if (string.IsNullOrEmpty(unityFbxPath)) throw new ArgumentNullException(nameof(unityFbxPath));
        string unityPath = MCBUtils.ToUnityPath(unityFbxPath);
        string fullFbxPath = Path.GetFullPath(unityPath);
        string fullBackupPath = GetOriginalBasePath(fullFbxPath);

        if (!File.Exists(fullBackupPath))
        {
            throw new FileNotFoundException($"Backup FBX not found: {fullBackupPath}");
        }

        string backupHash = VerifyBackup(fullFbxPath, fullBackupPath, expectedOriginalHash, op);
        if (FbxMatchesBackupAtPath(unityPath, op))
        {
            MCBLogger.Log($"[FileManager] Skipped original FBX restore; target already matches backup: {unityPath}");
            return;
        }

        WriteVerifiedCopy(fullBackupPath, fullFbxPath, backupHash, replaceExisting: true, op);
        MCBLogger.Log($"[FileManager] Restored original FBX backup and reimporting: {unityPath}");

        // Force Unity to reimport the restored FBX (this file only: a refresh would rescan the project for every model).
        AssetDatabase.ImportAsset(unityPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
    }

    // The backup's hash, after checking it against the expected original, else against the hash recorded when it was made.
    private static string VerifyBackup(string fbxPath, string backupPath, string expectedOriginalHash, ContentHash.Operation op)
    {
        string backupHash = ContentHash.Proof(backupPath, op);
        if (string.IsNullOrEmpty(backupHash) || new FileInfo(backupPath).Length == 0)
        {
            throw new InvalidDataException($"The original FBX backup is empty or unreadable: {backupPath}");
        }

        string expected = !string.IsNullOrWhiteSpace(expectedOriginalHash)
            ? expectedOriginalHash.Trim()
            : OriginalBaseLedger.GetOriginal(fbxPath);
        if (expected == null)
        {
            // Made before backups were recorded: its current content is the reference from now on.
            RecordOriginal(fbxPath, backupHash, op);
        }
        else if (!string.Equals(expected, backupHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"The original FBX backup {Path.GetFileName(backupPath)} is damaged or was replaced (expected {expected}, found {backupHash}). " +
                "Re-import the avatar's original base package before resetting.");
        }

        return backupHash;
    }

    public enum OriginalBackupState
    {
        /// <summary>No <c>.originalbase</c>: the FBX itself is the original.</summary>
        NoBackup,
        /// <summary>The FBX holds the backed-up original.</summary>
        MatchesBackup,
        /// <summary>The FBX holds content MCB wrote, or a known version output: the backup stays the original.</summary>
        AppliedVersion,
        /// <summary>The FBX held a newly imported original: the backup now holds it, the old one was kept aside.</summary>
        Refreshed,
        /// <summary>
        /// The FBX holds content MCB cannot attribute, and the backup was made before MCB recorded its writes. Nothing was
        /// changed: ask before restoring the backup over it.
        /// </summary>
        Unknown
    }

    /// <summary>
    /// Checks the <c>.originalbase</c> of <paramref name="unityFbxPath"/> before it is used (reset, XOR key, version
    /// switch). When the base package was re-imported or updated while a version was applied, the FBX holds a new original
    /// and the backup an old one: restoring would put the old base back, and keys would decrypt nothing. The FBX is such a
    /// fresh original when it is one of <paramref name="knownVersions"/>' originals, or when it is neither the backup, nor
    /// a version output, nor anything MCB wrote over it since the backup was made. The backup is then replaced (atomically,
    /// verified) and the old one kept as <c>*.fbx.originalbase.backup&lt;date&gt;</c>.
    /// </summary>
    public OriginalBackupState RefreshStaleOriginalBackup(string unityFbxPath, IEnumerable<CustomBaseVersion> knownVersions,
        IEnumerable<string> knownOutputHashes = null, ContentHash.Operation operation = null)
    {
        if (string.IsNullOrWhiteSpace(unityFbxPath)) throw new ArgumentNullException(nameof(unityFbxPath));
        string fullFbxPath = Path.GetFullPath(MCBUtils.ToUnityPath(unityFbxPath));
        string fullBackupPath = GetOriginalBasePath(fullFbxPath);
        if (!File.Exists(fullBackupPath) || !File.Exists(fullFbxPath)) return OriginalBackupState.NoBackup;

        using var owned = ContentHash.Operation.Join(operation, out var op);
        string currentHash = ContentHash.Proof(fullFbxPath, op);
        string backupHash = ContentHash.Proof(fullBackupPath, op);
        if (string.Equals(currentHash, backupHash, StringComparison.OrdinalIgnoreCase)) return OriginalBackupState.MatchesBackup;

        var versions = (knownVersions ?? Enumerable.Empty<CustomBaseVersion>()).Where(version => version != null).ToList();
        bool knownOriginal = CollectOriginalHashes(versions).Contains(currentHash);
        if (!knownOriginal)
        {
            var outputs = new HashSet<string>(CollectFbxOutputHashes(versions), StringComparer.OrdinalIgnoreCase);
            if (knownOutputHashes != null) outputs.UnionWith(knownOutputHashes.Where(hash => !string.IsNullOrWhiteSpace(hash)));
            if (outputs.Contains(currentHash) || OriginalBaseLedger.WasWritten(fullFbxPath, currentHash)) return OriginalBackupState.AppliedVersion;
            if (!OriginalBaseLedger.HasRecord(fullFbxPath)) return OriginalBackupState.Unknown;
        }

        string keptToken = CreatePreMcbBackup(fullBackupPath);
        WriteVerifiedCopy(fullFbxPath, fullBackupPath, currentHash, replaceExisting: true, op);
        OriginalBaseLedger.ResetOriginal(fullFbxPath, currentHash);
        MCBLogger.LogWarning(
            $"[FileManager] {Path.GetFileName(fullFbxPath)} holds a newly imported original base: its original-base backup now holds it. " +
            $"The previous backup was kept as {Path.GetFileName(GetPreMcbBackupPath(fullBackupPath, keptToken))}.");
        return OriginalBackupState.Refreshed;
    }

    /// <summary>The hashes of the FBX files the given versions write (FBX replacements), against any supported original.</summary>
    public static IEnumerable<string> CollectFbxOutputHashes(IEnumerable<CustomBaseVersion> versions) =>
        (versions ?? Enumerable.Empty<CustomBaseVersion>())
        .Where(version => version != null)
        .SelectMany(version => (version.versionFiles ?? Array.Empty<ModelFileData>())
            .Concat((version.originalBaseVersions ?? Array.Empty<OriginalBaseVersionData>())
                .SelectMany(original => original?.versionFiles ?? Array.Empty<ModelFileData>())))
        .Where(file => file != null && ModelFileTransforms.IsFbxReplacementTransform(file.transform) && !string.IsNullOrWhiteSpace(file.outputHash))
        .Select(file => file.outputHash.Trim().ToLowerInvariant());

    private static HashSet<string> CollectOriginalHashes(IEnumerable<CustomBaseVersion> versions) =>
        new HashSet<string>(versions
            .SelectMany(version => (version.sourceFiles ?? Array.Empty<ModelFileData>())
                .Concat((version.originalBaseVersions ?? Array.Empty<OriginalBaseVersionData>())
                    .SelectMany(original => original?.sourceFiles ?? Array.Empty<ModelFileData>())))
            .Where(file => file != null && !string.IsNullOrWhiteSpace(file.hash))
            .Select(file => file.hash.Trim()), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Per-project record (Library/MCB) of each FBX's original-base hash and of the contents MCB wrote over the FBX since,
    /// so a damaged backup and a re-imported original can be recognised.
    /// </summary>
    private static class OriginalBaseLedger
    {
        private const int MaxWrittenPerFbx = 64;
        private static readonly object Gate = new object();
        private static string LedgerPath => Path.GetFullPath(Path.Combine("Library", "MCB", "original-base-ledger.json"));

        private sealed class Entry
        {
            public string original;
            public List<string> written = new List<string>();
        }

        public static bool HasRecord(string fbxPath)
        {
            lock (Gate) return Load().ContainsKey(Key(fbxPath));
        }

        public static string GetOriginal(string fbxPath)
        {
            lock (Gate) return Load().TryGetValue(Key(fbxPath), out var entry) ? entry.original : null;
        }

        public static bool WasWritten(string fbxPath, string hash)
        {
            lock (Gate)
                return hash != null && Load().TryGetValue(Key(fbxPath), out var entry) &&
                       entry.written.Contains(hash, StringComparer.OrdinalIgnoreCase);
        }

        public static void SetOriginal(string fbxPath, string hash) => Update(fbxPath, entry => entry.original = hash);

        // A new original invalidates everything written over the old one.
        public static void ResetOriginal(string fbxPath, string hash) => Update(fbxPath, entry =>
        {
            entry.original = hash;
            entry.written.Clear();
        });

        public static void AddWritten(string fbxPath, string hash) => Update(fbxPath, entry =>
        {
            if (hash == null || entry.written.Contains(hash, StringComparer.OrdinalIgnoreCase)) return;
            entry.written.Add(hash);
            if (entry.written.Count > MaxWrittenPerFbx) entry.written.RemoveAt(0);
        });

        private static void Update(string fbxPath, Action<Entry> change)
        {
            if (string.IsNullOrWhiteSpace(fbxPath)) return;
            try
            {
                lock (Gate)
                {
                    var entries = Load();
                    string key = Key(fbxPath);
                    if (!entries.TryGetValue(key, out var entry) || entry == null) entries[key] = entry = new Entry();
                    if (entry.written == null) entry.written = new List<string>();
                    change(entry);
                    Save(entries);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                MCBLogger.LogWarning($"[FileManager] Could not update the original-base ledger: {ex.Message}");
            }
        }

        // Project-relative, so the record survives moving the project; no Unity API, so any thread may ask.
        private static string Key(string fbxPath)
        {
            string full = Path.GetFullPath(fbxPath).Replace('\\', '/');
            string root = Path.GetFullPath(".").Replace('\\', '/').TrimEnd('/') + "/";
            return (full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full.Substring(root.Length) : full).ToLowerInvariant();
        }

        private static Dictionary<string, Entry> Load()
        {
            try
            {
                if (File.Exists(LedgerPath))
                {
                    var entries = JsonConvert.DeserializeObject<Dictionary<string, Entry>>(File.ReadAllText(LedgerPath));
                    if (entries != null) return new Dictionary<string, Entry>(entries, StringComparer.Ordinal);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException)
            {
                MCBLogger.LogWarning($"[FileManager] Ignoring an unreadable original-base ledger: {ex.Message}");
            }
            return new Dictionary<string, Entry>(StringComparer.Ordinal);
        }

        private static void Save(Dictionary<string, Entry> entries)
        {
            // Models (and their backups) that no longer exist, such as health-check scratch files, are forgotten.
            foreach (string key in entries.Keys.Where(key => !File.Exists(key) && !File.Exists(key + OriginalBaseSuffix)).ToList())
                entries.Remove(key);
            Directory.CreateDirectory(Path.GetDirectoryName(LedgerPath));
            string temporary = LedgerPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, JsonConvert.SerializeObject(entries, Formatting.Indented));
                if (File.Exists(LedgerPath)) File.Replace(temporary, LedgerPath, null);
                else File.Move(temporary, LedgerPath);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }

    public static string GetOriginalBasePath(string fbxPath)
    {
        if (string.IsNullOrEmpty(fbxPath)) return fbxPath;
        return fbxPath.EndsWith(OriginalBaseSuffix, StringComparison.OrdinalIgnoreCase)
            ? fbxPath
            : fbxPath + OriginalBaseSuffix;
    }

    public static string CreatePreMcbBackupToken(DateTime? timestampOverride = null)
    {
        DateTime timestamp = (timestampOverride ?? DateTime.Now).ToLocalTime();
        return timestamp.ToString("ddMMMyyyy-HHmmss", CultureInfo.InvariantCulture).ToLowerInvariant();
    }

    public static string GetPreMcbBackupPath(string fbxPath, string token)
    {
        if (string.IsNullOrWhiteSpace(fbxPath) || !IsSafeBackupToken(token)) return null;
        return fbxPath + PreMcbBackupPrefix + token;
    }

    public string CreatePreMcbBackup(string fbxPath, string preferredToken = null)
    {
        if (string.IsNullOrWhiteSpace(fbxPath) || !File.Exists(fbxPath)) return null;

        string tokenBase = string.IsNullOrWhiteSpace(preferredToken)
            ? CreatePreMcbBackupToken()
            : preferredToken.Trim();
        if (!IsSafeBackupToken(tokenBase))
        {
            throw new ArgumentException("Pre-MCB backup token contains unsupported characters.", nameof(preferredToken));
        }
        string token = tokenBase;
        string backupPath = GetPreMcbBackupPath(fbxPath, token);
        int attempt = 1;
        while (File.Exists(backupPath))
        {
            token = $"{tokenBase}-{attempt++}";
            backupPath = GetPreMcbBackupPath(fbxPath, token);
        }

        File.Copy(fbxPath, backupPath);
        return token;
    }

    public bool EnsureOriginalBaseKey(string targetUnityPath, string sourceFilePath, string expectedHash, ContentHash.Operation operation = null)
    {
        using var owned = ContentHash.Operation.Join(operation, out var op);

        if (!MCBUtils.TryResolveProjectAssetPath(targetUnityPath, out _, out string targetFullPath))
        {
            throw new ArgumentException($"Target FBX path is outside the Unity project: {targetUnityPath}", nameof(targetUnityPath));
        }
        if (!File.Exists(targetFullPath))
        {
            throw new FileNotFoundException("Target FBX file was not found.", targetFullPath);
        }

        string sourceFullPath = Path.GetFullPath(sourceFilePath ?? string.Empty);
        if (!File.Exists(sourceFullPath))
        {
            throw new FileNotFoundException("Original/default source FBX was not found.", sourceFullPath);
        }

        string normalizedExpectedHash = expectedHash?.Trim().ToLowerInvariant();
        string sourceHash = ContentHash.Proof(sourceFullPath, op);
        if (string.IsNullOrWhiteSpace(normalizedExpectedHash) ||
            normalizedExpectedHash.Length != 64 ||
            !normalizedExpectedHash.All(Uri.IsHexDigit) ||
            !string.Equals(sourceHash, normalizedExpectedHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The selected original/default FBX changed after it was mapped.");
        }

        string originalBaseFullPath = GetOriginalBasePath(targetFullPath);
        if (File.Exists(originalBaseFullPath))
        {
            string existingHash = ContentHash.Proof(originalBaseFullPath, op);
            if (!string.Equals(existingHash, normalizedExpectedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Existing original-base key has a different hash and was not overwritten: {GetOriginalBasePath(targetUnityPath)}");
            }
            RecordOriginal(targetFullPath, normalizedExpectedHash, op);
            return false;
        }

        bool created = true;
        try
        {
            WriteVerifiedCopy(sourceFullPath, originalBaseFullPath, normalizedExpectedHash, replaceExisting: false, op);
        }
        catch (IOException) when (File.Exists(originalBaseFullPath))
        {
            string existingHash = ContentHash.Proof(originalBaseFullPath, op);
            if (!string.Equals(existingHash, normalizedExpectedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Original-base key was created concurrently with different content: {GetOriginalBasePath(targetUnityPath)}");
            }
            created = false;
        }
        RecordOriginal(targetFullPath, normalizedExpectedHash, op);
        return created;
    }

    // Records an original whose backup already existed or was mapped from elsewhere. A different model in the FBX was put
    // there by MCB before its writes were recorded (or declared not original by the mapping): it is a version, not a base.
    private static void RecordOriginal(string fbxPath, string originalHash, ContentHash.Operation op)
    {
        OriginalBaseLedger.SetOriginal(fbxPath, originalHash);
        string currentHash = ContentHash.Proof(fbxPath, op);
        if (currentHash != null && !string.Equals(currentHash, originalHash, StringComparison.OrdinalIgnoreCase))
            OriginalBaseLedger.AddWritten(fbxPath, currentHash);
    }

    public void RestorePreMcbBackup(string targetUnityPath, string token)
    {
        if (!MCBUtils.TryResolveProjectAssetPath(targetUnityPath, out string normalizedTargetPath, out string targetFullPath))
        {
            throw new ArgumentException($"Target FBX path is outside the Unity project: {targetUnityPath}", nameof(targetUnityPath));
        }

        string backupFullPath = GetPreMcbBackupPath(targetFullPath, token);
        if (!File.Exists(backupFullPath))
        {
            throw new FileNotFoundException("Pre-MCB backup was not found.", backupFullPath);
        }

        File.Copy(backupFullPath, targetFullPath, true);
        AssetDatabase.ImportAsset(normalizedTargetPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
    }

    private static bool IsSafeBackupToken(string token)
    {
        return !string.IsNullOrWhiteSpace(token) &&
               token.All(character => char.IsLetterOrDigit(character) || character == '-');
    }
    
    /// <summary><paramref name="data"/> XORed with <paramref name="key"/> (the original model) repeated; as long as the data.</summary>
    public byte[] XorTransform(byte[] key, byte[] data)
    {
        return MCBXor.Transform(key, data);
    }

    public void UnzipAndMove(string zipPath, string extractPath, string finalDestinationPath, Action<string> validateExtracted = null,
        VersionArchiveBudget budget = null)
    {
        // Both disk and RAM downloads use the same validated, transactional extraction path.
        using (var stream = File.OpenRead(zipPath))
            ExtractVersionArchive(stream, finalDestinationPath, null, validateExtracted, budget);
    }

    /// <returns>
    /// The captured entries' bytes. An entry that does not fit <see cref="VersionArchiveBudget.MaxCapturedBytes"/> is only
    /// written to disk, where callers read it instead.
    /// </returns>
    public Dictionary<string, byte[]> UnzipAndMoveFromMemory(
        byte[] zipBytes,
        string finalDestinationPath,
        ISet<string> captureRelativePaths = null, Action<string> validateExtracted = null, VersionArchiveBudget budget = null)
    {
        if (zipBytes == null || zipBytes.Length == 0)
        {
            throw new InvalidDataException("Version ZIP data is empty.");
        }

        using (var stream = new MemoryStream(zipBytes, false))
            return ExtractVersionArchive(stream, finalDestinationPath, captureRelativePaths, validateExtracted, budget);
    }

    // Validated, transactional extraction is Orbiters Toolkit's (SafeArchive), shared with My Avatar's gallery.
    private Dictionary<string, byte[]> ExtractVersionArchive(Stream zipStream, string finalDestinationPath,
        ISet<string> captureRelativePaths, Action<string> validateExtracted, VersionArchiveBudget budget) =>
        Orbiters.Toolkit.Editor.Storage.SafeArchive.Extract(zipStream, finalDestinationPath, captureRelativePaths, validateExtracted,
            budget ?? new VersionArchiveBudget());


    /// <summary>The armature debug prefab Advanced mode places on the avatar.</summary>
    public const string DebugPrefabPath = MCBUtils.PACKAGE_BASE_FOLDER + "/debug/debug.prefab";

    /// <summary>
    /// Removes the objects MCB installed under the avatar: instances of a version's logic prefab and of the armature debug
    /// prefab. Other objects stay whatever their name ("debug" from another tool, a creator's own "mcb logic"), and so does
    /// the avatar root.
    /// </summary>
    public void RemoveExistingLogic(Transform root)
    {
        if (root == null) return;
        foreach (var go in InstalledObjects(root)) Undo.DestroyObjectImmediate(go);
    }

    /// <summary>The objects under <paramref name="root"/> (never the root itself) that <see cref="IsInstalledObject"/> owns.</summary>
    public static List<GameObject> InstalledObjects(Transform root)
    {
        if (root == null) return new List<GameObject>();
        return root.GetComponentsInChildren<Transform>(true)
            .Where(t => t != null && t != root && IsInstalledObject(t))
            .Select(t => t.gameObject)
            .Distinct()
            .ToList();
    }

    /// <summary>
    /// True for the root of a prefab instance MCB installed: a version's logic prefab (named "mcb logic", its prefab in
    /// MCB's own folder, or missing since that version folder went away) or the armature debug prefab.
    /// </summary>
    public static bool IsInstalledObject(Transform t)
    {
        // The nearest root: the logic is a nested instance when the avatar itself is a prefab instance.
        if (t == null || PrefabUtility.GetNearestPrefabInstanceRoot(t.gameObject) != t.gameObject) return false;
        return IsInstalledSource(t.name, PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(t.gameObject),
            PrefabUtility.IsPrefabAssetMissing(t.gameObject));
    }

    internal static bool IsInstalledSource(string name, string prefabPath, bool prefabMissing)
    {
        string path = MCBUtils.ToUnityPath(prefabPath ?? string.Empty);
        if (string.Equals(path, DebugPrefabPath, StringComparison.OrdinalIgnoreCase)) return true;
        if (!string.Equals(name, MCBLogicPrefabService.LogicRootName, StringComparison.OrdinalIgnoreCase)) return false;
        return prefabMissing || path.StartsWith(MCBUtils.ASSETS_BASE_FOLDER + "/", StringComparison.OrdinalIgnoreCase);
    }

    public void ApplyAvatarToModel(Transform root, GameObject fbx, string avatarPath)
    {
        if (fbx == null || string.IsNullOrEmpty(avatarPath)) return;

        string unityAvatarPath = MCBUtils.ToUnityPath(avatarPath);
        string absoluteAvatarPath = Path.GetFullPath(unityAvatarPath);
        if (!File.Exists(absoluteAvatarPath)) return;

        Avatar avatar = AssetDatabase.LoadAssetAtPath<Avatar>(unityAvatarPath);
        if (avatar == null)
        {
            MCBLogger.LogWarning($"[FileManager] Could not load Avatar at '{unityAvatarPath}'.");
            return;
        }

        AvatarDefinitionGenerationService.ApplyAvatarToFbxAndAnimator(fbx, avatar, root);
    }

    // Imports may compile scripts and span editor frames. Complete them before a version-switch Undo scope starts.
    public IEnumerator PrepareLogicPrefabCoroutine(string packagePath)
    {
        if (string.IsNullOrEmpty(packagePath)) yield break;
        string absolutePackagePath = Path.GetFullPath(MCBUtils.ToUnityPath(packagePath));
        string importPackagePath = File.Exists(absolutePackagePath) ? PrepareLogicPackageImport(absolutePackagePath) : null;
        if (importPackagePath == null) yield break;
        try
        {
            var import = Orbiters.Toolkit.Editor.UnityPackageImport.ImportAsync(importPackagePath);
            while (!import.IsCompleted) yield return null;
            import.GetAwaiter().GetResult();
            while (MCBWork.EditorBusy) yield return null;
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        }
        finally
        {
            if (!string.Equals(importPackagePath, absolutePackagePath, StringComparison.OrdinalIgnoreCase) && File.Exists(importPackagePath))
                File.Delete(importPackagePath);
        }
    }

    public IEnumerator InstantiateLogicPrefabCoroutine(string packagePath, Transform parent)
    {
        var prepare = PrepareLogicPrefabCoroutine(packagePath);
        while (prepare.MoveNext()) yield return prepare.Current;
        InstantiatePreparedLogicPrefab(packagePath, parent);
    }

    /// <summary>The logic prefab of a version whose package <see cref="PrepareLogicPrefabCoroutine"/> imported; null without one.</summary>
    internal static GameObject PreparedLogicPrefab(string packagePath)
    {
        if (string.IsNullOrEmpty(packagePath)) return null;
        string prefabPath = MCBUtils.GetLogicPrefabPath(MCBUtils.ToUnityPath(Path.GetDirectoryName(MCBUtils.ToUnityPath(packagePath))));
        return string.IsNullOrEmpty(prefabPath) ? null : AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
    }

    public void InstantiatePreparedLogicPrefab(string packagePath, Transform parent)
    {
        if (string.IsNullOrEmpty(packagePath) || parent == null) return;
        string versionDataFolderUnity = MCBUtils.ToUnityPath(Path.GetDirectoryName(MCBUtils.ToUnityPath(packagePath)));
        string prefabPath = MCBUtils.GetLogicPrefabPath(versionDataFolderUnity);
        if (string.IsNullOrEmpty(prefabPath))
        {
            MCBLogger.LogWarning($"[FileManager] No logic prefab found in '{versionDataFolderUnity}'.");
            return;
        }

        string absolutePrefabPath = Path.GetFullPath(prefabPath);

        if (!File.Exists(absolutePrefabPath))
        {
            MCBLogger.LogWarning($"[FileManager] Expected prefab not found at '{absolutePrefabPath}'.");
            return;
        }

        GameObject logicPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
        if (logicPrefab == null)
        {
            MCBLogger.Log($"[FileManager] Importing logic prefab at {prefabPath}");
            AssetDatabase.ImportAsset(prefabPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            logicPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            MCBLogger.Log("[FileManager] Logic prefab import completed.");
        }

        if (logicPrefab != null)
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(logicPrefab, parent);
            instance.name = "mcb logic";
            Undo.RegisterCreatedObjectUndo(instance, "Install MCB Logic");
        }
        else
        {
            MCBLogger.LogWarning($"[FileManager] Could not load prefab at '{prefabPath}'.");
        }
    }

    /// <summary>
    /// Logic packages are exported with every prefab dependency, including copies of installed package files (VRCFury,
    /// VRChat SDK). Only the creator's assets under Assets/ are imported, so an old copy never overwrites a project package.
    /// </summary>
    internal static bool IsLogicPackageImportPath(string path) =>
        Orbiters.Toolkit.Editor.UnityPackageIndex.IsProjectPath(path) && path.StartsWith("Assets/", StringComparison.Ordinal);

    /// <summary>
    /// The package to import for a version's logic prefab: null when the project already has every creator asset it
    /// carries, a filtered temporary copy when it also carries entries outside Assets/.
    /// </summary>
    internal static string PrepareLogicPackageImport(string packagePath, IEnumerable<string> shippedPackages = null)
    {
        var index = Orbiters.Toolkit.Editor.UnityPackageIndex.Read(packagePath,
            maxExpandedBytes: VersionArchiveBudget.DefaultMaxTotalBytes, maxEntries: VersionArchiveBudget.DefaultMaxEntries);
        var wanted = LogicPackageImportEntries(packagePath, index, shippedPackages);
        if (wanted.Count == 0) return null;
        if (wanted.Count == index.Entries.Count) return packagePath;

        string filtered = Path.Combine(Path.GetTempPath(), "mcb-logic-" + Guid.NewGuid().ToString("N") + ".unitypackage");
        try
        {
            CopyUnityPackageEntries(packagePath, filtered, new HashSet<string>(wanted.Select(entry => entry.Guid), StringComparer.OrdinalIgnoreCase));
            return filtered;
        }
        catch
        {
            if (File.Exists(filtered)) File.Delete(filtered);
            throw;
        }
    }

    /// <summary>
    /// The entries of a logic package MCB imports: the creator's assets under Assets/ that the project does not have yet, and
    /// those the project has with different content when its copy is one MCB installed and nobody changed since.
    /// </summary>
    /// <remarks>
    /// Such dependencies live outside the version folder and can be shared with other versions and assets, or edited by the
    /// user. A project file equal to this package's copy is skipped. A different one is only replaced when it is byte for byte
    /// the copy a stored version shipped for that GUID (<paramref name="shippedPackages"/>, by default every logic package
    /// under <see cref="MCBUtils.ASSET_VERSIONS_FOLDER"/>): that is the version's update, not the user's work. Anything else
    /// (edited, or installed by other means) is kept and reported.
    /// </remarks>
    internal static List<Orbiters.Toolkit.Editor.UnityPackageIndex.Entry> LogicPackageImportEntries(string packagePath,
        Orbiters.Toolkit.Editor.UnityPackageIndex index, IEnumerable<string> shippedPackages = null)
    {
        var wanted = new List<Orbiters.Toolkit.Editor.UnityPackageIndex.Entry>();
        var installed = new List<(Orbiters.Toolkit.Editor.UnityPackageIndex.Entry entry, string path)>();
        foreach (var entry in index.Entries.Where(entry => IsLogicPackageImportPath(entry.Path)))
        {
            string projectPath = AssetDatabase.GUIDToAssetPath(entry.Guid);
            if (!ProjectHasAsset(projectPath)) wanted.Add(entry);
            // Only files of the project's own Assets/ are ever updated, never folders or installed packages.
            else if (projectPath.StartsWith("Assets/", StringComparison.Ordinal) && !AssetDatabase.IsValidFolder(projectPath))
                installed.Add((entry, projectPath));
        }
        if (installed.Count == 0) return wanted;

        var packageHashes = UnityPackageAssetHashes(packagePath);
        var changed = new List<(Orbiters.Toolkit.Editor.UnityPackageIndex.Entry entry, string path, string hash)>();
        foreach (var (entry, projectPath) in installed)
        {
            // Records without content (folders) have nothing to update.
            if (!packageHashes.TryGetValue(entry.Guid, out string packageHash)) continue;
            string projectFile = Path.GetFullPath(projectPath);
            string projectHash = File.Exists(projectFile) ? ContentHash.Proof(projectFile) : null;
            if (projectHash != null && !string.Equals(projectHash, packageHash, StringComparison.OrdinalIgnoreCase))
                changed.Add((entry, projectPath, projectHash));
        }
        if (changed.Count == 0) return wanted;

        string self = Path.GetFullPath(packagePath);
        var shipped = (shippedPackages ?? StoredLogicPackages())
            .Where(path => !string.Equals(Path.GetFullPath(path), self, StringComparison.OrdinalIgnoreCase))
            .Select(TryUnityPackageAssetHashes)
            .ToList();
        foreach (var (entry, projectPath, projectHash) in changed)
        {
            if (shipped.Any(hashes => hashes.TryGetValue(entry.Guid, out string hash) && string.Equals(hash, projectHash, StringComparison.OrdinalIgnoreCase)))
                wanted.Add(entry);
            else
                MCBLogger.LogWarning($"[FileManager] Kept '{projectPath}': this version ships a different copy, but the project's copy is not one MCB installed, so it may hold your changes.");
        }
        return wanted;
    }

    private static bool ProjectHasAsset(string path) =>
        !string.IsNullOrEmpty(path) && (AssetDatabase.IsValidFolder(path) || AssetDatabase.GetMainAssetTypeAtPath(path) != null);

    /// <summary>
    /// A stored version's logic prefab as this project has it, to fill a new version's form: the prefab its logic package
    /// carries, where the package's import put it (found by GUID, so also after a move), else the version folder's copy
    /// once every file the package carries is in the project. Null when the version is not downloaded or has no logic
    /// prefab; <paramref name="needsImport"/> is set when its logic package is not imported yet (applying it imports it).
    /// </summary>
    internal static string VersionLogicPrefabPath(CustomBaseVersion version, out bool needsImport)
    {
        needsImport = false;
        try
        {
            if (!MCBUtils.IsVersionDownloaded(version)) return null;
            string copy = MCBUtils.GetLogicPrefabPath(MCBUtils.GetVersionDataPath(version));
            string package = MCBUtils.GetLogicPackagePath(version);
            if (package == null) return copy;
            string packagePath = Path.GetFullPath(package);
            var index = Orbiters.Toolkit.Editor.UnityPackageIndex.Read(packagePath,
                maxExpandedBytes: VersionArchiveBudget.DefaultMaxTotalBytes, maxEntries: VersionArchiveBudget.DefaultMaxEntries);
            var prefabs = index.Entries.Where(entry => IsLogicPackageImportPath(entry.Path) &&
                entry.Path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)).ToList();
            var logic = prefabs.Count == 1 ? prefabs[0]
                : prefabs.FirstOrDefault(entry => string.Equals(entry.Path, version.logicPrefabPath, StringComparison.Ordinal));
            string imported = logic == null ? null : AssetDatabase.GUIDToAssetPath(logic.Guid);
            if (!string.IsNullOrEmpty(imported) && AssetDatabase.LoadAssetAtPath<GameObject>(imported) != null) return imported;
            if (LogicPackageImportEntries(packagePath, index).Count == 0) return copy;
            needsImport = copy != null || prefabs.Count > 0;
            return null;
        }
        catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is ArgumentException)
        {
            MCBLogger.LogWarning($"[FileManager] Could not read the logic package of version {version?.version}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// The custom avatar a version folder holds for the model at <paramref name="sourceModelPath"/>, when the version's
    /// metadata names none for it: builds save it as "&lt;number&gt;_&lt;model name&gt; avatar.asset". With a single model,
    /// the folder's custom avatar.
    /// </summary>
    internal static string VersionModelAvatarPath(string versionFolderUnityPath, string sourceModelPath, int modelCount)
    {
        if (string.IsNullOrEmpty(versionFolderUnityPath) || !Directory.Exists(Path.GetFullPath(versionFolderUnityPath))) return null;
        var avatars = Directory.GetFiles(Path.GetFullPath(versionFolderUnityPath), "*avatar.asset", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Where(name => !string.Equals(name, MCBUtils.DEFAULT_AVATAR_NAME, StringComparison.OrdinalIgnoreCase))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();
        string suffix = "_" + SanitizeFileName(Path.GetFileNameWithoutExtension(sourceModelPath ?? "")) + " avatar.asset";
        var named = string.IsNullOrWhiteSpace(sourceModelPath) ? new List<string>()
            : avatars.Where(name => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)).ToList();
        string file = named.Count == 1 ? named[0] : modelCount == 1 ? avatars.FirstOrDefault() : null;
        return file == null ? null : MCBUtils.CombineUnityPath(versionFolderUnityPath, file);
    }

    // The logic package of every stored version.
    private static IEnumerable<string> StoredLogicPackages()
    {
        string root = Path.GetFullPath(MCBUtils.ASSET_VERSIONS_FOLDER);
        if (!Directory.Exists(root)) return Enumerable.Empty<string>();
        return Directory.GetDirectories(root)
            .Select(asset => Path.Combine(asset, "versions"))
            .Where(Directory.Exists)
            .SelectMany(Directory.GetDirectories)
            .SelectMany(version => Directory.GetFiles(version, "*.unitypackage", SearchOption.TopDirectoryOnly));
    }

    private static Dictionary<string, string> TryUnityPackageAssetHashes(string packagePath)
    {
        try { return UnityPackageAssetHashes(packagePath); }
        catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)
        {
            MCBLogger.LogWarning($"[FileManager] Could not read stored logic package '{packagePath}': {ex.Message}");
            return new Dictionary<string, string>();
        }
    }

    /// <summary>SHA-256 of each asset a Unity package carries, by GUID; cached while the package file is unchanged.</summary>
    internal static Dictionary<string, string> UnityPackageAssetHashes(string packagePath) =>
        Orbiters.Toolkit.Editor.UnityPackageFiles.AssetHashes(packagePath, VersionArchiveBudget.DefaultMaxTotalBytes);

    private static void CopyUnityPackageEntries(string source, string destination, ISet<string> guids) =>
        Orbiters.Toolkit.Editor.UnityPackageFiles.CopyEntries(source, destination, guids);

    public Dictionary<string, string> FindPrefabDependencies(GameObject prefab)
    {
        var dependencies = new Dictionary<string, string>();
        if (prefab == null) return dependencies;

        string[] dependencyPaths = AssetDatabase.GetDependencies(AssetDatabase.GetAssetPath(prefab), true);
        
        foreach (string path in dependencyPaths)
        {
            if (path.EndsWith(".cs"))
            {
                var script = AssetDatabase.LoadAssetAtPath<MonoScript>(path);
                if (script == null) continue;

                string packageDir = Path.GetDirectoryName(path);
                string packageJsonPath = null;
                while (!string.IsNullOrEmpty(packageDir))
                {
                    string potentialPath = Path.Combine(packageDir, "package.json");
                    if (File.Exists(potentialPath))
                    {
                        packageJsonPath = potentialPath;
                        break;
                    }
                    if (Path.GetFileName(packageDir) == "Packages" || Path.GetFileName(packageDir) == "Assets") break;
                    packageDir = Directory.GetParent(packageDir)?.FullName;
                }
                
                if (string.IsNullOrEmpty(packageJsonPath)) continue;

                try
                {
                    string json = File.ReadAllText(packageJsonPath);
                    var packageInfo = JsonUtility.FromJson<PackageJson>(json);
                    if (packageInfo != null && !dependencies.ContainsKey(packageInfo.name))
                    {
                        dependencies.Add(packageInfo.name, $"^{packageInfo.version}");
                    }
                }
                catch (Exception ex)
                {
                    MCBLogger.LogWarning($"Failed to parse {packageJsonPath}: {ex.Message}");
                }
            }
        }
        return dependencies;
    }
    
    [Serializable]
    private class PackageJson { public string name; public string version; }

    public void ExportOfflineVersionPackage(CustomBaseVersion version, string outputUnityPackagePath)
    {
        if (version == null) throw new ArgumentNullException(nameof(version));
        if (string.IsNullOrWhiteSpace(outputUnityPackagePath)) throw new ArgumentNullException(nameof(outputUnityPackagePath));

        string versionFolderUnityPath = MCBUtils.GetVersionDataPath(version);
        if (string.IsNullOrWhiteSpace(versionFolderUnityPath))
            throw new InvalidOperationException("Version folder path could not be resolved.");

        string versionFolderFullPath = Path.GetFullPath(versionFolderUnityPath);
        if (!Directory.Exists(versionFolderFullPath))
            throw new DirectoryNotFoundException($"Version folder not found: {versionFolderFullPath}");

        ExportVersionFolder(versionFolderUnityPath, version, outputUnityPackagePath);
    }

    /// <summary>
    /// Exports a version folder as a .unitypackage. The folder's own version.json describes everything it holds (every
    /// original of a creator's build; the version given may be one original's view of it), and only a folder without one
    /// gets the given metadata, for the export. The package's copies of version.json and manifest.json leave out the
    /// paths of the creator's own files (VersionRepository.ExportableVersionJson / ExportableManifestJson); the folder's
    /// files are never rewritten.
    /// </summary>
    internal static void ExportVersionFolder(string versionFolderUnityPath, CustomBaseVersion version, string outputUnityPackagePath)
    {
        string versionJsonUnityPath = MCBUtils.CombineUnityPath(versionFolderUnityPath, "version.json");
        string versionJsonFullPath = Path.GetFullPath(versionJsonUnityPath);
        bool versionJsonExisted = File.Exists(versionJsonFullPath);
        string exported = Path.Combine(Path.GetTempPath(), "mcb-export-" + Guid.NewGuid().ToString("N") + ".unitypackage");
        bool written = false;
        try
        {
            if (!versionJsonExisted)
            {
                File.WriteAllText(versionJsonFullPath, VersionRepository.ExportableVersionJson(
                    JsonConvert.SerializeObject(version, Formatting.Indented, new StringEnumConverter())), new UTF8Encoding(false));
                AssetDatabase.ImportAsset(versionJsonUnityPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            }

            AssetDatabase.ExportPackage(new[] { versionFolderUnityPath }, exported, ExportPackageOptions.Recurse);

            var replaced = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            void Sanitize(string unityPath, Func<string, string> exportable)
            {
                string guid = AssetDatabase.AssetPathToGUID(unityPath);
                string fullPath = Path.GetFullPath(unityPath);
                if (!string.IsNullOrEmpty(guid) && File.Exists(fullPath))
                    replaced[guid] = new UTF8Encoding(false).GetBytes(exportable(File.ReadAllText(fullPath)));
            }
            Sanitize(versionJsonUnityPath, VersionRepository.ExportableVersionJson);
            Sanitize(MCBUtils.CombineUnityPath(versionFolderUnityPath, VersionManifest.FileName), VersionRepository.ExportableManifestJson);
            written = true;
            Orbiters.Toolkit.Editor.UnityPackageFiles.ReplaceAssets(exported, outputUnityPackagePath, replaced);
        }
        catch when (written)
        {
            // A half-written package is no package.
            if (File.Exists(outputUnityPackagePath)) File.Delete(outputUnityPackagePath);
            throw;
        }
        finally
        {
            if (!versionJsonExisted) AssetDatabase.DeleteAsset(versionJsonUnityPath);
            if (File.Exists(exported)) File.Delete(exported);
        }
    }

    /// <summary>
    /// Populates an (already created) version folder with every build output: default
    /// avatar, XOR / native-mesh-payload .bin patches, generated avatar assets, logic
    /// prefab + nested unitypackage, veins texture. The caller owns the folder
    /// lifecycle — builds run against a VersionRepository staging folder which is
    /// atomically committed afterwards; this method never deletes or replaces existing
    /// version folders and no longer produces the upload zip (publish re-creates the
    /// zip from the manifest-listed outputs).
    /// </summary>
    public void PopulateVersionFolder(
        string versionFolderUnityPath,
        IList<ModelFilePackageEntry> modelEntries,
        GameObject logicPrefab,
        bool includeCustomVeins,
        Texture2D customVeinsTexture,
        bool includeDynamicNormalsBody,
        bool includeDynamicNormalsFlexing,
        IEnumerable<string> additionalAnimationAssetPaths = null,
        IReadOnlyList<MeshBlendshapeSelection> dynamicNormalSelections = null,
        IEnumerable<string> originalModelPaths = null)
    { MCBWork.Drain(PopulateVersionFolderCoroutine(versionFolderUnityPath, modelEntries, logicPrefab, includeCustomVeins, customVeinsTexture, includeDynamicNormalsBody, includeDynamicNormalsFlexing, additionalAnimationAssetPaths, dynamicNormalSelections, originalModelPaths)); }

    public System.Collections.IEnumerator PopulateVersionFolderCoroutine(
        string versionFolderUnityPath,
        IList<ModelFilePackageEntry> modelEntries,
        GameObject logicPrefab,
        bool includeCustomVeins,
        Texture2D customVeinsTexture,
        bool includeDynamicNormalsBody,
        bool includeDynamicNormalsFlexing,
        IEnumerable<string> additionalAnimationAssetPaths = null,
        IReadOnlyList<MeshBlendshapeSelection> dynamicNormalSelections = null,
        // The avatar's original base models (all of them, also those the version leaves unchanged): the logic package
        // never ships them, what they use, or their base's folder.
        IEnumerable<string> originalModelPaths = null)
    {
        string newVersionDataPath = versionFolderUnityPath;
        if (string.IsNullOrEmpty(newVersionDataPath))
        {
            throw new ArgumentException("A valid version folder path is required to create a version package.");
        }

        {
            MCBUtils.EnsureDirectoryExists(newVersionDataPath, canBeFilePath: false);

            var entries = modelEntries ?? Array.Empty<ModelFilePackageEntry>();
            // A reset definition belongs to the original model, never to a package-wide avatar or to a version the FBX holds.
            SaveDefaultAvatar(entries, MCBUtils.CombineUnityPath(newVersionDataPath, MCBUtils.DEFAULT_AVATAR_NAME));

            for (int i = 0; i < entries.Count; i++)
            {
                yield return null;
                var entry = entries[i];
                if (entry == null || (entry.customFbx == null && string.IsNullOrWhiteSpace(entry.externalCustomFbxPath) && entry.customBaseAvatar == null))
                    continue; // No supplied changes: retain the original model.
                bool hasExternalCustomFbx = entry != null &&
                                            !string.IsNullOrWhiteSpace(entry.externalCustomFbxPath) &&
                                            File.Exists(Path.GetFullPath(entry.externalCustomFbxPath));
                if (entry == null || string.IsNullOrWhiteSpace(entry.sourceFbxPath) || (entry.customFbx == null && !hasExternalCustomFbx && entry.customBaseAvatar == null))
                    throw new InvalidOperationException($"Target model file entry {i + 1} is incomplete.");

                string customFbxPath = entry.customFbx != null
                    ? AssetDatabase.GetAssetPath(entry.customFbx)
                    : (hasExternalCustomFbx ? Path.GetFullPath(entry.externalCustomFbxPath) : null);
                string customAvatarSourcePath = entry.customBaseAvatar != null ? AssetDatabase.GetAssetPath(entry.customBaseAvatar) : null;
                if (entry.customFbx != null && string.IsNullOrWhiteSpace(customFbxPath))
                    throw new InvalidOperationException($"Target model file entry {i + 1} has invalid asset references.");
                if (entry.customBaseAvatar != null && string.IsNullOrWhiteSpace(customAvatarSourcePath))
                    throw new InvalidOperationException($"Target model file entry {i + 1} has an invalid avatar asset reference.");

                string safeBaseName = SanitizeFileName(Path.GetFileNameWithoutExtension(entry.sourceFbxPath));
                entry.sourceHash = ContentHash.Proof(entry.sourceFbxPath);

                GameObject importedExternalFbx = null;
                string importedExternalFbxPath = null;
                try
                {
                    if ((entry.customFbx != null || hasExternalCustomFbx))
                    {
                        string suffix = entry.useAdvancedMeshReplacement ? "_advancedMesh" : "";
                        string binName = $"{i + 1:00}_{safeBaseName}{suffix}.bin";
                        string binUnityPath = MCBUtils.CombineUnityPath(newVersionDataPath, binName);
                        if (entry.useAdvancedMeshReplacement)
                        {
                            GameObject payloadSource = entry.customFbx;
                            if (payloadSource == null)
                            {
                                payloadSource = NativeMeshPayloadService.ImportExternalFbxForPayload(customFbxPath, out importedExternalFbxPath);
                                importedExternalFbx = payloadSource;
                            }

                            NativeMeshPayloadService.NativeMeshPayloadBuildResult payloadResult = null;
                            var normalSelections = DynamicNormalsService.WithAnimated(dynamicNormalSelections, logicPrefab, payloadSource, entry.smrPaths);
                            yield return NativeMeshPayloadService.WriteEncryptedPayloadCoroutine(value => payloadResult = value,
                                entry.sourceFbxPath,
                                payloadSource,
                                entry.smrPaths,
                                this,
                                Path.GetFullPath(binUnityPath),
                                includeDynamicNormalsBody || includeDynamicNormalsFlexing || dynamicNormalSelections?.Count > 0,
                                includeDynamicNormalsBody,
                                includeDynamicNormalsFlexing,
                                createDeliveryVariants: true, dynamicNormalSelections: normalSelections, encrypt: entry.encryptPayload);
                            entry.skeletonBones = NativeMeshPayloadService.CollectSkeletonBones(payloadSource, entry.localTargetPath ?? entry.sourceFbxPath, entry.smrPaths);
                            entry.rendererSlots = NativeMeshPayloadService.CollectRendererSlots(payloadSource, entry.smrPaths);
                            entry.outputHash = payloadResult.payloadHash;
                            entry.payloadCompression = payloadResult.payloadCompression;
                            entry.payloadVariants = payloadResult.variants;
                            entry.payloadParts = payloadResult.parts ?? new List<NativeMeshPayloadService.NativeMeshPayloadBuildResult> { payloadResult };
                            entry.advancedRendererCount = payloadResult.rendererCount;
                            entry.binUnityPath = binUnityPath;
                            entry.binHash = payloadResult.binHash;

                            // Avatar replacement is explicit and optional, also for Blender exports.
                        }
                        else
                        {
                            // The diff (zstd level 21) and its check, the XOR and the hashes run on a worker: the editor keeps
                            // drawing meanwhile. HDiff's libraries are loaded here first, on the main thread.
                            bool useHdiff = entry.useHdiffFbxDelta && HdiffService.IsAvailable(out _);
                            string sourceFbxPath = entry.sourceFbxPath, binFullPath = Path.GetFullPath(binUnityPath);
                            var patching = System.Threading.Tasks.Task.Run(() =>
                            {
                                // One synchronous stretch on the worker: the patch it writes is recorded, nothing outlives it.
                                using var proof = new ContentHash.Operation();
                                var result = new FbxPatchResult { outputHash = ContentHash.Proof(customFbxPath, proof) };
                                if (useHdiff)
                                    result.wroteHdiff = HdiffService.TryWriteXorEncryptedDiffBin(sourceFbxPath, customFbxPath, binFullPath, this,
                                        out result.hdiffInfo, out result.hdiffFailureReason);
                                // Streamed: the custom model XORed with the original, a block at a time (hash remembered).
                                if (!result.wroteHdiff) MCBXor.TransformFile(sourceFbxPath, customFbxPath, binFullPath, proof);
                                result.binHash = ContentHash.Proof(binFullPath, proof);
                                return result;
                            });
                            while (!patching.IsCompleted) yield return null;
                            var patch = patching.GetAwaiter().GetResult();
                            entry.outputHash = patch.outputHash;
                            if (entry.useHdiffFbxDelta)
                            {
                                if (patch.wroteHdiff)
                                {
                                    var hdiffInfo = patch.hdiffInfo;
                                    entry.usedHdiffFbxDelta = true;
                                    entry.hdiffBuildInfo = hdiffInfo;
                                    entry.patchTransform = ModelFileTransforms.HdiffXorBinToFbx;
                                    MCBLogger.Log(
                                        $"[FileManager] Built HDiff FBX delta for '{safeBaseName}': patch={hdiffInfo.patchBytes} bytes, " +
                                        $"full={hdiffInfo.outputBytes} bytes, ratio={hdiffInfo.patchRatio:P1}, compression={hdiffInfo.compressionType ?? "unknown"}.");
                                }
                                else
                                {
                                    string hdiffFailureReason = useHdiff ? patch.hdiffFailureReason : UnavailableHdiffReason();
                                    entry.hdiffFallbackReason = hdiffFailureReason;
                                    MCBLogger.LogWarning($"[FileManager] Falling back to XOR FBX patch for '{safeBaseName}': {hdiffFailureReason}");
                                }
                            }

                            if (!patch.wroteHdiff) entry.patchTransform = ModelFileTransforms.XorBinToFbx;

                            entry.binUnityPath = binUnityPath;
                            entry.binHash = patch.binHash;
                        }
                    }
                }
                finally
                {
                    if (importedExternalFbx != null || !string.IsNullOrWhiteSpace(importedExternalFbxPath))
                    {
                        NativeMeshPayloadService.DeleteTemporaryImportedFbx(importedExternalFbxPath);
                    }
                }

                if (entry.customBaseAvatar != null)
                {
                    string avatarName = $"{i + 1:00}_{safeBaseName} avatar.asset";
                    string avatarUnityPath = MCBUtils.CombineUnityPath(newVersionDataPath, avatarName);
                    if (!string.Equals(MCBUtils.ToUnityPath(customAvatarSourcePath), MCBUtils.ToUnityPath(avatarUnityPath), StringComparison.OrdinalIgnoreCase))
                    {
                        if (AssetDatabase.LoadAssetAtPath<Avatar>(avatarUnityPath) != null)
                        {
                            AssetDatabase.DeleteAsset(avatarUnityPath);
                        }
                        AssetDatabase.CopyAsset(customAvatarSourcePath, avatarUnityPath);
                    }

                    entry.avatarUnityPath = avatarUnityPath;
                    entry.avatarHash = ContentHash.Proof(Path.GetFullPath(avatarUnityPath));
                }
            }

            yield return null;
            CopyLogicAndExtras(newVersionDataPath, logicPrefab, includeCustomVeins, customVeinsTexture, additionalAnimationAssetPaths,
                entries, originalModelPaths);

            AssetDatabase.Refresh();
            while (MCBWork.EditorBusy) yield return null;
        }
    }

    private sealed class FbxPatchResult
    {
        public string outputHash, binHash, hdiffFailureReason;
        public bool wroteHdiff;
        public HdiffService.BuildInfo hdiffInfo;
    }

    private static string UnavailableHdiffReason()
    {
        HdiffService.IsAvailable(out string reason);
        return reason;
    }

    /// <summary>
    /// Creates the upload zip from exactly the manifest-listed output files of a built
    /// artifact, after their hashes were validated. Content-identical to the build-time
    /// folder content; version.json / manifest.json are local-only and excluded by the
    /// manifest itself. Returns the temp zip path (caller deletes it).
    /// </summary>
    public string CreateZipFromManifestOutputs(VersionArtifact artifact, System.Threading.CancellationToken cancellation = default, Action<float> progress = null)
    {
        if (artifact?.Manifest == null) throw new ArgumentNullException(nameof(artifact));

        string folderFullPath = Path.GetFullPath(artifact.FolderUnityPath);
        string tempZipPath = Path.Combine(Path.GetTempPath(), $"mcb_upload_{Guid.NewGuid()}.zip");

        try
        {
            using (var zip = ZipFile.Open(tempZipPath, ZipArchiveMode.Create))
            {
                foreach (var output in artifact.Manifest.outputs)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (output == null || string.IsNullOrWhiteSpace(output.path)) continue;
                    string sourcePath = Path.Combine(folderFullPath, output.path.Replace('/', Path.DirectorySeparatorChar));
                    var entry = zip.CreateEntry(output.path,
                        output.path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)
                            ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                    using (var input = File.OpenRead(sourcePath))
                    using (var destination = entry.Open())
                    {
                        var buffer = new byte[1024 * 1024];
                        int count;
                        while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            cancellation.ThrowIfCancellationRequested();
                            destination.Write(buffer, 0, count);
                        }
                    }
                    progress?.Invoke((artifact.Manifest.outputs.IndexOf(output) + 1f) / artifact.Manifest.outputs.Count);
                }
            }

            return tempZipPath;
        }
        catch (Exception)
        {
            if (File.Exists(tempZipPath)) File.Delete(tempZipPath);
            throw;
        }
    }

    private void CopyLogicAndExtras(
        string newVersionDataPath,
        GameObject logicPrefab,
        bool includeCustomVeins,
        Texture2D customVeinsTexture,
        IEnumerable<string> additionalAnimationAssetPaths,
        IEnumerable<ModelFilePackageEntry> modelEntries,
        IEnumerable<string> originalModelPaths)
    {
        var dependencies = new List<string>();
        string prefabSourcePath = null;
        if (logicPrefab != null)
        {
            prefabSourcePath = AssetDatabase.GetAssetPath(logicPrefab);
            string prefabDestPath = MCBUtils.CombineUnityPath(newVersionDataPath, "mcb logic.prefab");
            AssetDatabase.CopyAsset(prefabSourcePath, prefabDestPath);
            dependencies.AddRange(AssetDatabase.GetDependencies(prefabSourcePath, true));
        }

        if (additionalAnimationAssetPaths != null)
        {
            foreach (var animationPath in additionalAnimationAssetPaths)
            {
                if (string.IsNullOrWhiteSpace(animationPath)) continue;
                if (AssetDatabase.LoadAssetAtPath<AnimationClip>(animationPath) == null) continue;
                dependencies.AddRange(AssetDatabase.GetDependencies(animationPath, true));
            }
        }

        if (dependencies.Count > 0)
        {
            var entries = (modelEntries ?? Enumerable.Empty<ModelFilePackageEntry>()).Where(entry => entry != null).ToList();
            var baseModels = (originalModelPaths ?? Enumerable.Empty<string>())
                .Concat(entries.SelectMany(entry => new[] { entry.localTargetPath, entry.sourceFbxPath, entry.referenceSourcePath }));
            var protectedModels = entries.Where(entry => entry.customFbx != null).Select(entry => AssetDatabase.GetAssetPath(entry.customFbx));
            var exportAssets = SelectLogicPackageAssets(dependencies, prefabSourcePath, baseModels, protectedModels,
                path => AssetDatabase.GetDependencies(path, true), out var excluded);
            if (excluded.Count > 0)
            {
                MCBLogger.LogWarning($"[FileManager] The logic package leaves out {excluded.Count} file(s) of the original base (its models, what they use and its folder) or the custom models: " +
                                     string.Join(", ", excluded.Take(25)) + (excluded.Count > 25 ? ", ..." : "") +
                                     ". Users already have the base; keep files the logic must ship outside the base's folder.");
            }

            if (exportAssets.Count > 0)
            {
                string packageUnityPath = MCBUtils.CombineUnityPath(newVersionDataPath, "mcb logic.unitypackage");
                string packagePath = Path.GetFullPath(packageUnityPath);
                // The list is already complete and filtered: IncludeDependencies would add the excluded files back.
                AssetDatabase.ExportPackage(exportAssets.ToArray(), packagePath, ExportPackageOptions.Default);
            }
        }

        if (includeCustomVeins)
        {
            if (customVeinsTexture == null)
                throw new ArgumentNullException(nameof(customVeinsTexture), "Custom veins texture is required when includeCustomVeins is enabled.");

            string sourceTexturePath = AssetDatabase.GetAssetPath(customVeinsTexture);
            if (string.IsNullOrEmpty(sourceTexturePath))
                throw new FileNotFoundException("Could not resolve asset path for the selected custom veins texture.");

            string sourceTextureFullPath = Path.GetFullPath(sourceTexturePath);
            if (!File.Exists(sourceTextureFullPath))
                throw new FileNotFoundException("Custom veins texture asset file not found on disk.", sourceTextureFullPath);

            if (!sourceTexturePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Custom veins normal map must be provided as a PNG texture.");

            string veinsDestPath = MCBUtils.CombineUnityPath(newVersionDataPath, MCBUtils.VEINS_TEXTURE_NAME);
            if (AssetDatabase.LoadAssetAtPath<Texture2D>(veinsDestPath) != null)
            {
                AssetDatabase.DeleteAsset(veinsDestPath);
            }

            if (!AssetDatabase.CopyAsset(sourceTexturePath, veinsDestPath))
                throw new IOException($"Failed to copy custom veins normal map to {veinsDestPath}");
        }
    }

    /// <summary>
    /// The files the logic package may ship: the logic's own dependencies, without the original base or package content.
    /// Left out are installed packages (Packages/, recorded as version dependencies instead), the original base models
    /// and every file their import uses (materials, textures, shaders), anything in the base's own folder (the folder
    /// holding a model and the files it uses, never one holding the logic prefab) and the custom models, which only ship
    /// as encrypted patches. <paramref name="excludedOriginalContent"/> lists what was left out apart from packages.
    /// </summary>
    internal static List<string> SelectLogicPackageAssets(IEnumerable<string> dependencies, string logicPrefabPath,
        IEnumerable<string> originalModelPaths, IEnumerable<string> protectedModelPaths, Func<string, IEnumerable<string>> dependenciesOf,
        out List<string> excludedOriginalContent)
    {
        string logic = NormalizeAssetPath(logicPrefabPath);
        var models = (originalModelPaths ?? Enumerable.Empty<string>()).Select(NormalizeAssetPath)
            .Where(path => path != null)
            .Select(path => path.EndsWith(OriginalBaseSuffix, StringComparison.OrdinalIgnoreCase) ? path.Substring(0, path.Length - OriginalBaseSuffix.Length) : path)
            .Where(path => path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var originalFiles = new HashSet<string>(models, StringComparer.OrdinalIgnoreCase);
        foreach (string path in (protectedModelPaths ?? Enumerable.Empty<string>()).Select(NormalizeAssetPath).Where(path => path != null)) originalFiles.Add(path);
        var baseFolders = new List<string>();
        foreach (string model in models)
        {
            var used = (dependenciesOf?.Invoke(model) ?? Enumerable.Empty<string>()).Select(NormalizeAssetPath).Where(path => path != null).ToList();
            foreach (string path in used) originalFiles.Add(path);
            string folder = OriginalBaseFolder(model, used, logic);
            if (folder != null) baseFolders.Add(folder);
        }

        var kept = new List<string>();
        excludedOriginalContent = new List<string>();
        foreach (string path in (dependencies ?? Enumerable.Empty<string>()).Select(NormalizeAssetPath).Where(path => path != null)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.Equals(path, logic, StringComparison.OrdinalIgnoreCase)) kept.Add(path);
            else if (path.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase)) continue;
            else if (originalFiles.Contains(path) || baseFolders.Any(folder => IsInAssetFolder(path, folder))) excludedOriginalContent.Add(path);
            else kept.Add(path);
        }
        return kept;
    }

    // The base's own folder: the deepest folder holding the model and the files its import uses inside the same top-level
    // folder (Assets/Avatars/Base for Assets/Avatars/Base/FBX/Base.fbx using Assets/Avatars/Base/Materials). Never a
    // folder holding the logic prefab, never a top-level folder of models without files of their own around them.
    internal static string OriginalBaseFolder(string modelPath, IEnumerable<string> modelDependencies, string logicPrefabPath)
    {
        string own = AssetFolder(modelPath);
        string top = TopAssetFolder(modelPath);
        if (own == null || top == null) return null;
        string folder = own;
        foreach (string dependency in modelDependencies ?? Enumerable.Empty<string>())
        {
            if (string.Equals(TopAssetFolder(dependency), top, StringComparison.OrdinalIgnoreCase))
                folder = CommonAssetFolder(folder, AssetFolder(dependency));
        }
        if (logicPrefabPath != null && IsInAssetFolder(logicPrefabPath, folder)) folder = own;
        return logicPrefabPath != null && IsInAssetFolder(logicPrefabPath, folder) ? null : folder;
    }

    private static string NormalizeAssetPath(string path) => string.IsNullOrWhiteSpace(path) ? null : path.Trim().Replace('\\', '/');

    private static string AssetFolder(string path)
    {
        string normalized = NormalizeAssetPath(path);
        int slash = normalized?.LastIndexOf('/') ?? -1;
        return slash > 0 ? normalized.Substring(0, slash) : null;
    }

    // "Assets/<folder>" for a file at least one folder below Assets/, else null.
    private static string TopAssetFolder(string path)
    {
        var parts = NormalizeAssetPath(path)?.Split('/');
        return parts != null && parts.Length >= 3 && string.Equals(parts[0], "Assets", StringComparison.OrdinalIgnoreCase) ? parts[0] + "/" + parts[1] : null;
    }

    private static string CommonAssetFolder(string first, string second)
    {
        if (first == null || second == null) return first ?? second;
        var a = first.Split('/');
        var b = second.Split('/');
        int count = 0;
        while (count < a.Length && count < b.Length && string.Equals(a[count], b[count], StringComparison.OrdinalIgnoreCase)) count++;
        return string.Join("/", a.Take(count));
    }

    private static bool IsInAssetFolder(string path, string folder) =>
        path != null && folder != null && path.StartsWith(folder.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase);

    // The first humanoid Avatar among the entries' original models. sourceFbxPath is the *.fbx.originalbase key once a
    // backup exists, which Unity cannot load: the model is the FBX itself while it holds the original, else a temporary
    // import of the backup.
    internal static void SaveDefaultAvatar(IEnumerable<ModelFilePackageEntry> entries, string outputPath)
    {
        foreach (var entry in entries)
        {
            string fbxPath = entry?.localTargetPath ?? StripOriginalBaseSuffix(entry?.sourceFbxPath);
            if (string.IsNullOrWhiteSpace(fbxPath)) continue;
            string temporaryFolder = null;
            try
            {
                var model = LoadOriginalModel(fbxPath, out temporaryFolder);
                // A model without an Animator (a rig copied from an Avatar that is gone) has no definition to keep: GetComponent
                // returns Unity's fake null there, which ?. does not catch.
                var animator = model != null ? model.GetComponent<Animator>() : null;
                var avatar = animator != null ? animator.avatar : null;
                if (avatar == null || !avatar.isHuman) continue;
                AvatarDefinitionGenerationService.SaveAvatarCopy(avatar, outputPath);
                return;
            }
            finally
            {
                DeleteTemporaryImport(temporaryFolder);
            }
        }
    }

    /// <summary>Removes a temporary import folder of <see cref="LoadOriginalModel"/>.</summary>
    public static void DeleteTemporaryImport(string temporaryFolder)
    {
        if (string.IsNullOrWhiteSpace(temporaryFolder) || AssetDatabase.DeleteAsset(temporaryFolder)) return;
        string fullPath = Path.GetFullPath(temporaryFolder);
        if (Directory.Exists(fullPath)) Directory.Delete(fullPath, true);
        if (File.Exists(fullPath + ".meta")) File.Delete(fullPath + ".meta");
    }

    private static string StripOriginalBaseSuffix(string path) =>
        path != null && path.EndsWith(OriginalBaseSuffix, StringComparison.OrdinalIgnoreCase)
            ? path.Substring(0, path.Length - OriginalBaseSuffix.Length)
            : path;

    /// <summary>
    /// The original model of the FBX at <paramref name="fbxUnityPath"/>: the asset itself while it holds the original bytes
    /// and import settings, else a temporary import of the original bytes (its *.fbx.originalbase) with the original import
    /// settings (scale, rig, humanoid mapping; those kept before a version changed them) under a new GUID, in
    /// <paramref name="temporaryFolder"/>, which the caller deletes with <see cref="DeleteTemporaryImport"/>.
    /// </summary>
    public static GameObject LoadOriginalModel(string fbxUnityPath, out string temporaryFolder) =>
        LoadOriginalModel(fbxUnityPath, out temporaryFolder, null);

    /// <summary>
    /// The original model as first imported: its kept bytes and import settings when MCB kept them. <paramref name="adjustSettings"/>
    /// may rewrite those settings (the .meta text) for this load only; the creator's own settings never change.
    /// <paramref name="owns"/> is told the temporary folder before anything is written in it.
    /// </summary>
    public static GameObject LoadOriginalModel(string fbxUnityPath, out string temporaryFolder, Func<string, string> adjustSettings, Action<string> owns = null)
    {
        temporaryFolder = null;
        string unityPath = MCBUtils.ToUnityPath(fbxUnityPath);
        string fullPath = Path.GetFullPath(unityPath);
        string backupPath = GetOriginalBasePath(fullPath);
        using var op = new ContentHash.Operation();
        string originalBytes = File.Exists(backupPath) && !ContentHash.SameContent(fullPath, backupPath, op) ? backupPath : fullPath;
        string keptSettings = Path.GetFullPath(AvatarDefinitionGenerationService.OriginalImportSettingsPath(unityPath));
        string originalMeta = File.Exists(keptSettings) ? keptSettings : fullPath + ".meta";
        string metaText = File.Exists(originalMeta) ? File.ReadAllText(originalMeta) : null;
        string adjustedMeta = metaText != null && adjustSettings != null ? adjustSettings(metaText) : metaText;
        if (originalBytes == fullPath && originalMeta == fullPath + ".meta" && adjustedMeta == metaText)
            return AssetDatabase.LoadAssetAtPath<GameObject>(unityPath);

        string folder = MCBUtils.CombineUnityPath(MCBUtils.ASSETS_BASE_FOLDER, "generated", "originalBaseImports", Guid.NewGuid().ToString("N"));
        string copy = MCBUtils.CombineUnityPath(folder, Path.GetFileName(unityPath));
        owns?.Invoke(folder);
        Directory.CreateDirectory(Path.GetFullPath(folder));
        temporaryFolder = folder;
        WriteVerifiedCopy(originalBytes, Path.GetFullPath(copy), ContentHash.Proof(originalBytes, op), replaceExisting: false, op);
        if (adjustedMeta != null)
            File.WriteAllText(Path.GetFullPath(copy) + ".meta",
                System.Text.RegularExpressions.Regex.Replace(adjustedMeta, @"(?m)^guid: [0-9a-f]{32}", "guid: " + GUID.Generate()));
        // Import only this model: a refresh could import unrelated pending assets or reload scripts mid-build.
        AssetDatabase.ImportAsset(copy, ImportAssetOptions.ForceSynchronousImport);
        return AssetDatabase.LoadAssetAtPath<GameObject>(copy);
    }

    private static string SanitizeFileName(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "model";
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            value = value.Replace(c, '_');
        }
        return value;
    }
}

/// <summary>
/// How far a downloaded version archive may expand, shared by its extraction and by the scans of the Unity packages it
/// carries. Orbiters Toolkit's <see cref="Orbiters.Toolkit.Editor.Storage.ArchiveBudget"/> with version limits and wording.
/// </summary>
public sealed class VersionArchiveBudget : Orbiters.Toolkit.Editor.Storage.ArchiveBudget
{
    public VersionArchiveBudget(int maxEntries = DefaultMaxEntries, long maxTotalBytes = DefaultMaxTotalBytes,
        long maxEntryBytes = DefaultMaxEntryBytes, long maxCapturedBytes = DefaultMaxCapturedBytes)
        : base(maxEntries, maxTotalBytes, maxEntryBytes, maxCapturedBytes, "version") { }
}
#endif




