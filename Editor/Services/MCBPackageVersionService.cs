#if UNITY_EDITOR
using System;
using System.IO;
using Newtonsoft.Json;
using Orbiters.Toolkit.Editor;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

[InitializeOnLoad]
public static class MCBPackageVersionService
{
    private const string MinorPopupSessionKey = "MCB.PackageVersion.MinorPopup";
    private const string MockEnabledPrefKey = "MCB.PackageVersion.MockEnabled";
    private const string MockJsonPrefKey = "MCB.PackageVersion.MockJson";
    // The last answer of this editor session, with the account it was asked for: a domain reload does not ask again.
    private const string StatusSessionKey = "MCB.PackageVersion.Status";
    private static readonly NetworkService networkService = new NetworkService();
    private static int lastKnownMCBCount = -1;
    private static bool isChecking;
    // A hash of the token the last check was made with (never the token itself, which session state would keep).
    private static string lastRequestedTokenKey;
    private static bool hasPendingForcedCheck;
    private static string pendingAuthToken;

    public static PackageVersionStatus CurrentStatus { get; private set; }
    public static event Action StatusChanged;

    static MCBPackageVersionService()
    {
        CurrentStatus = RestoreSessionStatus() ?? PackageVersionStatus.CreateDefault(CurrentPackageVersion);
        // On the editor host, which also runs in a background editor (delayCall waits for a repaint); hierarchy changes
        // come coalesced, once per frame, from the shared change bus.
        OrbitersEditorHost.Once("MCB package version", OnInitialDelayCall);
        EditorChangeBus.Changed += OnEditorChanged;
    }

    public static bool RequiresMajorUpdate
    {
        get { return CurrentStatus != null && CurrentStatus.requiresMajorUpdate; }
    }

    public static bool HasServerAccess(string authToken)
    {
        bool connectivityBlocked = MCBConnectivityMonitor.HasCompleted &&
                                   !MCBConnectivityMonitor.CanReachServer &&
                                   !string.IsNullOrEmpty(MCBConnectivityMonitor.FailureReport);
        return !string.IsNullOrEmpty(authToken) && !RequiresMajorUpdate && !connectivityBlocked;
    }

    public static bool IsMockEnabled
    {
        get
        {
            try { return EditorPrefs.GetBool(MockEnabledPrefKey, false); }
            catch { return false; }
        }
        set
        {
            try { EditorPrefs.SetBool(MockEnabledPrefKey, value); } catch { }
        }
    }

    public static string MockResponseJson
    {
        get
        {
            try { return EditorPrefs.GetString(MockJsonPrefKey, string.Empty); }
            catch { return string.Empty; }
        }
        set
        {
            try { EditorPrefs.SetString(MockJsonPrefKey, value ?? string.Empty); } catch { }
        }
    }

    public static void EnsureCheckStarted(string authToken, bool force = false)
    {
        if (isChecking)
        {
            if (force)
            {
                hasPendingForcedCheck = true;
                pendingAuthToken = authToken;
            }
            return;
        }

        if (!force &&
            CurrentStatus != null &&
            CurrentStatus.hasChecked &&
            string.Equals(lastRequestedTokenKey, TokenKey(authToken), StringComparison.Ordinal))
        {
            return;
        }

        lastRequestedTokenKey = TokenKey(authToken);
        _ = RunCheckAsync(authToken);
    }

    private static void OnInitialDelayCall()
    {
        lastKnownMCBCount = CountLoadedMCBComponents();
        if (lastKnownMCBCount > 0)
        {
            // Once per session and account: after a domain reload the restored answer stands.
            EnsureCheckStarted(AuthenticationService.GetAuth()?.token);
        }
    }

    private static void OnEditorChanged(EditorChanges changes)
    {
        if (!changes.Hierarchy && !changes.StructureChanged) return;
        int currentCount = CountLoadedMCBComponents();
        bool addedComponent = lastKnownMCBCount >= 0 && currentCount > lastKnownMCBCount;
        lastKnownMCBCount = currentCount;

        if (currentCount <= 0)
        {
            return;
        }

        if (addedComponent)
        {
            EnsureCheckStarted(AuthenticationService.GetAuth()?.token, true);
        }
    }

    private static int CountLoadedMCBComponents()
    {
        try
        {
            var all = Resources.FindObjectsOfTypeAll<MyCustomBase>();
            int count = 0;
            for (int i = 0; i < all.Length; i++)
            {
                var component = all[i];
                if (component == null) continue;
                if (EditorUtility.IsPersistent(component)) continue;
                count++;
            }
            return count;
        }
        catch
        {
            return 0;
        }
    }

