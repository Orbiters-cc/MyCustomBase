#if UNITY_EDITOR
using System.Linq;
using Orbiters.Toolkit.Editor;
using Orbiters.Toolkit.Editor.Animations;
using Orbiters.Toolkit.Editor.VRChat;
using UnityEditor;
using UnityEngine;

/// <summary>
/// MCB's face tracking card. With a version of a custom base on the avatar, face tracking made for the previous body (<see
/// cref="FaceTrackingFit.Of"/>: the verdict My Avatar's face tracking card shows too, with the same numbers) is said at the
/// top of MCB's window, read from the avatar as it is: after an install, and again whenever the window opens (after Unity
/// restarted too) while it holds. Its button replaces it through My Avatar (Toolkit's <see cref="AvatarFaceTracking"/>) in one
/// click when nothing needs the person's say; otherwise My Avatar's card opens and asks. Once replaced, a calm confirmation
/// says what to do next, with an Undo. Face tracking a migration took out with an older release's setup (it was made for
/// the previous body) is said the same way once a version is on, with a button that sets face tracking up for this body.
/// </summary>
internal static class FaceTrackingCard
{
    internal const string Title = "Face tracking", DoneTitle = "Face tracking for this body";

    /// <summary>
    /// Shows the card for the session's avatar when its face tracking was made for another body; <paramref name="report"/>
    /// (after an install) says so in the Console and the issue reports too.
    /// </summary>
    internal static void Show(McbSession session, bool report = false)
    {
        var target = session?.customBaseTarget;
        var warnings = session?.warningsModule;
        if (target == null || warnings == null || target.appliedCustomBaseAssetId == 0) return;
        var root = MCBReFitIntegration.Root(target);
        if (root == null) return;
        var fit = FaceTrackingFit.Of(root);
        if (fit != null && fit.ForAnotherBody)
        {
            warnings.ClearTitled(Title, DoneTitle);
            warnings.Add(Warning(session, root.gameObject, fit));
            if (report) MCBLogger.LogWarning("[MCB] Face tracking: " + Said(fit, root, Body(target)) + " Not on " + Body(target) + ": " + string.Join(", ", fit.Missing) + ".");
            return;
        }
        if (!TakenOut(target, root.gameObject)) return;
        warnings.ClearTitled(Title, DoneTitle);
        warnings.Add(SetUp(session, root.gameObject));
        if (report) MCBLogger.LogWarning("[MCB] Face tracking: " + TakenOutSaid(target) + " The avatar has no face tracking now.");
    }

    // A migration took the release's own face tracking out with its setup, and the avatar has none since.
    private static bool TakenOut(MyCustomBase target, GameObject avatar) =>
        target != null && avatar != null && target.legacyOriginal != null && target.legacyOriginal.migrated && target.legacyOriginal.faceTrackingTakenOut
        && FaceTrackingSetups.Find(avatar.transform).Count == 0;

    // "Ultinova V1's face tracking was made for the previous body, so it came out with the rest of Ultinova V1's setup."
    private static string TakenOutSaid(MyCustomBase target)
    {
        string release = string.IsNullOrWhiteSpace(target.legacyOriginal?.label) ? "The old release" : target.legacyOriginal.label;
        return release + "'s face tracking was made for the previous body, so it came out with the rest of " + release + "'s setup.";
    }

    private static WarningsModule.WarningEntry SetUp(McbSession session, GameObject avatar)
    {
        var target = session.customBaseTarget;
        bool canSetUp = AvatarFaceTracking.CanReplace;
        return new WarningsModule.WarningEntry
        {
            type = MessageType.Warning, title = Title,
            message = TakenOutSaid(target) + " The face doesn't move while you're tracked. " +
                      (canSetUp ? "Set up VRChat face tracking made for this body; it uses none of the avatar's parameter memory."
                          : "Install My Avatar from the Orbiters gallery to set it up in one click."),
            actionText = canSetUp ? "Set up face tracking" : null,
            action = canSetUp ? () => Replace(session, avatar) : (System.Action)null,
            stillApplies = () => TakenOut(session.customBaseTarget, avatar),
            watches = avatar,
        };
    }

