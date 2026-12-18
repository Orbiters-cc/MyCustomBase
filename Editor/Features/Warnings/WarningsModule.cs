#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Orbiters.Toolkit.Editor;

public class WarningsModule
{
    public class WarningEntry
    {
        public MessageType type;
        public string title;
        public string message;
        /// <summary>The warning's own fix, shown as its primary button (null: only OK).</summary>
        public string actionText;
        public System.Action action;
        /// <summary>Quieter buttons after it ("Undo", "Open in My Avatar"), in order.</summary>
        public readonly List<(string text, System.Action action)> more = new List<(string text, System.Action action)>();
        /// <summary>What the message leaves out (every shape name), shown when the pointer rests on it.</summary>
        public string details;
        /// <summary>
        /// Whether the warning holds now: checked after a change to <see cref="watches"/>, it is shown only while it holds,
        /// and comes back when it holds again, until the person presses OK or the next version clears it.
        /// </summary>
        public System.Func<bool> stillApplies;
        /// <summary>The avatar <see cref="stillApplies"/> is about: only a change under it (or to an animation) checks again.</summary>
        public GameObject watches;
        internal bool holds = true;
    }

    private readonly List<WarningEntry> warnings = new List<WarningEntry>();
    /// <summary>The warnings MCB shows now, for callers that drive it without its window (MCP).</summary>
    public IReadOnlyList<WarningEntry> Entries => warnings.FindAll(w => w.holds);

    public event System.Action Changed;

    public void AddWarning(string message, MessageType type = MessageType.Warning, string title = null) => Add(new WarningEntry { message = message, type = type, title = title });

    /// <summary>A warning with its own fix (<see cref="WarningEntry.action"/>) and check (<see cref="WarningEntry.stillApplies"/>).</summary>
    public void Add(WarningEntry entry)
    {
        if (entry == null || string.IsNullOrEmpty(entry.message)) return;
        string message = entry.message, title = entry.title;
        var type = entry.type;

        // The same warning again: it holds now (said again), and checks itself with what it was given this time.
        int same = warnings.FindIndex(w => w.message == message && w.type == type && w.title == title);
        if (same >= 0)
        {
            bool shown = warnings[same].holds;
            warnings[same] = entry;
            Rewatch(0);
            if (!shown) Changed?.Invoke();
            return;
        }

        warnings.Add(entry);
        Rewatch(0);
        Changed?.Invoke();
    }

    // ---- Checking itself ------------------------------------------------------------------------------------------
    // A warning that checks itself is checked once, a moment after the last change under its avatar (an edit, a drag, Undo,
    // Redo) or to an animation asset; nothing is watched once no such warning is left.

    private const double CheckDelay = .3;
    private bool watching, checkQueued;
    private double checkAt;

    /// <summary>Whether a change in the editor is watched now (a warning that checks itself is there).</summary>
    internal bool Watching => watching;

    /// <summary>How many checks ran: a check's closures can share what they read within one (see <see cref="Recheck"/>).</summary>
    public static int Checks { get; private set; }

    private void Watch(bool on)
    {
        if (watching == on) return;
        watching = on;
        if (on)
        {
            Undo.undoRedoPerformed += QueueCheck;
            ObjectChangeEvents.changesPublished += OnChanges;
        }
        else
        {
            Undo.undoRedoPerformed -= QueueCheck;
            ObjectChangeEvents.changesPublished -= OnChanges;
            if (checkQueued) EditorApplication.update -= CheckWhenDue;
            checkQueued = false;
        }
    }

    // Whatever was removed, watching follows what is left; says how many went.
    private int Rewatch(int count)
    {
        Watch(warnings.Exists(w => w.stillApplies != null));
        return count;
    }

    /// <summary>Stops watching (MCB's window closed); <see cref="Resume"/> checks again and watches again.</summary>
    public void Stop() => Watch(false);

    public void Resume()
    {
        Rewatch(0);
        if (watching) QueueCheck();
    }

    private void OnChanges(ref ObjectChangeEventStream stream)
    {
        for (int i = 0; i < stream.length; i++)
            if (Concerns(ref stream, i)) { QueueCheck(); return; }
    }

