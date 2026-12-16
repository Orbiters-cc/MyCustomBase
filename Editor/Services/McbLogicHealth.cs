#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

public enum LogicRootIssueKind
{
    Ok = 0,
    MissingRoot = 1,
    MissingTargets = 2,
    RenamedRoot = 3,
    DuplicateRoot = 4,
}

public sealed class LogicRootReport
{
    public LogicRootIssueKind Kind { get; set; } = LogicRootIssueKind.Ok;
    public bool IsOk => Kind == LogicRootIssueKind.Ok;
    public bool IsAmbiguous => Kind == LogicRootIssueKind.RenamedRoot || Kind == LogicRootIssueKind.DuplicateRoot || DuplicatePaths.Count > 0;
    public bool CanAutoRestore => (Kind == LogicRootIssueKind.MissingRoot || Kind == LogicRootIssueKind.MissingTargets) && !IsAmbiguous;
    public List<string> MissingPaths { get; } = new List<string>();
    public List<string> DuplicatePaths { get; } = new List<string>();
    public List<string> AffectedModes { get; } = new List<string>();
    public List<string> RenamedCandidates { get; } = new List<string>();
    public string Title { get; set; } = string.Empty;
    public string GuidanceMessage { get; set; } = string.Empty;
}

public sealed class LogicRepairResult
{
    public bool Repaired { get; set; }
    public bool AlreadyHealthy { get; set; }
    public bool Refused { get; set; }
    public bool Ambiguous { get; set; }
    public bool NeedsPackageImport { get; set; }
    public List<string> RestoredPaths { get; } = new List<string>();
    public List<string> AffectedModes { get; } = new List<string>();
    public string Message { get; set; } = string.Empty;
}

/// <summary>
/// Validates the installed "mcb logic" root and its mode targets at apply time, in MCB's Inspector, and before build,
/// and offers targeted restoration of missing required logic objects from the installed version without overwriting
/// user edits or guessing when the hierarchy is ambiguous (renamed or duplicate roots).
/// </summary>
public static class McbLogicHealth
{
    internal static bool IsLogicPath(string path) =>
        !string.IsNullOrEmpty(path) &&
        (string.Equals(path, MCBLogicPrefabService.LogicRootName, StringComparison.Ordinal) ||
         path.StartsWith(AvatarPaths.LogicPrefix, StringComparison.Ordinal));

    /// <summary>Inspects the avatar's "mcb logic" root against the applied version's customization modes.</summary>
    public static LogicRootReport Inspect(MyCustomBase owner, Transform rootOverride = null, bool enabledOnly = false, bool requireRootWhenLogicExists = false)
    {
        var report = new LogicRootReport();
        if (owner == null || owner.appliedCustomBaseAssetId <= 0) return report;
        var root = rootOverride != null ? rootOverride : AvatarPaths.Root(owner);
        if (root == null) return report;

        var config = owner.appliedCustomization?.modes;
        var enabled = config != null ? new HashSet<string>(ModeService.EnabledIds(owner), StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);
        return Inspect(root, config, enabled, enabledOnly, requireRootWhenLogicExists);
    }

