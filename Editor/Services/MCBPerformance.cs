#if UNITY_EDITOR
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;

public static partial class MCBPerformance
{
    const string PreferencePrefix = "MCB.Performance.";
    static McbSession owner;
    static MCBPerformanceProfile profile;
    static Task<MCBPerformanceProfile> calibration;
    static CancellationTokenSource cancellation;
    static readonly ConcurrentQueue<object> reports = new ConcurrentQueue<object>();
    static Task reportTask;
    static string apiUrl, token, preferenceKey, calibrationKey, environment, clientId, unityVersion, platform;
    static int cores, memoryGB;
    static double nextAttempt;
    // The editor host's tick, from the first MCB Inspector of this script session on (nothing runs before: with no owner
    // every tick only found MCB busy).
    static IDisposable ticking;
    public static string Status { get; private set; } = "Waiting for MCB";
    /// <summary>What MCB's card about error reports says about the measurements.</summary>
    internal const string NoticeText = "It also measures how fast this computer unpacks and downloads, to choose the fastest version download " +
        "(a 25 MB test, up to 125 MB on a fast line, at most once a day), and shares the timings.";
    // The card's answer also decides about the measurements (nothing is measured or shared before it); their own switches,
    // once used, decide alone.
    internal static bool Agreed(bool answered, bool sharing) => answered && sharing;
    static bool AgreedOnCard => Agreed(EditorIssueReporter.HasChoice, EditorIssueReporter.ShareIssueLogs);
    public static bool Enabled { get => EditorPrefs.GetBool(PreferencePrefix + "Enabled", AgreedOnCard); set { EditorPrefs.SetBool(PreferencePrefix + "Enabled", value); if (!value) PauseForeground(); } }
    public static bool ShareMeasurements { get => EditorPrefs.GetBool(PreferencePrefix + "Share", AgreedOnCard); set { EditorPrefs.SetBool(PreferencePrefix + "Share", value); if (!value) while (reports.TryDequeue(out _)) { } } }

    static MCBPerformance()
    {
        AssemblyReloadEvents.beforeAssemblyReload += PauseForeground;
        EditorApplication.quitting += PauseForeground;
    }

    public static void EnsureStarted(McbSession editor)
    {
        if (editor == null || string.IsNullOrWhiteSpace(editor.authToken) || Application.isBatchMode) return;
        owner = editor;
        // Always: a tick while the editor compiles or plays cancels a calibration under way.
        ticking ??= Orbiters.Toolkit.Editor.OrbitersEditorHost.Every("MCB performance", 0.5, Tick, Orbiters.Toolkit.Editor.HostWhen.Always);
        string url = MCBUtils.getApiUrl().TrimEnd('/');
        token = editor.authToken;
        if (apiUrl == url && profile != null) return;
        PauseForeground(); apiUrl = url;
        while (reports.TryDequeue(out _)) { }
        unityVersion = Application.unityVersion; platform = Application.platform.ToString();
        cores = SystemInfo.processorCount; memoryGB = (SystemInfo.systemMemorySize + 1023) / 1024;
        environment = "mcc1-lz4-1.9.2-zstd-1.5.7-block4m-level9|" + unityVersion + "|" + platform + "|" + SystemInfo.processorType + "|" + cores + "|" + memoryGB;
        preferenceKey = PreferencePrefix + VersionManifest.ComputeStringHash(apiUrl + "|" + environment);
        try { profile = JsonConvert.DeserializeObject<MCBPerformanceProfile>(EditorPrefs.GetString(preferenceKey, "")); }
        catch { profile = null; }
        if (profile == null || profile.schema != MCBPerformanceProfile.Schema || profile.environment != environment)
            profile = new MCBPerformanceProfile { environment = environment };
        clientId = EditorPrefs.GetString(PreferencePrefix + "ClientId", "");
        if (!Guid.TryParse(clientId, out _)) { clientId = Guid.NewGuid().ToString(); EditorPrefs.SetString(PreferencePrefix + "ClientId", clientId); }
        nextAttempt = EditorApplication.timeSinceStartup + 2;
    }

    public static void PauseForeground()
    {
        cancellation?.Cancel();
        nextAttempt = EditorApplication.timeSinceStartup + 10;
    }