    private bool Concerns(ref ObjectChangeEventStream stream, int i)
    {
        switch (stream.GetEventType(i))
        {
            case ObjectChangeKind.CreateGameObjectHierarchy: stream.GetCreateGameObjectHierarchyEvent(i, out var created); return Concerns(created.instanceId);
            case ObjectChangeKind.ChangeGameObjectStructureHierarchy: stream.GetChangeGameObjectStructureHierarchyEvent(i, out var hierarchy); return Concerns(hierarchy.instanceId);
            case ObjectChangeKind.ChangeGameObjectStructure: stream.GetChangeGameObjectStructureEvent(i, out var structure); return Concerns(structure.instanceId);
            case ObjectChangeKind.ChangeGameObjectParent:
                stream.GetChangeGameObjectParentEvent(i, out var parent);
                return Concerns(parent.instanceId) || Concerns(parent.previousParentInstanceId) || Concerns(parent.newParentInstanceId);
            case ObjectChangeKind.ChangeGameObjectOrComponentProperties: stream.GetChangeGameObjectOrComponentPropertiesEvent(i, out var properties); return Concerns(properties.instanceId);
            case ObjectChangeKind.DestroyGameObjectHierarchy: stream.GetDestroyGameObjectHierarchyEvent(i, out var destroyed); return Concerns(destroyed.instanceId) || Concerns(destroyed.parentInstanceId);
            case ObjectChangeKind.UpdatePrefabInstances:
                stream.GetUpdatePrefabInstancesEvent(i, out var prefabs);
                foreach (int id in prefabs.instanceIds) if (Concerns(id)) return true;
                return false;
            case ObjectChangeKind.ChangeAssetObjectProperties: stream.GetChangeAssetObjectPropertiesEvent(i, out var asset); return Concerns(asset.instanceId);
            case ObjectChangeKind.CreateAssetObject: stream.GetCreateAssetObjectEvent(i, out var made); return Concerns(made.instanceId);
            case ObjectChangeKind.DestroyAssetObject: return true;
            default: return false;
        }
    }

    private bool Concerns(int instanceId) => Concerns(EditorUtility.InstanceIDToObject(instanceId));

    /// <summary>
    /// Whether a change to <paramref name="changed"/> may change what a warning checks: something under the avatar it watches
    /// (or the avatar gone), or an animation asset (a controller, a clip) its avatar may play.
    /// </summary>
    internal bool Concerns(Object changed)
    {
        foreach (var w in warnings)
        {
            if (w.stillApplies == null) continue;
            if (ReferenceEquals(w.watches, null) || w.watches == null) return true;
        }
        if (changed is AnimationClip || changed is RuntimeAnimatorController || changed is UnityEditor.Animations.BlendTree ||
            changed is UnityEditor.Animations.AnimatorState || changed is UnityEditor.Animations.AnimatorStateMachine) return true;
        var transform = changed is GameObject gameObject ? gameObject.transform : changed is Component component ? component.transform : null;
        return transform != null && warnings.Exists(w => w.stillApplies != null && transform.IsChildOf(w.watches.transform));
    }

    private void QueueCheck()
    {
        checkAt = EditorApplication.timeSinceStartup + CheckDelay;
        if (checkQueued) return;
        checkQueued = true;
        EditorApplication.update += CheckWhenDue;
    }

    private void CheckWhenDue()
    {
        if (EditorApplication.timeSinceStartup < checkAt) return;
        EditorApplication.update -= CheckWhenDue;
        checkQueued = false;
        Recheck();
    }