    internal static LogicRootReport Inspect(Transform root, ModeConfiguration config, ICollection<string> enabledIds, bool enabledOnly, bool requireRootWhenLogicExists = false)
    {
        var report = new LogicRootReport();
        if (root == null) return report;

        var enabled = enabledIds != null ? new HashSet<string>(enabledIds, StringComparer.Ordinal) : null;
        var requiredLogicPaths = new List<(string path, string modeLabel)>();
        var allLogicPaths = new List<(string path, string modeLabel)>();

        if (config?.options != null)
        {
            foreach (var option in config.options)
            {
                if (option == null) continue;
                string label = string.IsNullOrWhiteSpace(option.label) ? option.id : option.label;
                bool active = !enabledOnly || enabled == null || enabled.Contains(option.id);
                foreach (var state in option.gameObjects)
                {
                    if (!IsLogicPath(state.path)) continue;
                    allLogicPaths.Add((state.path, label));
                    if (active) requiredLogicPaths.Add((state.path, label));
                }
            }
        }

        var directRoots = DirectLogicRoots(root);

        // Duplicate "mcb logic" roots are always ambiguous whenever the version uses logic paths or requires a logic root.
        if (directRoots.Count > 1 && (requiredLogicPaths.Count > 0 || allLogicPaths.Count > 0 || requireRootWhenLogicExists))
        {
            report.Kind = LogicRootIssueKind.DuplicateRoot;
            report.DuplicatePaths.Add(MCBLogicPrefabService.LogicRootName);
            AddUnique(report.AffectedModes, (requiredLogicPaths.Count > 0 ? requiredLogicPaths : allLogicPaths).Select(p => p.modeLabel));
            report.Title = "Duplicate MCB logic objects";
            report.GuidanceMessage = BuildAmbiguousMessage(report,
                $"Found {directRoots.Count} '{MCBLogicPrefabService.LogicRootName}' objects directly under the avatar.");
            return report;
        }

        if (requiredLogicPaths.Count == 0 && !requireRootWhenLogicExists)
        {
            // Even when enabledOnly finds no required logic path, check if an exclusive option's logic path is duplicated.
            if (directRoots.Count == 1 && config?.options != null)
            {
                foreach (var option in config.options.Where(o => o != null && config.IsExclusive(o)))
                {
                    string label = string.IsNullOrWhiteSpace(option.label) ? option.id : option.label;
                    foreach (var state in option.gameObjects.Where(g => IsLogicPath(g.path)))
                    {
                        if (CountMatches(root, state.path, out _) > 1)
                        {
                            report.Kind = LogicRootIssueKind.DuplicateRoot;
                            AddUnique(report.DuplicatePaths, state.path);
                            AddUnique(report.AffectedModes, label);
                        }
                    }
                }
                if (report.DuplicatePaths.Count > 0)
                {
                    report.Title = "Duplicate MCB logic objects";
                    report.GuidanceMessage = BuildAmbiguousMessage(report,
                        $"Duplicate objects match {FormatList(report.DuplicatePaths)} under '{MCBLogicPrefabService.LogicRootName}'.");
                }
            }
            return report;
        }

        if (directRoots.Count == 0)
        {
            var requiredRelativeSubpaths = requiredLogicPaths
                .Select(p => RelativeUnderLogic(p.path))
                .Where(s => !string.IsNullOrEmpty(s))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var renamed = FindRenamedCandidates(root, requiredRelativeSubpaths);
            AddUnique(report.MissingPaths, requiredLogicPaths.Select(p => p.path));
            AddUnique(report.AffectedModes, requiredLogicPaths.Select(p => p.modeLabel));
            if (renamed.Count > 0)
            {
                report.Kind = LogicRootIssueKind.RenamedRoot;
                AddUnique(report.RenamedCandidates, renamed.Select(t => t.name));
                report.Title = "MCB logic root was renamed";
                report.GuidanceMessage = BuildAmbiguousMessage(report,
                    $"'{MCBLogicPrefabService.LogicRootName}' is missing, but {FormatList(report.RenamedCandidates)} appears to be a renamed logic root.");
                return report;
            }

            report.Kind = LogicRootIssueKind.MissingRoot;
            report.Title = "Missing MCB logic";
            string modesPart = report.AffectedModes.Count > 0 ? $" required by mode {FormatList(report.AffectedModes)}" : string.Empty;
            report.GuidanceMessage =
                $"'{MCBLogicPrefabService.LogicRootName}' is missing from this avatar{modesPart}. " +
                "Open MCB and use Restore MCB logic to restore it from the installed version without overwriting your other avatar edits, then build again.";
            return report;
        }

        // Exactly one direct "mcb logic" root exists: inspect each required path under it.
        foreach (var (path, modeLabel) in requiredLogicPaths)
        {
            int count = CountMatches(root, path, out _);
            if (count == 0)
            {
                AddUnique(report.MissingPaths, path);
                AddUnique(report.AffectedModes, modeLabel);
            }
            else if (count > 1)
            {
                AddUnique(report.DuplicatePaths, path);
                AddUnique(report.AffectedModes, modeLabel);
            }
        }

        if (report.DuplicatePaths.Count > 0)
        {
            report.Kind = LogicRootIssueKind.DuplicateRoot;
            report.Title = "Duplicate MCB logic objects";
            report.GuidanceMessage = BuildAmbiguousMessage(report,
                $"Multiple objects match {FormatList(report.DuplicatePaths)} inside '{MCBLogicPrefabService.LogicRootName}'.");
            return report;
        }

        if (report.MissingPaths.Count > 0)
        {
            report.Kind = LogicRootIssueKind.MissingTargets;
            report.Title = "Incomplete MCB logic";
            string modesPart = report.AffectedModes.Count > 0 ? $" for mode {FormatList(report.AffectedModes)}" : string.Empty;
            report.GuidanceMessage =
                $"Missing required logic object{(report.MissingPaths.Count == 1 ? "" : "s")} {FormatList(report.MissingPaths)}{modesPart}. " +
                "Open MCB and use Restore MCB logic to restore only the missing objects while keeping your edits, then build again.";
            return report;
        }

        return report;
    }

