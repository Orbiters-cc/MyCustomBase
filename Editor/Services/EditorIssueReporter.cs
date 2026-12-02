#if UNITY_EDITOR
using Orbiters.Toolkit.Editor;
using UnityEditor;

/// <summary>
/// MCB's diagnostics: what MCB's own logger reports (<see cref="MCBLogger.IssueLogged"/>, whether or not it also logs to
/// the Console), sent by Orbiters Toolkit's shared reporter, which masks and bounds it; MCB's logs below the level sent
/// only join the reporter's trail (<see cref="MCBLogger.IssueNoted"/>, without a stack trace). MCB's code has no
/// namespace of its own, so its logger feeds the reporter instead of the Console being read.
/// Sent until the person turns it off (Enzo, 2026-11-14: opt-in since 1.7.5 brought no report at all, and a buyer's
/// failed install could only be found through Discord). Nothing leaves before MCB's inspector has shown the Toolkit's
/// notice once on this computer (OrbitersIssueReporter.NoticeShown, DiagnosticsNotice), unless the person already chose.
/// </summary>
[InitializeOnLoad]
public static class EditorIssueReporter
{
    internal static IssueReporterOptions Options() => new IssueReporterOptions
    {
        ToolName = "MCB",
        SettingsKey = "MCB",
        PackageName = "orbiters.mcb",
        // Connected only while sharing. From the level sent MCBLogger takes a stack trace for each log it hands over;
        // below it, the log only joins the trail, without one.
        Feed = (reporter, on) =>
        {
            MCBLogger.IssueLogged -= reporter.Submit;
            MCBLogger.IssueNoted -= reporter.Note;
            MCBLogger.IssueMinLevel = reporter.MinSeverityLevel;
            if (!on) return;
            MCBLogger.IssueLogged += reporter.Submit;
            MCBLogger.IssueNoted += reporter.Note;
        },
        Endpoint = () => MCBUtils.getApiUrl(scope: "bugs"),
        // Not while MCB knows the server is unreachable (the reporter itself waits until the person was told).
        CanSend = () => !MCBConnectivityMonitor.HasCompleted || MCBConnectivityMonitor.CanReachServer
    };

    internal static readonly OrbitersIssueReporter Reporter = OrbitersIssueReporter.Register(Options());

    static EditorIssueReporter()
    {
    }

    public static bool ShareIssueLogs
    {
        get => Reporter.ShareIssueLogs;
        set => Reporter.ShareIssueLogs = value;
    }

    /// <summary>1 Info, 2 Warning, 3 Error, 4 Exception.</summary>
    public static int MinSeverityLevel
    {
        get => Reporter.MinSeverityLevel;
        set
        {
            Reporter.MinSeverityLevel = value;
            MCBLogger.IssueMinLevel = Reporter.MinSeverityLevel;
        }
    }

    /// <summary>What sharing sends, for the settings' tooltip.</summary>
    public static string ConsentText => Reporter.ConsentText;

    /// <summary>Whether the person turned sharing on or off themselves on this computer.</summary>
    public static bool HasChoice => Reporter.HasChoice;

    /// <summary>Reads the settings again (another editor may have changed them).</summary>
    public static void RefreshListener()
    {
        Reporter.Refresh();
        MCBLogger.IssueMinLevel = Reporter.MinSeverityLevel;
    }
}
#endif