    public static MCBDeliveryDecision Choose(MCBDeliveryVariant[] variants)
    {
        bool current = Enabled && !Expired(profile?.cpuMeasuredUtc, 14) && !Expired(profile?.networkMeasuredUtc, 1);
        return MCBPerformanceModel.Choose(variants, current ? profile : null, MCBCompression.IsSupported);
    }

    // Real transfers kept next to the probe samples. Only the probe renews networkMeasuredUtc, so calibration still refreshes.
    const int MaxNetworkSamples = 6;

    /// <param name="milliseconds">Network transfer time only: never hashing, caching or extraction.</param>
    public static void RecordDownload(MCBDeliveryDecision decision, long bytes, double milliseconds, bool success)
    {
        if (decision?.codec == null) return;
        if (success && profile != null && bytes > 0 && milliseconds > 0) {
            var samples = (profile.network ?? new List<MCBTimingSample>()).Where(s => s != null).ToList();
            samples.Add(new MCBTimingSample { bytes = bytes, milliseconds = milliseconds });
            profile.network = samples.Skip(Math.Max(0, samples.Count - MaxNetworkSamples)).ToList();
            SaveProfile();
        }
        if (ShareMeasurements) reports.Enqueue(new { kind = "decision", schema = 1, clientId, unity = unityVersion,
            platform, cores, memoryGB, codec = decision.codec, calibrated = decision.calibrated,
            candidates = decision.candidates, bytes, milliseconds, success });
    }

    static void Tick()
    {
        double now = EditorApplication.timeSinceStartup;
        bool busy = owner == null || !owner.isAuthenticated || owner.isApplying || owner.isDownloading || owner.isSubmitting
            || EditorApplication.isPlayingOrWillChangePlaymode || McbSession.ShouldDeferBackgroundNetworkRefresh();
        if (busy) { cancellation?.Cancel(); return; }
        if (!Enabled) cancellation?.Cancel();
        if (calibration != null && calibration.IsCompleted) {
            if (calibration.Status == TaskStatus.RanToCompletion && calibrationKey == preferenceKey) {
                var result = calibration.Result;
                // Keep the transfers recorded while the probe ran unless it measured the network again.
                if (profile != null && string.CompareOrdinal(profile.networkMeasuredUtc, result.networkMeasuredUtc) >= 0) {
                    result.network = profile.network; result.networkMeasuredUtc = profile.networkMeasuredUtc;
                }
                profile = result; SaveProfile();
                Status = Expired(profile.cpuMeasuredUtc, 14) || Expired(profile.networkMeasuredUtc, 1)
                    ? "Calibration deferred; choosing the smallest download" : "Ready";
            }
            else { _ = calibration.Exception; Status = "Calibration deferred"; }
            calibration = null; cancellation?.Dispose(); cancellation = null;
        }
        if (Enabled && calibration == null && now >= nextAttempt && (Expired(profile?.cpuMeasuredUtc, 14) || Expired(profile?.networkMeasuredUtc, 1))) {
            nextAttempt = now + 15 * 60;
            cancellation = new CancellationTokenSource();
            calibrationKey = preferenceKey;
            var copy = JsonConvert.DeserializeObject<MCBPerformanceProfile>(JsonConvert.SerializeObject(profile));
            calibration = CalibrateAsync(copy, cancellation.Token);
        }
        if (calibration == null && (reportTask == null || reportTask.IsCompleted) && ShareMeasurements && reports.TryDequeue(out object report))
            reportTask = SendReportAsync(report);
        // Turned off with the card's switch: what waited is dropped.
        int kept = ShareMeasurements ? 20 : 0;
        while (reports.Count > kept) reports.TryDequeue(out _);
    }

    static void SaveProfile()
    {
        if (profile != null && preferenceKey != null) EditorPrefs.SetString(preferenceKey, JsonConvert.SerializeObject(profile));
    }
    static bool Expired(string utc, int days) => !DateTime.TryParse(utc, null, System.Globalization.DateTimeStyles.RoundtripKind, out var date)
        || DateTime.UtcNow - date.ToUniversalTime() > TimeSpan.FromDays(days);

    public static void Recalibrate()
    {
        PauseForeground();
        if (profile != null) { profile.cpuMeasuredUtc = null; profile.networkMeasuredUtc = null; SaveProfile(); }
        nextAttempt = EditorApplication.timeSinceStartup + 1;
    }
}
#endif