    /// <summary>
    /// Validates enabled mode targets and "mcb logic" health before build. Never bypasses or silently ignores missing
    /// targets on enabled modes; disabled non-active options do not abort the build when their objects are absent.
    /// </summary>
    public static void ValidateForBuild(MyCustomBase owner, Transform root, ModeConfiguration config, ICollection<string> enabledIds)
    {
        if (root == null || config?.options == null || config.options.Count == 0) return;

        var logicReport = Inspect(root, config, enabledIds, enabledOnly: true);
        if (!logicReport.IsOk)
            throw new AvatarProblemException(logicReport.GuidanceMessage);

        ModeService.ValidateTargets(root, config, enabledIds);
    }

    /// <summary>Resolves the installed version's logic prefab from the local MCB version store.</summary>
    public static GameObject ResolveInstalledLogicPrefab(MyCustomBase owner, out bool needsImport)
    {
        needsImport = false;
        if (owner == null || owner.appliedCustomBaseAssetId <= 0) return null;
        var version = owner.appliedCustomBaseVersion;
        if (version == null || version.assetId <= 0)
        {
            version = new CustomBaseVersion
            {
                assetId = owner.appliedCustomBaseAssetId,
                version = owner.appliedCustomBaseVersionString,
            };
        }

        string path = FileManagerService.VersionLogicPrefabPath(version, out needsImport);
        if (!string.IsNullOrEmpty(path))
        {
            var loaded = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (loaded != null) return loaded;
        }

        string packagePath = MCBUtils.GetLogicPackagePath(version);
        var prepared = FileManagerService.PreparedLogicPrefab(packagePath);
        if (prepared != null) return prepared;

        string folder = MCBUtils.GetVersionDataPath(version);
        string fallback = MCBUtils.GetLogicPrefabPath(folder);
        return string.IsNullOrEmpty(fallback) ? null : AssetDatabase.LoadAssetAtPath<GameObject>(fallback);
    }