    /// <summary>
    /// Shows the warnings that hold now and hides those that don't (they come back once they hold again); a warning whose
    /// avatar is gone goes.
    /// </summary>
    public void Recheck()
    {
        Checks++;
        bool changed = Rewatch(warnings.RemoveAll(w => w.stillApplies != null && !ReferenceEquals(w.watches, null) && w.watches == null)) > 0;
        foreach (var w in warnings)
        {
            if (w.stillApplies == null) continue;
            bool holds;
            try { holds = w.stillApplies(); }
            catch (System.Exception) { continue; }
            if (holds == w.holds) continue;
            w.holds = holds;
            changed = true;
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>
    /// Takes the warnings off, except those that check themselves: they are about the avatar (its face tracking after an
    /// install), not about what the window shows.
    /// </summary>
    public void Clear()
    {
        if (Rewatch(warnings.RemoveAll(w => w.stillApplies == null)) == 0) return;
        Changed?.Invoke();
    }
    
    /// <summary>Removes the warnings with one of these titles (what one install said, before the next one).</summary>
    public void ClearTitled(params string[] titles)
    {
        if (titles == null || titles.Length == 0) return;
        if (Rewatch(warnings.RemoveAll(w => System.Array.IndexOf(titles, w.title) >= 0)) > 0)
        {
            Changed?.Invoke();
        }
    }

    public void Clear(string message)
    {
        if (Rewatch(warnings.RemoveAll(w => w.message == message)) > 0)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>The person pressed OK: the warning goes for good.</summary>
    public void Dismiss(WarningEntry entry)
    {
        if (Rewatch(warnings.Remove(entry) ? 1 : 0) > 0) Changed?.Invoke();
    }

    public bool BuildUIToolkit(VisualElement root)
    {
        var shown = Entries;
        if (root == null || shown.Count == 0)
        {
            return false;
        }

        for (int i = shown.Count - 1; i >= 0; i--)
        {
            var entry = shown[i];
            root.Add(CreateWarningElement(entry, () => Dismiss(entry)));
        }

        return true;
    }

    private static VisualElement CreateWarningElement(WarningEntry warning, System.Action dismiss)
    {
        var box = new VisualElement();
        box.AddToClassList("mcb-avatar-helpbox");
        box.AddToClassList(GetHelpBoxClass(warning?.type ?? MessageType.Warning));
        box.AddToClassList("mcb-main-warning");

        var icon = AvatarOptionsModule.CreateOptionLabel(GetIconText(warning?.type ?? MessageType.Warning), 14, FontStyle.Bold, Color.white);
        icon.AddToClassList("mcb-avatar-helpbox__icon");
        icon.style.unityTextAlign = TextAnchor.MiddleCenter;
        box.Add(icon);

        var content = new VisualElement();
        content.AddToClassList("mcb-avatar-helpbox__content");

        if (!string.IsNullOrWhiteSpace(warning?.title))
        {
            var title = AvatarOptionsModule.CreateOptionLabel(warning.title, 12, FontStyle.Bold, Color.white);
            title.AddToClassList("mcb-main-warning__title");
            content.Add(title);
        }

        var message = AvatarOptionsModule.CreateOptionLabel(warning?.message ?? string.Empty, 12, FontStyle.Normal, new Color(0.82f, 0.82f, 0.82f));
        message.AddToClassList("mcb-avatar-helpbox__text");
        if (!string.IsNullOrEmpty(warning?.details)) message.tooltip = warning.details;
        content.Add(message);
        bool fixes = warning?.action != null && !string.IsNullOrEmpty(warning.actionText);
        if (fixes || warning != null && warning.more.Count > 0)
        {
            var actions = new VisualElement();
            actions.AddToClassList("mcb-avatar-helpbox__actions");
            actions.AddToClassList("mcb-avatar-helpbox__actions--pills");
            void Pill(string text, System.Action run, bool primary)
            {
                var button = new Button { text = text };
                button.AddToClassList("mcb-pill");
                if (primary) button.AddToClassList("mcb-pill--primary");
                if (actions.childCount == 0) button.AddToClassList("mcb-pill--first");
                ButtonInteraction.RegisterImmediateClick(button, run);
                actions.Add(button);
            }
            if (fixes) Pill(warning.actionText, warning.action, true);
            foreach (var (text, run) in warning.more) if (run != null) Pill(text, run, false);
            content.Add(actions);
        }
        box.Add(content);

        var button = AvatarOptionsModule.CreateOptionButton("OK", dismiss);
        button.AddToClassList("mcb-main-warning__dismiss");
        box.Add(button);

        return box;
    }

    private static string GetHelpBoxClass(MessageType messageType)
    {
        switch (messageType)
        {
            case MessageType.Error:
                return "mcb-avatar-helpbox--error";
            case MessageType.Info:
                return "mcb-avatar-helpbox--info";
            case MessageType.None:
                return "mcb-avatar-helpbox--none";
            default:
                return "mcb-avatar-helpbox--warning";
        }
    }

    private static string GetIconText(MessageType messageType)
    {
        switch (messageType)
        {
            case MessageType.Error:
                return "x";
            case MessageType.Info:
                return "i";
            case MessageType.None:
                return string.Empty;
            default:
                return "!";
        }
    }
}
#endif