    private static async System.Threading.Tasks.Task RunCheckAsync(string authToken)
    {
        isChecking = true;
        PackageVersionStatus statusToPublish = PackageVersionStatus.CreateDefault(CurrentPackageVersion);
        string tokenKey = TokenKey(authToken);
        try
        {
            string currentVersion = CurrentPackageVersion;
            NetworkService.CheckConnectionResponse response;

            if (IsMockEnabled && TryDeserializeResponse(MockResponseJson, out var mockedResponse))
            {
                response = mockedResponse;
            }
            else
            {
                response = await FetchRealResponseAsync(authToken);
                InitializeMockJsonIfNeeded(response);
            }

            statusToPublish = BuildStatus(currentVersion, response);
        }
        catch (Exception ex)
        {
            MCBLogger.LogWarning($"[MCB] Package version check failed: {ex.Message}");
            statusToPublish = PackageVersionStatus.CreateDefault(CurrentPackageVersion);
        }
        finally
        {
            OrbitersEditorHost.Once("MCB package version status", () =>
            {
                // A transient outage must not erase an already received support restriction.
                if (IsConnectedState(statusToPublish.connectionState) || CurrentStatus == null || !CurrentStatus.hasChecked)
                    CurrentStatus = statusToPublish;
                if (statusToPublish.hasChecked) SaveSessionStatus(CurrentStatus, tokenKey);
                isChecking = false;
                MaybeShowMinorUpdatePopup(statusToPublish);
                StatusChanged?.Invoke();

                if (hasPendingForcedCheck)
                {
                    hasPendingForcedCheck = false;
                    string tokenToRetry = pendingAuthToken;
                    pendingAuthToken = null;
                    EnsureCheckStarted(tokenToRetry, true);
                }
            }, 0, HostWhen.Always);
        }
    }

    internal static PackageVersionStatus BuildStatus(string currentVersion, NetworkService.CheckConnectionResponse response)
    {
        var status = PackageVersionStatus.CreateDefault(currentVersion);
        if (response == null)
        {
            return status;
        }

        status.connectionState = string.IsNullOrEmpty(response.state) ? "disconnected" : response.state;
        status.latestVersion = response.latestVersion;
        status.updateMessage = response.updateMessage;
        status.hasChecked = true;

        if (!IsConnectedState(status.connectionState))
        {
            return status;
        }

        status.isDeprecated = string.Equals(response.supportStatus, "deprecated", StringComparison.Ordinal);
        status.requiresMajorUpdate = string.Equals(response.supportStatus, "unsupported", StringComparison.Ordinal);

        Version current = ParseVersion(currentVersion);
        Version latest = ParseVersion(status.latestVersion);
        if (current == null || latest == null)
        {
            return status;
        }

        status.hasMinorUpdate = latest.Major == current.Major && latest.Minor > current.Minor;
        return status;
    }

    private static bool IsConnectedState(string state)
    {
        return string.Equals(state, "connected", StringComparison.OrdinalIgnoreCase)
               || string.Equals(state, "limited", StringComparison.OrdinalIgnoreCase);
    }

    private static void MaybeShowMinorUpdatePopup(PackageVersionStatus status)
    {
        if (status == null || !status.hasMinorUpdate || status.requiresMajorUpdate)
        {
            return;
        }

        string signature = $"{status.currentVersion}->{status.latestVersion}";
        if (string.Equals(SessionState.GetString(MinorPopupSessionKey, string.Empty), signature, StringComparison.Ordinal))
        {
            return;
        }

        SessionState.SetString(MinorPopupSessionKey, signature);
        EditorUtility.DisplayDialog(
            "MCB Update Available",
            $"A newer MCB package is available.\n\nCurrent version: {status.currentVersion}\nLatest version: {status.latestVersion}\n\nGo to VCC and update the \"MCB\" package.",
            "OK");
    }

    private static string currentPackageVersion;

    /// <summary>The installed package's version, read once per domain (a package update reloads the domain).</summary>
    private static string CurrentPackageVersion => currentPackageVersion ?? (currentPackageVersion = ReadCurrentPackageVersion());

    private static string TokenKey(string authToken) => string.IsNullOrEmpty(authToken) ? string.Empty : MCBHashing.HashString(authToken);

    [Serializable]
    private sealed class SessionStatus
    {
        public PackageVersionStatus status;
        public string tokenKey;
    }

    private static PackageVersionStatus RestoreSessionStatus()
    {
        try
        {
            string json = SessionState.GetString(StatusSessionKey, string.Empty);
            if (string.IsNullOrEmpty(json)) return null;
            var saved = JsonUtility.FromJson<SessionStatus>(json);
            if (saved?.status == null || !saved.status.hasChecked || saved.status.currentVersion != CurrentPackageVersion) return null;
            lastRequestedTokenKey = saved.tokenKey ?? string.Empty;
            return saved.status;
        }
        catch (Exception)
        {
            // A malformed session value must not prevent the version service from subscribing.
            return null;
        }
    }

    private static void SaveSessionStatus(PackageVersionStatus status, string tokenKey) =>
        SessionState.SetString(StatusSessionKey, JsonUtility.ToJson(new SessionStatus { status = status, tokenKey = tokenKey }));