    /// <summary>
    /// Targeted restoration of missing "mcb logic" root or missing required child objects from the installed version's
    /// logic prefab. Preserves existing user edits and leaves the avatar completely untouched on refusal or ambiguity.
    /// </summary>
    public static LogicRepairResult RestoreMissingLogic(
        MyCustomBase owner,
        GameObject logicPrefabOverride = null,
        Transform rootOverride = null,
        bool allowRepair = true)
    {
        var result = new LogicRepairResult();
        if (owner == null || owner.appliedCustomBaseAssetId <= 0)
        {
            result.Refused = true;
            result.Message = "No MCB custom base version is applied to this avatar.";
            return result;
        }

        var root = rootOverride != null ? rootOverride : AvatarPaths.Root(owner);
        var report = Inspect(owner, root, enabledOnly: false);
        result.AffectedModes.AddRange(report.AffectedModes);

        if (report.IsOk)
        {
            result.AlreadyHealthy = true;
            result.Message = $"'{MCBLogicPrefabService.LogicRootName}' is already intact.";
            return result;
        }

        if (!allowRepair || report.IsAmbiguous)
        {
            result.Refused = true;
            result.Ambiguous = report.IsAmbiguous;
            result.Message = report.GuidanceMessage;
            return result;
        }

        bool needsImport = false;
        var logicPrefab = logicPrefabOverride != null ? logicPrefabOverride : ResolveInstalledLogicPrefab(owner, out needsImport);
        if (logicPrefab == null)
        {
            result.Refused = true;
            result.NeedsPackageImport = needsImport;
            result.Message = needsImport
                ? "The installed version's logic package needs to be imported before MCB can restore missing logic objects."
                : "Could not find the installed version's logic prefab locally. Re-download or re-apply the version in MCB.";
            return result;
        }

        // Verify the source logic prefab actually contains every missing path before mutating the avatar.
        var missingInPrefab = new List<string>();
        foreach (string path in report.MissingPaths)
        {
            string relative = RelativeUnderLogic(path);
            if (!string.IsNullOrEmpty(relative) && FindRelative(logicPrefab.transform, relative) == null)
                missingInPrefab.Add(path);
        }
        if (missingInPrefab.Count > 0)
        {
            result.Refused = true;
            result.Message = $"The installed version's logic prefab does not contain {FormatList(missingInPrefab)}. The avatar was left unchanged.";
            return result;
        }

        Undo.IncrementCurrentGroup();
        int undoGroup = Undo.GetCurrentGroup();
        Undo.SetCurrentGroupName("Restore MCB logic");
        try
        {
            if (report.Kind == LogicRootIssueKind.MissingRoot)
            {
                GameObject instance = PrefabUtility.IsPartOfPrefabAsset(logicPrefab)
                    ? (GameObject)PrefabUtility.InstantiatePrefab(logicPrefab, root)
                    : UnityEngine.Object.Instantiate(logicPrefab, root);
                instance.name = MCBLogicPrefabService.LogicRootName;
                Undo.RegisterCreatedObjectUndo(instance, "Restore MCB logic");
                result.RestoredPaths.Add(MCBLogicPrefabService.LogicRootName);
                foreach (string path in report.MissingPaths)
                    AddUnique(result.RestoredPaths, path);
            }
            else if (report.Kind == LogicRootIssueKind.MissingTargets)
            {
                var existingLogicRoot = DirectLogicRoots(root).Single();
                foreach (string path in report.MissingPaths)
                {
                    string relative = RelativeUnderLogic(path);
                    if (string.IsNullOrEmpty(relative)) continue;
                    string restored = RestoreMissingSubtree(existingLogicRoot, logicPrefab.transform, relative);
                    if (restored != null) AddUnique(result.RestoredPaths, AvatarPaths.LogicPrefix + restored);
                }
            }

            if (owner.appliedCustomization?.modes?.options != null && owner.appliedCustomization.modes.options.Count > 0)
                ModeService.Apply(owner);

            Undo.CollapseUndoOperations(undoGroup);
            Undo.IncrementCurrentGroup();
        }
        catch (Exception)
        {
            Undo.CollapseUndoOperations(undoGroup);
            Undo.RevertAllDownToGroup(undoGroup);
            throw;
        }

        result.Repaired = true;
        result.Message = $"Restored {FormatList(result.RestoredPaths)} from the installed version while keeping your other edits.";
        return result;
    }

    private static string RestoreMissingSubtree(Transform targetLogicRoot, Transform sourceLogicRoot, string relativePath)
    {
        string[] segments = relativePath.Split('/');
        Transform targetParent = targetLogicRoot;
        Transform sourceParent = sourceLogicRoot;
        string prefix = string.Empty;

        for (int i = 0; i < segments.Length; i++)
        {
            string segment = segments[i];
            var targetMatch = DirectChild(targetParent, segment);
            var sourceMatch = DirectChild(sourceParent, segment);
            if (sourceMatch == null) return null;

            string currentRelative = string.IsNullOrEmpty(prefix) ? segment : prefix + "/" + segment;
            if (targetMatch == null)
            {
                var clone = UnityEngine.Object.Instantiate(sourceMatch.gameObject, targetParent);
                clone.name = sourceMatch.name;
                Undo.RegisterCreatedObjectUndo(clone, "Restore MCB logic");
                return currentRelative;
            }

            targetParent = targetMatch;
            sourceParent = sourceMatch;
            prefix = currentRelative;
        }

        return null;
    }

    internal static List<Transform> DirectLogicRoots(Transform avatarRoot)
    {
        var matches = new List<Transform>();
        if (avatarRoot == null) return matches;
        for (int i = 0; i < avatarRoot.childCount; i++)
        {
            var child = avatarRoot.GetChild(i);
            if (child != null && string.Equals(child.name, MCBLogicPrefabService.LogicRootName, StringComparison.Ordinal))
                matches.Add(child);
        }
        return matches;
    }

