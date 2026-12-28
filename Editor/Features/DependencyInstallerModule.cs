#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using Orbiters.Toolkit.Editor;
using Orbiters.Toolkit.Editor.Vpm;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

public class DependencyInstallerModule
{
    private readonly MCBEditor editor;
    private VisualElement dependencyRoot;
    private List<VpmDependencyStatus> missingRequiredDependencies = new List<VpmDependencyStatus>();

    public bool HasBlockingRequiredDependencies
    {
        get { return missingRequiredDependencies != null && missingRequiredDependencies.Count > 0; }
    }

    public DependencyInstallerModule(MCBEditor editor)
    {
        this.editor = editor;
    }

    public void Initialize()
    {
        VpmDependencies.StatusChanged += OnDependencyStatusChanged;
        RefreshStatuses();
    }

    public void Dispose()
    {
        disposed = true;
        VpmDependencies.StatusChanged -= OnDependencyStatusChanged;
    }

    public void AttachUIToolkit(VisualElement root)
    {
        dependencyRoot = root;
    }

    public void DetachUIToolkit()
    {
        dependencyRoot = null;
    }

    public void RefreshUIToolkit()
    {
        RefreshStatuses();

        if (dependencyRoot == null)
        {
            return;
        }

        dependencyRoot.Clear();
        dependencyRoot.AddToClassList("mcb-dependencies");

        if (!HasBlockingRequiredDependencies)
        {
            dependencyRoot.style.display = DisplayStyle.None;
            return;
        }

        dependencyRoot.style.display = DisplayStyle.Flex;

        var panel = new VisualElement();
        panel.AddToClassList("mcb-dependencies__panel");
        dependencyRoot.Add(panel);

        var eyebrow = new Label("missing required dependencies");
        eyebrow.AddToClassList("mcb-dependencies__eyebrow");
        panel.Add(eyebrow);

        var title = new Label(BuildTitle());
        title.AddToClassList("mcb-dependencies__title");
        panel.Add(title);

        var body = new Label("Install the required VPM packages to continue. MCB will add the configured repositories if they are missing, then resolve the project packages.");
        body.AddToClassList("mcb-dependencies__body");
        panel.Add(body);

        var list = new VisualElement();
        list.AddToClassList("mcb-dependencies__list");
        panel.Add(list);

        foreach (var dependency in missingRequiredDependencies)
        {
            list.Add(CreateDependencyRow(dependency));
        }

        var actionRow = new VisualElement();
        actionRow.AddToClassList("mcb-dependencies__actions");
        panel.Add(actionRow);

        var installButton = new Button
        {
            text = VpmDependencies.IsInstalling
                ? "Installing..."
                : VpmDependencies.InstallLabel(missingRequiredDependencies)
        };
        installButton.SetEnabled(!VpmDependencies.IsInstalling);
        ButtonInteraction.RegisterImmediateClick(installButton, () =>
        {
            installButton.text = "Installing...";
            installButton.SetEnabled(false);
            // Installing blocks the editor: let the pressed state paint first.
            installButton.schedule.Execute(InstallMissingRequiredDependencies).StartingIn(40);
        });
        installButton.AddToClassList("mcb-button");
        installButton.AddToClassList("mcb-button--primary");
        installButton.AddToClassList("mcb-dependencies__install-button");
        actionRow.Add(installButton);
    }

    // The last answer, shown while the project's packages are read again (on a worker).
    private static List<VpmDependencyStatus> lastMissing = new List<VpmDependencyStatus>();
    private bool waiting, disposed;
    // Whether nothing was missing at the last answer, kept over script reloads: only an editor session's first look has none.
    private const string CompleteKey = "MCB.DependenciesComplete";

    // The answer stands until the project's packages change: one removed since must be seen before anything runs.
    [InitializeOnLoadMethod]
    private static void ForgetOnPackageChange() => UnityEditor.PackageManager.Events.registeredPackages += _ => SessionState.EraseBool(CompleteKey);

    /// <summary>The packages have not been read yet since the editor started or they changed: nothing runs before the answer.</summary>
    public bool IsChecking { get; private set; }

    private void RefreshStatuses()
    {
        var ready = VpmDependencies.PrepareAsync();
        if (ready.IsCompleted) Answered();
        else
        {
            IsChecking = lastMissing.Count == 0 && !SessionState.GetBool(CompleteKey, false);
            if (!waiting) WaitFor(ready);
        }
        missingRequiredDependencies = lastMissing;
    }

    private void Answered()
    {
        lastMissing = McbDependencies.Vpm.MissingRequired();
        SessionState.SetBool(CompleteKey, lastMissing.Count == 0);
        IsChecking = false;
    }

    private async void WaitFor(System.Threading.Tasks.Task ready)
    {
        waiting = true;
        try { await ready; }
        // The statuses say what could not be read.
        catch (Exception) { }
        finally { waiting = false; }
        if (disposed) return;
        var before = missingRequiredDependencies.Select(d => d.Id + d.Error).ToList();
        bool checking = IsChecking;
        Answered();
        if (!checking && before.SequenceEqual(lastMissing.Select(d => d.Id + d.Error))) return;
        RefreshUIToolkit();
        editor.RequestRefresh(McbViewParts.All);
    }

    private string BuildTitle()
    {
        if (missingRequiredDependencies == null || missingRequiredDependencies.Count == 0)
        {
            return "MCB is ready";
        }

        if (missingRequiredDependencies.Count == 1)
        {
            return "MCB needs " + missingRequiredDependencies[0].DisplayName + " before it can run";
        }

        return "MCB needs required packages before it can run";
    }

    private static VisualElement CreateDependencyRow(VpmDependencyStatus dependency)
    {
        var row = new VisualElement();
        row.AddToClassList("mcb-dependencies__row");

        var marker = new VisualElement();
        marker.AddToClassList("mcb-dependencies__marker");
        row.Add(marker);

        var text = new VisualElement();
        text.AddToClassList("mcb-dependencies__row-text");
        row.Add(text);

        var name = new Label(dependency.DisplayName);
        name.AddToClassList("mcb-dependencies__name");
        text.Add(name);

        string detailText = dependency.Id;
        if (!string.IsNullOrWhiteSpace(dependency.VersionRange))
        {
            detailText += " " + dependency.VersionRange;
        }

        if (!string.IsNullOrWhiteSpace(dependency.InstalledVersion))
        {
            detailText += " (installed " + dependency.InstalledVersion + ")";
        }

        var detail = new Label(detailText);
        detail.AddToClassList("mcb-dependencies__detail");
        text.Add(detail);

        return row;
    }

    private void InstallMissingRequiredDependencies()
    {
        var result = McbDependencies.Vpm.InstallMissingRequired();
        if (!result.Success)
        {
            EditorUtility.DisplayDialog("Install Required Dependencies Failed", result.ErrorMessage, "Ok");
        }
        else
        {
            EditorUtility.DisplayDialog(
                "Required Dependencies Installed",
                "The required packages were installed. Unity may reload assemblies before MCB becomes available.",
                "Ok");
        }

        EditorApplication.delayCall += () =>
        {
            RefreshUIToolkit();
            editor.RequestRefresh(McbViewParts.All);
            editor.Repaint();
        };
    }

    private void OnDependencyStatusChanged()
    {
        EditorApplication.delayCall += () =>
        {
            RefreshUIToolkit();
            editor.RequestRefresh(McbViewParts.All);
            editor.Repaint();
        };
    }
}
#endif
