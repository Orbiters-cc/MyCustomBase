#if UNITY_EDITOR
using System;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

public partial class CreatorModeModule
{
    [Serializable]
    private class WindowDraft
    {
        public int major, minor, patch;
        public Scope scope;
        public string title, changelog, parentVersion, parentDefault;
    }

    internal string SaveWindowDraft()
    {
        if (compatibleParentVersions == null) PopulateParentVersionDropdown();
        return JsonUtility.ToJson(new WindowDraft {
            major = newVersionMajor, minor = newVersionMinor, patch = newVersionPatch,
            scope = newVersionScope, title = newVersionTitle, changelog = newChangelog,
            parentVersion = selectedParentVersionObject?.version, parentDefault = selectedParentVersionObject?.defaultAviVersion });
    }

    internal void LoadWindowDraft(string json)
    {
        if (string.IsNullOrEmpty(json)) return;
        var draft = JsonUtility.FromJson<WindowDraft>(json);
        PopulateParentVersionDropdown();
        newVersionMajor = draft.major; newVersionMinor = draft.minor; newVersionPatch = draft.patch;
        newVersionScope = draft.scope; newVersionTitle = draft.title; newChangelog = draft.changelog;
        var parent = compatibleParentVersions.FirstOrDefault(v => v.version == draft.parentVersion && v.defaultAviVersion == draft.parentDefault);
        if (parent != null) { selectedParentVersionObject = parent; selectedParentVersionIndex = compatibleParentVersions.IndexOf(parent); }
    }

    private void BuildSuccessUIToolkit()
    {
        session.LoadUnsubmittedVersions();
        var pending = session.unsubmittedVersions.Where(v => v != null && v.assetId == Asset.id)
            .OrderByDescending(v => session.ParseVersion(v.version)).ToList();
        var built = pending.FirstOrDefault(v => v.version == creatorWindow.builtVersion && v.defaultAviVersion == creatorWindow.builtDefaultVersion);
        var heading = new Label(built != null ? "Version built successfully" : "Build complete");
        heading.AddToClassList("mcb-build-success__title");
        creatorRoot.Add(heading);
        var description = new Label(built != null
            ? $"Version {built.version} is saved locally and ready to upload."
            : $"Version {creatorWindow.builtVersion} is no longer awaiting upload.");
        description.AddToClassList("mcb-build-success__description");
        creatorRoot.Add(description);
        if (built != null)
        {
            // Upload publishes from here without the form: what it will send about the base is shown here too.
            var stats = BuiltStatsNotice(built);
            if (stats.HasValue)
            {
                var box = CreateHelpBox(stats.Value.text, stats.Value.type);
                box.AddToClassList("mcb-build-success__stats");
                creatorRoot.Add(box);
            }
            var upload = CreateSavedBuildUploadButton(built, ReplacedBy(built) != null ? $"Replace version {built.version}" : $"Upload version {built.version}");
            upload.AddToClassList("mcb-build-success__upload");
            creatorRoot.Add(upload);
        }
        var create = CreateTextButton("Create new version", null, () =>
        {
            creatorWindow.showBuildSuccess = false;
            ClearBuiltPendingVersion();
            newVersionTitle = ""; newChangelog = "";
            previouslySelectedVersion = SelectedVersionOfOwnAsset();
            PopulateParentVersionDropdown();
            var latest = session.GetAllVersions(Asset).Concat(pending).OrderByDescending(v => session.ParseVersion(v.version)).FirstOrDefault();
            SetDefaultVersionNumbers(latest);
            RefreshUIToolkit();
        });
        create.SetEnabled(!session.isSubmitting);
        create.AddToClassList("mcb-build-success__create");
        creatorRoot.Add(create);
        creatorRoot.Add(CreateSectionLabel("Unpublished versions"));
        if (pending.Count == 0) creatorRoot.Add(CreateMutedLabel("All saved versions for this asset have been uploaded."));
        foreach (var version in pending)
        {
            var row = CreateCreatorRow();
            row.AddToClassList("mcb-build-success__row");
            var label = new Label(version.version + "  " + version.title);
            label.AddToClassList("mcb-build-success__version");
            row.Add(label);
            row.Add(CreateSavedBuildUploadButton(version, ReplacedBy(version) != null ? "Replace " + version.version : "Upload"));
            creatorRoot.Add(row);
        }
        if (!string.IsNullOrEmpty(session.submitError))
            creatorRoot.Add(CreateHelpBox(session.submitError, HelpBoxMessageType.Error));
    }

    /// <summary>The base stats a saved build will send, or why it sends none, as the success page shows it.</summary>
    internal static (string text, HelpBoxMessageType type)? BuiltStatsNotice(CustomBaseVersion built)
    {
        string text = CustomBaseStatsService.FormatPublishPreview(built, out var type);
        if (string.IsNullOrWhiteSpace(text)) return null;
        // One figure per line: the page is narrower than the form's preview line.
        return (text.Replace("Base stats to send: ", "Base stats to send:\n").Replace("  |  ", "\n"), type);
    }

    // A build with the number of the asset's latest published version replaces it, once the creator confirms.
    private Button CreateSavedBuildUploadButton(CustomBaseVersion version, string label)
    {
        bool replace = ReplacedBy(version) != null;
        var button = CreateTextButton(session.isSubmitting ? "Uploading…" : label, replace
            ? "Publish this saved build in place of the published version " + version.version + "."
            : "Upload this saved build without rebuilding it.", () =>
        {
            if (session.isSubmitting) return;
            if (replace && !VersionPublisher.ConfirmReplacement(version)) return;
            EditorCoroutineUtility.StartCoroutineOwnerless(UploadUnsubmittedVersionCoroutine(version, replace));
            RefreshUIToolkit();
        });
        button.AddToClassList("mcb-button--primary");
        button.SetEnabled(!session.isSubmitting);
        return button;
    }
}
#endif