    private static List<Transform> FindRenamedCandidates(Transform avatarRoot, List<string> requiredRelativeSubpaths)
    {
        var candidates = new List<Transform>();
        if (avatarRoot == null) return candidates;
        for (int i = 0; i < avatarRoot.childCount; i++)
        {
            var child = avatarRoot.GetChild(i);
            if (child == null || string.Equals(child.name, MCBLogicPrefabService.LogicRootName, StringComparison.Ordinal)) continue;
            if (LooksLikeRenamedLogicRoot(child, requiredRelativeSubpaths))
                candidates.Add(child);
        }
        return candidates;
    }

    private static bool LooksLikeRenamedLogicRoot(Transform child, List<string> requiredRelativeSubpaths)
    {
        string name = child.name ?? string.Empty;
        if (string.Equals(name, MCBLogicPrefabService.LogicRootName, StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith(MCBLogicPrefabService.LogicRootName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, McbAvatarChecks.OldLogicName, StringComparison.OrdinalIgnoreCase))
            return true;

        if (PrefabUtility.IsPartOfPrefabInstance(child.gameObject))
        {
            string prefabPath = MCBUtils.ToUnityPath(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(child.gameObject) ?? string.Empty);
            if (prefabPath.StartsWith(MCBUtils.ASSETS_BASE_FOLDER + "/", StringComparison.OrdinalIgnoreCase) &&
                prefabPath.IndexOf("logic", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
        }

        if (DirectChild(child, MCBLogicPrefabService.TargetBonesName) != null)
            return true;

        if (requiredRelativeSubpaths != null)
        {
            foreach (string relative in requiredRelativeSubpaths)
                if (FindRelative(child, relative) != null) return true;
        }

        return false;
    }

    private static int CountMatches(Transform root, string path, out string failingSegment)
    {
        failingSegment = null;
        if (root == null || string.IsNullOrEmpty(path)) return 0;
        var current = new List<Transform> { root };
        foreach (string segment in path.Split('/'))
        {
            var next = new List<Transform>();
            foreach (var parent in current)
            {
                for (int i = 0; i < parent.childCount; i++)
                {
                    var child = parent.GetChild(i);
                    if (child != null && string.Equals(child.name, segment, StringComparison.Ordinal))
                        next.Add(child);
                }
            }
            if (next.Count != 1)
            {
                failingSegment = segment;
                return next.Count;
            }
            current = next;
        }
        return current.Count;
    }

    private static Transform DirectChild(Transform parent, string name)
    {
        if (parent == null) return null;
        for (int i = 0; i < parent.childCount; i++)
        {
            var child = parent.GetChild(i);
            if (child != null && string.Equals(child.name, name, StringComparison.Ordinal)) return child;
        }
        return null;
    }

    private static Transform FindRelative(Transform root, string relativePath)
    {
        if (root == null || string.IsNullOrEmpty(relativePath)) return null;
        var current = root;
        foreach (string segment in relativePath.Split('/'))
        {
            current = DirectChild(current, segment);
            if (current == null) return null;
        }
        return current;
    }

    private static string RelativeUnderLogic(string path)
    {
        if (string.IsNullOrEmpty(path) || !path.StartsWith(AvatarPaths.LogicPrefix, StringComparison.Ordinal)) return null;
        return path.Substring(AvatarPaths.LogicPrefix.Length);
    }

    private static string BuildAmbiguousMessage(LogicRootReport report, string detail)
    {
        string modesPart = report.AffectedModes.Count > 0
            ? $" Affected mode{(report.AffectedModes.Count == 1 ? "" : "s")}: {FormatList(report.AffectedModes)}."
            : string.Empty;
        return $"{detail}{modesPart} MCB cannot safely guess which object to keep, so the avatar was left unchanged. " +
               $"Rename or remove the extra object so there is exactly one '{MCBLogicPrefabService.LogicRootName}' directly under the avatar, then build again.";
    }

    private static string FormatList(IEnumerable<string> items) =>
        string.Join(", ", items.Select(i => "'" + i + "'"));

    private static void AddUnique(List<string> list, string value)
    {
        if (!string.IsNullOrEmpty(value) && !list.Contains(value)) list.Add(value);
    }

    private static void AddUnique(List<string> list, IEnumerable<string> values)
    {
        foreach (string value in values) AddUnique(list, value);
    }
}
#endif