    private static string ReadCurrentPackageVersion()
    {
        PackageInfo package = null;
        try { package = PackageInfo.FindForAssembly(typeof(MyCustomBase).Assembly); }
        catch (Exception) { } // Also installed directly under Assets.
        if (!string.IsNullOrEmpty(package?.version)) return package.version;

        string packageJsonPath = GetPackageJsonPath(package);
        if (string.IsNullOrEmpty(packageJsonPath) || !File.Exists(packageJsonPath))
        {
            return "0.0.0";
        }

        try
        {
            var payload = JsonConvert.DeserializeObject<PackageJsonVersionPayload>(File.ReadAllText(packageJsonPath));
            return string.IsNullOrEmpty(payload?.version) ? "0.0.0" : payload.version;
        }
        catch (Exception ex)
        {
            MCBLogger.LogWarning($"[MCB] Failed to read package version from package.json: {ex.Message}");
            return "0.0.0";
        }
    }

    private static string GetPackageJsonPath(PackageInfo package)
    {
        if (!string.IsNullOrEmpty(package?.resolvedPath))
            return Path.Combine(package.resolvedPath, "package.json");

        string projectRoot = Path.GetDirectoryName(Application.dataPath);
        if (string.IsNullOrEmpty(projectRoot))
        {
            return null;
        }

        string lowerCasePath = Path.Combine(projectRoot, "Packages", "orbiters.mcb", "package.json");
        if (File.Exists(lowerCasePath))
        {
            return lowerCasePath;
        }

        string displayCasePath = Path.Combine(projectRoot, "Packages", "MCB", "package.json");
        if (File.Exists(displayCasePath))
        {
            return displayCasePath;
        }

        return lowerCasePath;
    }

    private static Version ParseVersion(string versionText)
    {
        if (string.IsNullOrEmpty(versionText))
        {
            return null;
        }

        int dots = 0;
        for (int i = 0; i < versionText.Length; i++)
        {
            if (versionText[i] == '.') dots++;
        }

        string normalized = versionText;
        if (dots == 0) normalized += ".0.0";
        else if (dots == 1) normalized += ".0";

        Version parsed;
        return Version.TryParse(normalized, out parsed) ? parsed : null;
    }

    private sealed class PackageJsonVersionPayload
    {
        public string version;
    }

    public static bool TryApplyMock(string json, bool enabled, out string error)
    {
        error = null;
        if (enabled)
        {
            if (!TryDeserializeResponse(json, out _))
            {
                error = "The mocked JSON is invalid.";
                return false;
            }
        }

        MockResponseJson = json ?? string.Empty;
        IsMockEnabled = enabled;
        return true;
    }

    public static async System.Threading.Tasks.Task<(bool success, string json, string error)> FetchRealResponseJsonAsync(string authToken)
    {
        try
        {
            var response = await FetchRealResponseAsync(authToken);
            string serialized = SerializeResponse(response);
            if (!string.IsNullOrEmpty(serialized))
            {
                InitializeMockJsonIfNeeded(response);
            }
            return (true, serialized, null);
        }
        catch (Exception ex)
        {
            return (false, null, ex.Message);
        }
    }

    private static async System.Threading.Tasks.Task<NetworkService.CheckConnectionResponse> FetchRealResponseAsync(string authToken)
    {
        string url = MCBUtils.getApiUrl() + MCBUtils.CHECK_CONNECTION_ENDPOINT
            + "?packageVersion=" + Uri.EscapeDataString(CurrentPackageVersion);
        return await networkService.CheckConnectionDetailedAsync(url, authToken);
    }

    private static bool TryDeserializeResponse(string json, out NetworkService.CheckConnectionResponse response)
    {
        response = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            response = JsonConvert.DeserializeObject<NetworkService.CheckConnectionResponse>(json);
            return response != null && !string.IsNullOrWhiteSpace(response.state);
        }
        catch
        {
            return false;
        }
    }

    private static string SerializeResponse(NetworkService.CheckConnectionResponse response)
    {
        if (response == null)
        {
            return string.Empty;
        }

        try
        {
            return JsonConvert.SerializeObject(response, Formatting.Indented);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static void InitializeMockJsonIfNeeded(NetworkService.CheckConnectionResponse response)
    {
        if (!string.IsNullOrWhiteSpace(MockResponseJson))
        {
            return;
        }

        string serialized = SerializeResponse(response);
        if (string.IsNullOrWhiteSpace(serialized))
        {
            return;
        }

        MockResponseJson = serialized;
    }
}

[Serializable]
public sealed class PackageVersionStatus
{
    public bool hasChecked;
    public string connectionState;
    public string currentVersion;
    public string latestVersion;
    public string updateMessage;
    public bool hasMinorUpdate;
    public bool requiresMajorUpdate;
    public bool isDeprecated;

    public static PackageVersionStatus CreateDefault(string currentVersion)
    {
        return new PackageVersionStatus
        {
            hasChecked = false,
            connectionState = "disconnected",
            currentVersion = string.IsNullOrEmpty(currentVersion) ? "0.0.0" : currentVersion,
            latestVersion = null,
            updateMessage = null,
            hasMinorUpdate = false,
            requiresMajorUpdate = false
        };
    }
}
#endif