    // The body as the person bought it ("Ultirex"), else "this body".
    private static string Body(MyCustomBase target) => target != null && !string.IsNullOrWhiteSpace(target.appliedCustomBaseName) ? target.appliedCustomBaseName : "this body";

    // "“FT_Debug” was made for the previous body: 60 of the 69 face shapes it moves aren't on Ultirex."
    private static string Said(FaceTrackingFit fit, Transform root, string body) =>
        (fit.Setup == root.gameObject ? "This avatar's own face tracking" : "“" + fit.Setup.name + "”") + " was made for the previous body: " +
        fit.MissingShapes + " of the " + fit.Shapes + " face " + (fit.Shapes == 1 ? "shape" : "shapes") + " it moves " + (fit.MissingShapes == 1 ? "isn't" : "aren't") + " on " + body + ".";

    private static WarningsModule.WarningEntry Warning(McbSession session, GameObject avatar, FaceTrackingFit fit)
    {
        string body = Body(session.customBaseTarget);
        bool canReplace = AvatarFaceTracking.CanReplace;
        var entry = new WarningsModule.WarningEntry
        {
            type = MessageType.Warning, title = Title,
            message = Said(fit, avatar.transform, body) + " Most of the face stays still while you're tracked. " +
                      (canReplace ? "Replace it with VRChat face tracking made for this body; the old one stays in your scene, left out of uploads."
                          : "Install My Avatar from the Orbiters gallery to replace it in one click, or go back to the original base."),
            details = "Shapes it moves that " + body + " doesn't have: " + string.Join(", ", fit.Missing) + ".",
            actionText = canReplace ? "Replace face tracking" : null,
            action = canReplace ? () => Replace(session, avatar) : (System.Action)null,
            stillApplies = () => Holds(avatar),
            watches = avatar,
        };
        return entry;
    }

    // Still made for another body (checked after each change to the avatar: Undo brings it back).
    private static bool Holds(GameObject avatar) => avatar != null && FaceTrackingFit.Of(avatar.transform)?.ForAnotherBody == true;

    private static void Replace(McbSession session, GameObject avatar)
    {
        var result = AvatarFaceTracking.Replace(avatar);
        // Not replaced: My Avatar's card is open and asks (a download, a review); the card stays until it is done.
        if (result == null || !result.Replaced) return;
        var step = UndoStep.Last();
        var warnings = session.warningsModule;
        warnings.ClearTitled(DoneTitle);
        warnings.Add(Done(session, avatar, result, step));
        warnings.Recheck();
    }

    private static WarningsModule.WarningEntry Done(McbSession session, GameObject avatar, AvatarFaceTrackingReplace result, UndoStep step)
    {
        string body = Body(session.customBaseTarget);
        var old = result.LeftOut.Where(o => o != null).Select(o => "“" + o.name + "”").ToList();
        string kept = old.Count == 0 ? "" : " " + string.Join(" and ", old) + (old.Count == 1 ? " stays" : " stay") + " in your scene, left out of uploads.";
        var entry = new WarningsModule.WarningEntry
        {
            type = MessageType.Info, title = DoneTitle,
            message = "Face tracking now uses VRChat's built-in face tracking, set up for " + body + "'s face." + kept +
                      " Next: upload the avatar, then turn on face tracking in VRChat to see it move.",
            // Shown while it holds: Undo brings the warning back instead, Redo this.
            stillApplies = () => avatar != null && !Holds(avatar) && !TakenOut(session.customBaseTarget, avatar),
            watches = avatar,
        };
        entry.more.Add(("Undo", () =>
        {
            // Only while the replace is the last step: an Undo then would take back something else.
            if (step.Revert()) session.warningsModule.Recheck();
            else AvatarFaceTracking.ShowReplace(avatar);
        }));
        entry.more.Add(("Open in My Avatar", () => AvatarFaceTracking.ShowReplace(avatar)));
        entry.more.Add(("VRChat face tracking guide", () => Application.OpenURL(AvatarFaceTracking.VrchatGuideUrl)));
        return entry;
    }
}
#endif
