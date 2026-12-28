#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;
using Object = UnityEngine.Object;

[JsonObject(MemberSerialization.OptIn)]
public class AvatarAssetBaseInfo
{
    [JsonProperty] public int id;
    [JsonProperty] public string name;
}

[JsonObject(MemberSerialization.OptIn)]
public class AvatarDiscoveredAsset
{
    [JsonProperty] public int id;
    [JsonProperty] public string name;
    [JsonProperty] public int? ownerId;
    [JsonProperty] public string ownerUsername;
    [JsonProperty] public bool creatorTrusted;
    // The asset's protection: its versions inherit it. Without XOR, one unencrypted package serves every original.
    [JsonProperty] public VersionProtection protection;
    [JsonProperty] public string ownerAvatarUrl;
    [JsonProperty] public string thumbnailUrl;
    [JsonProperty] public string bannerUrl;
    [JsonProperty] public string latestVersion;
    [JsonProperty] public AvatarAssetBaseInfo avatarBase;
    [JsonProperty] public ModelFileData[] sourceFiles;
    [JsonProperty] public OriginalBaseVersionData[] sourceVersions;
    [JsonProperty] public bool isCompatible;
    [JsonProperty] public JObject compatibility;
}

[JsonObject(MemberSerialization.OptIn)]
public class AvatarAssetDiscoveryResponse
{
    [JsonProperty] public bool filterOnlyCompatible;
    [JsonProperty] public List<AvatarDiscoveredAsset> assets = new List<AvatarDiscoveredAsset>();
}

internal class AvatarAssetDiscoveryRequest
{
    [JsonProperty] public List<string> paths;
    [JsonProperty] public List<ModelFileData> files;
    [JsonProperty] public List<ModelFileData> originalBaseFiles;
    [JsonProperty] public List<AvatarPathOverrideService.DiscoveryPathOverridePayload> pathOverrides;
    // Transform names of the avatar: an unprotected version matches any avatar containing its skeleton.
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public List<string> skeletonBones;
    [JsonProperty] public bool filterOnlyCompatible;
}

public static class AvatarAssetDiscoveryService
{
    public static void InvalidateDiscoveryCache() => DiscoveryCache.Clear();

    private static readonly string THUMBNAILS_FOLDER = Path.Combine(MCBUtils.GetMCBDataFolder(), "asset-images");
    private static readonly TimeSpan PendingDownloadTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DiscoveryCacheMaxAge = TimeSpan.FromMinutes(15);

    private static readonly Dictionary<string, Texture2D> ThumbnailCache = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
    private static readonly Dictionary<string, DateTime> PendingThumbnailDownloads = new Dictionary<string, DateTime>(StringComparer.Ordinal);
    private static readonly Dictionary<string, DiscoveryCacheEntry> DiscoveryCache = new Dictionary<string, DiscoveryCacheEntry>(StringComparer.Ordinal);
    private static readonly Dictionary<string, PendingDiscoveryRequest> PendingDiscoveryRequests = new Dictionary<string, PendingDiscoveryRequest>(StringComparer.Ordinal);
    private static readonly HashSet<string> LoggedInsecureImageUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private static readonly MCBImageRetryGate<string> FailedImageDownloads = new MCBImageRetryGate<string>();
    private static bool repaintQueued;
    private static int imageGeneration;
    private static bool bypassDiskImages;
    // What this editor frame spent on pictures kept on disk: past a few milliseconds the next ones wait for the next frame,
    // so that a gallery of forty opens at once and fills in.
    private const double DiskMsPerFrame = 8;
    private static double diskMs;

    static AvatarAssetDiscoveryService()
    {
        if (!Directory.Exists(THUMBNAILS_FOLDER))
        {
            Directory.CreateDirectory(THUMBNAILS_FOLDER);
        }

        AssemblyReloadEvents.beforeAssemblyReload += () =>
        {
            MCBImageCache.ReleaseAll(ThumbnailCache);
            // HideAndDontSave textures outlive the reload: released here, or each reload leaks one per shown asset.
            MCBImageCache.ReleaseAll(SavedThumbnails);
            EditorApplication.delayCall -= RepaintAllViews;
            PendingThumbnailDownloads.Clear();
            PendingDiscoveryRequests.Clear();
            repaintQueued = false;
        };
    }

    private sealed class DiscoveryCacheEntry
    {
        public AvatarAssetDiscoveryResponse Response;
        public DateTime CachedAtUtc;
    }

    private sealed class PendingDiscoveryRequest
    {
        public readonly List<Action<AvatarAssetDiscoveryResponse, string>> Callbacks = new List<Action<AvatarAssetDiscoveryResponse, string>>();
    }

    /// <summary>Distinct transform names of the avatar (bounded), for matching unprotected versions by skeleton.</summary>
    internal static List<string> CollectSkeletonBones(MyCustomBase target)
    {
        if (target == null) return null;
        var root = AvatarPaths.Root(target);
        return root.GetComponentsInChildren<Transform>(true).Where(t => t != root).Select(t => t.name)
            .Where(name => !string.IsNullOrWhiteSpace(name) && name.Length <= 200)
            .Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).Take(8192).ToList();
    }

    public static string BuildAvatarSignature(IEnumerable<string> paths)
    {
        if (paths == null)
        {
            return string.Empty;
        }

        return string.Join("|", paths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(NormalizeUnityPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
    }

    private static bool TryGetCachedDiscoveryResponse(
        string cacheKey,
        bool filterOnlyCompatible,
        out AvatarAssetDiscoveryResponse response)
    {
        response = null;
        if (string.IsNullOrEmpty(cacheKey))
        {
            return false;
        }

        DiscoveryCacheEntry entry;
        if (!DiscoveryCache.TryGetValue(cacheKey, out entry) || entry == null || entry.Response == null)
        {
            return false;
        }

        if (DateTime.UtcNow - entry.CachedAtUtc > DiscoveryCacheMaxAge)
        {
            DiscoveryCache.Remove(cacheKey);
            return false;
        }

        response = entry.Response;
        if (filterOnlyCompatible && (response.assets == null || response.assets.Count == 0))
        {
            DiscoveryCache.Remove(cacheKey);
            response = null;
            return false;
        }

        PreloadThumbnails(response.assets);
        return true;
    }

    public static IEnumerator DiscoverAssetsCoroutine(
        string authToken,
        List<string> paths,
        bool filterOnlyCompatible,
        Action<AvatarAssetDiscoveryResponse, string> onComplete,
        MyCustomBase customBaseTarget = null)
    {
        if (string.IsNullOrWhiteSpace(authToken))
        {
            onComplete?.Invoke(null, "Missing authentication token.");
            yield break;
        }

        var normalizedPaths = (paths ?? new List<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(NormalizeUnityPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var inventoryTask = BuildProjectFileInventoryAsync(normalizedPaths, useOriginalBaseSidecars: false);
        var originalBaseInventoryTask = BuildProjectFileInventoryAsync(normalizedPaths, useOriginalBaseSidecars: true);
        while (!inventoryTask.IsCompleted || !originalBaseInventoryTask.IsCompleted)
        {
            yield return null;
        }

        if (inventoryTask.IsFaulted || originalBaseInventoryTask.IsFaulted)
        {
            string error = inventoryTask.Exception?.GetBaseException().Message ??
                           originalBaseInventoryTask.Exception?.GetBaseException().Message ??
                           "Unknown inventory error.";
            MCBLogger.LogError($"[AvatarAssetDiscovery] Failed to build project file inventory: {error}");
            CompleteDiscoveryRequest(null, null, $"Failed to prepare avatar asset discovery: {error}", onComplete);
            yield break;
        }

        var projectFiles = inventoryTask.Result;
        var originalBaseFiles = originalBaseInventoryTask.Result;
        var pathOverrides = AvatarPathOverrideService.BuildDiscoveryPayload(customBaseTarget);
        var skeletonBones = CollectSkeletonBones(customBaseTarget);
        string cacheKey = BuildDiscoveryCacheKey(
            authToken,
            normalizedPaths,
            projectFiles,
            originalBaseFiles,
            pathOverrides,
            filterOnlyCompatible);
        if (cacheKey != null && skeletonBones != null) cacheKey += "|skeleton:" + skeletonBones.Count + ":" + string.Join(",", skeletonBones).GetHashCode();
        AvatarAssetDiscoveryResponse cachedResponse;
        if (TryGetCachedDiscoveryResponse(cacheKey, filterOnlyCompatible, out cachedResponse))
        {
            onComplete?.Invoke(cachedResponse, null);
            yield break;
        }

        if (TryJoinPendingDiscovery(cacheKey, onComplete))
        {
            yield break;
        }

        var requestPayload = new AvatarAssetDiscoveryRequest
        {
            paths = normalizedPaths,
            files = projectFiles,
            originalBaseFiles = originalBaseFiles,
            pathOverrides = pathOverrides,
            skeletonBones = skeletonBones,
            filterOnlyCompatible = filterOnlyCompatible
        };

        string url = $"{MCBUtils.getApiUrl()}{MCBUtils.AVATAR_ASSET_DISCOVERY_ENDPOINT}";
        byte[] requestBytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(requestPayload));
        string requestSummary = BuildRequestSummary(url, normalizedPaths, filterOnlyCompatible);

        if (McbSession.ShouldDeferBackgroundNetworkRefresh())
        {
            CompleteDiscoveryRequest(cacheKey, null, null, onComplete);
            yield break;
        }

        MCBLogger.Log($"[AvatarAssetDiscovery] POST {requestSummary}");

        using (var request = new UnityWebRequest(url, "POST"))
        {
            request.uploadHandler = new UploadHandlerRaw(requestBytes);
            request.downloadHandler = new DownloadHandlerBuffer();
            request.SetRequestHeader("Content-Type", "application/json");
            MCBRequestHeaders.SetAuthorization(request, authToken);
            request.timeout = NetworkService.GetTimeoutSeconds(NetworkRequestType.AssetDiscovery);

            UnityWebRequestAsyncOperation operation = request.SendWebRequest();
            while (!operation.isDone)
            {
                if (McbSession.ShouldDeferBackgroundNetworkRefresh())
                {
                    request.Abort();
                    CompleteDiscoveryRequest(cacheKey, null, null, onComplete);
                    yield break;
                }

                yield return null;
            }
            MCBConnectivityMonitor.ReportManagedUnityWebRequest(request, url, MCBRequestPolicy.Backend("Discover avatar assets"));

            if (request.result != UnityWebRequest.Result.Success)
            {
                string responseBody = null;
                try { responseBody = request.downloadHandler?.text; } catch { }
                string httpContext = BuildResponseContext(request, url, responseBody);
                MCBLogger.LogError($"[AvatarAssetDiscovery] Request failed. {httpContext} | paths=[{string.Join(", ", normalizedPaths)}]");
                string serverError = ExtractServerError(request);
                string errorMessage = !string.IsNullOrEmpty(serverError)
                    ? $"{serverError}\n{httpContext}"
                    : $"Asset discovery request failed.\n{httpContext}";
                CompleteDiscoveryRequest(cacheKey, null, errorMessage, onComplete);
                yield break;
            }
            AvatarAssetDiscoveryResponse response = null;
            try
            {
                response = JsonConvert.DeserializeObject<AvatarAssetDiscoveryResponse>(request.downloadHandler.text);
            }
            catch (Exception ex)
            {
                string responseBody = null;
                try { responseBody = request.downloadHandler?.text; } catch { }
                string httpContext = BuildResponseContext(request, url, responseBody);
                MCBLogger.LogError($"[AvatarAssetDiscovery] Parse failure: {ex.Message}. {httpContext}");
                CompleteDiscoveryRequest(cacheKey, null, $"Failed to parse asset discovery response: {ex.Message}\n{httpContext}", onComplete);
                yield break;
            }

            if (response == null)
            {
                CompleteDiscoveryRequest(cacheKey, null, "Asset discovery returned an empty response.", onComplete);
                yield break;
            }

            response.assets = response.assets ?? new List<AvatarDiscoveredAsset>();
            PreloadThumbnails(response.assets);
            CacheDiscoveryResponse(cacheKey, response);
            CompleteDiscoveryRequest(cacheKey, response, null, onComplete);
        }
    }

    private static bool TryJoinPendingDiscovery(
        string cacheKey,
        Action<AvatarAssetDiscoveryResponse, string> onComplete)
    {
        if (string.IsNullOrEmpty(cacheKey))
        {
            return false;
        }

        PendingDiscoveryRequest pendingRequest;
        if (!PendingDiscoveryRequests.TryGetValue(cacheKey, out pendingRequest) || pendingRequest == null)
        {
            pendingRequest = new PendingDiscoveryRequest();
            PendingDiscoveryRequests[cacheKey] = pendingRequest;
            pendingRequest.Callbacks.Add(onComplete);
            return false;
        }

        pendingRequest.Callbacks.Add(onComplete);
        return true;
    }

    private static void CompleteDiscoveryRequest(
        string cacheKey,
        AvatarAssetDiscoveryResponse response,
        string error,
        Action<AvatarAssetDiscoveryResponse, string> fallback)
    {
        if (string.IsNullOrEmpty(cacheKey))
        {
            fallback?.Invoke(response, error);
            return;
        }

        PendingDiscoveryRequest pendingRequest;
        if (!PendingDiscoveryRequests.TryGetValue(cacheKey, out pendingRequest) || pendingRequest == null)
        {
            fallback?.Invoke(response, error);
            return;
        }

        PendingDiscoveryRequests.Remove(cacheKey);
        var callbacks = pendingRequest.Callbacks.ToList();
        foreach (var callback in callbacks)
        {
            try
            {
                callback?.Invoke(response, error);
            }
            catch (Exception ex)
            {
                MCBLogger.LogError($"[AvatarAssetDiscovery] Discovery callback failed: {ex}");
            }
        }
    }

    private static void CacheDiscoveryResponse(string cacheKey, AvatarAssetDiscoveryResponse response)
    {
        if (string.IsNullOrEmpty(cacheKey) || response == null)
        {
            return;
        }

        DiscoveryCache[cacheKey] = new DiscoveryCacheEntry
        {
            Response = response,
            CachedAtUtc = DateTime.UtcNow
        };
    }

    private static string BuildDiscoveryCacheKey(
        string authToken,
        IEnumerable<string> paths,
        IEnumerable<ModelFileData> files,
        IEnumerable<ModelFileData> originalBaseFiles,
        IEnumerable<AvatarPathOverrideService.DiscoveryPathOverridePayload> pathOverrides,
        bool filterOnlyCompatible)
    {
        string pathSignature = BuildAvatarSignature(paths);
        string fileSignature = BuildModelFileSignature(files);
        string originalBaseSignature = BuildModelFileSignature(originalBaseFiles);
        string overrideSignature = BuildPathOverrideSignature(pathOverrides);
        string signature = string.IsNullOrWhiteSpace(fileSignature)
            ? pathSignature
            : pathSignature + "|files:" + fileSignature;
        if (!string.IsNullOrWhiteSpace(overrideSignature))
        {
            signature += "|overrides:" + overrideSignature;
        }
        if (!string.IsNullOrWhiteSpace(originalBaseSignature))
        {
            signature += "|originalbase:" + originalBaseSignature;
        }
        if (string.IsNullOrWhiteSpace(signature))
        {
            return null;
        }

        return HashForCache(authToken ?? string.Empty) + "|" + (filterOnlyCompatible ? "compatible" : "all") + "|" + signature;
    }

    private static string BuildModelFileSignature(IEnumerable<ModelFileData> files)
    {
        if (files == null)
        {
            return string.Empty;
        }

        return string.Join("|", files
            .Where(file => file != null && !string.IsNullOrWhiteSpace(file.path))
            .Select(file => NormalizeUnityPath(file.path).Trim() + ":" + (file.hash ?? string.Empty).Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(signature => signature, StringComparer.OrdinalIgnoreCase));
    }

    private static string BuildPathOverrideSignature(IEnumerable<AvatarPathOverrideService.DiscoveryPathOverridePayload> pathOverrides)
    {
        if (pathOverrides == null)
        {
            return string.Empty;
        }

        return string.Join("|", pathOverrides
            .Where(entry => entry != null && !string.IsNullOrWhiteSpace(entry.referenceSourcePath) && !string.IsNullOrWhiteSpace(entry.localTargetPath))
            .Select(entry =>
                NormalizeUnityPath(entry.referenceSourcePath).Trim() +
                "->" +
                NormalizeUnityPath(entry.localTargetPath).Trim() +
                ":" +
                (entry.referenceHash ?? string.Empty).Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(signature => signature, StringComparer.OrdinalIgnoreCase));
    }

    private static string HashForCache(string value)
    {
        using (var sha1 = SHA1.Create())
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
            byte[] hash = sha1.ComputeHash(bytes);
            var builder = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
            {
                builder.Append(hash[i].ToString("x2"));
            }

            return builder.ToString();
        }
    }

    private static async Task<List<ModelFileData>> BuildProjectFileInventoryAsync(
        IEnumerable<string> paths,
        bool useOriginalBaseSidecars)
    {
        var tasks = new List<Task<ModelFileData>>();
        foreach (string path in paths ?? Enumerable.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(path)) continue;

            tasks.Add(BuildProjectFileDataAsync(path, useOriginalBaseSidecars));
        }

        if (tasks.Count == 0)
        {
            return new List<ModelFileData>();
        }

        var results = await Task.WhenAll(tasks);
        return results
            .Where(file => file != null)
            .ToList();
    }

    private static async Task<ModelFileData> BuildProjectFileDataAsync(string path, bool useOriginalBaseSidecar)
    {
        if (!MCBUtils.TryResolveProjectAssetPath(path, out string normalizedPath, out string fullPath)) return null;
        if (useOriginalBaseSidecar)
        {
            string originalBasePath = FileManagerService.GetOriginalBasePath(normalizedPath);
            if (!MCBUtils.TryResolveProjectAssetPath(originalBasePath, out _, out fullPath)) return null;
        }
        if (!File.Exists(fullPath)) return null;

        string hash = await ContentHash.GetAsync(fullPath);
        if (string.IsNullOrWhiteSpace(hash)) return null;

        return new ModelFileData
        {
            path = normalizedPath,
            hash = hash,
            type = "FBX",
            role = "SOURCE"
        };
    }

    public static void PreloadThumbnails(IEnumerable<AvatarDiscoveredAsset> assets)
    {
        if (assets == null)
        {
            return;
        }

        foreach (var asset in assets)
        {
            if (asset != null && asset.ownerId.HasValue && asset.ownerId.Value > 0)
            {
                UserService.UpdateUserInfo(asset.ownerId.Value, asset.ownerUsername, asset.ownerAvatarUrl);
            }
            GetThumbnail(asset);
        }
    }

    private static readonly Dictionary<int, Texture2D> SavedThumbnails = new Dictionary<int, Texture2D>();

    /// <summary>The gallery thumbnail of an asset saved by an earlier download, without a request; null when none was saved.</summary>
    public static Texture2D GetSavedThumbnail(int assetId)
    {
        if (assetId <= 0) return null;
        if (SavedThumbnails.TryGetValue(assetId, out var saved) && saved != null) return saved;
        if (!Directory.Exists(THUMBNAILS_FOLDER)) return null;
        var file = new DirectoryInfo(THUMBNAILS_FOLDER).GetFiles($"thumb_{assetId}_*.png").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
        if (file == null) return null;
        var texture = new Texture2D(2, 2) { hideFlags = HideFlags.HideAndDontSave, name = "Custom base " + assetId };
        if (!texture.LoadImage(File.ReadAllBytes(file.FullName))) { Object.DestroyImmediate(texture); return null; }
        SavedThumbnails[assetId] = texture;
        return texture;
    }

    public static Texture2D GetThumbnail(AvatarDiscoveredAsset asset)
    {
        return GetImage(asset != null ? asset.thumbnailUrl : null, "thumb", asset != null ? asset.id : 0);
    }

    public static Texture2D GetBanner(AvatarDiscoveredAsset asset)
    {
        if (asset == null)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(asset.bannerUrl))
        {
            // An absent URL means no banner has been uploaded, which is valid.
            return null;
        }

        return GetImage(asset.bannerUrl, "banner", asset.id);
    }

    public static void ReloadImages()
    {
        imageGeneration++;
        bypassDiskImages = true;
        MCBImageCache.ReleaseAll(ThumbnailCache);
        MCBImageCache.ReleaseAll(SavedThumbnails);
        FailedImageDownloads.Clear();
        PendingThumbnailDownloads.Clear();
        QueueRepaintAllViews();
    }

    public static bool IsBannerRetryPending(AvatarDiscoveredAsset asset)
    {
        if (asset == null || string.IsNullOrWhiteSpace(asset.bannerUrl)) return false;
        string url = asset.bannerUrl;
        url = NormalizeImageUrl(ExpandImageUrl(url), "banner", asset.id);
        return !string.IsNullOrWhiteSpace(url) && FailedImageDownloads.Contains(GetImageCacheKey("banner", asset.id, url));
    }

    public static Texture2D CacheThumbnail(int assetId, string url, Texture2D texture)
    {
        return CacheImage(url, "thumb", assetId, texture);
    }

    public static Texture2D CacheBanner(int assetId, string url, Texture2D texture)
    {
        return CacheImage(url, "banner", assetId, texture);
    }

    /// <summary>
    /// A banner just uploaded as <paramref name="plain"/>: shown at once with the banner effect applied locally, then
    /// replaced by the server's own image (the server applies the effect to every upload) once it is downloaded.
    /// </summary>
    public static Texture2D CacheBannerUntilDownloaded(int assetId, string url, Texture2D plain)
    {
        var preview = Orbiters.Toolkit.Editor.Photoshoot.PhotoshootService.ApplyBannerEffect(plain);
        Texture2D cached;
        try
        {
            cached = CacheBanner(assetId, url, preview != null ? preview : plain);
        }
        finally
        {
            if (preview != null) Object.DestroyImmediate(preview);
        }

        string expanded = NormalizeImageUrl(ExpandImageUrl(url), "banner", assetId);
        if (string.IsNullOrWhiteSpace(expanded) || IsDefaultPlaceholderImageUrl(expanded)) return cached;
        string cacheKey = GetImageCacheKey("banner", assetId, expanded);
        PendingThumbnailDownloads[cacheKey] = DateTime.UtcNow;
        EditorCoroutineUtility.StartCoroutineOwnerless(
            DownloadImageCoroutine(expanded, cacheKey, GetImageLocalPath("banner", assetId, expanded), "banner", assetId, imageGeneration));
        return cached;
    }

    public static string GetBannerLocalPath(AvatarDiscoveredAsset asset)
    {
        if (asset == null)
        {
            return null;
        }

        string url = asset.bannerUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        url = ExpandImageUrl(url);
        url = NormalizeImageUrl(url, "banner", asset.id);
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        string localPath = GetImageLocalPath("banner", asset.id, url);
        return File.Exists(localPath) ? localPath : null;
    }

    // Not a delayCall: those wait for a repaint while the editor is in the background.
    /// <summary>Pictures asked for were left for this frame, or their download ended: ask for them again.</summary>
    internal static event Action DiskImagesDue;
    private static bool diskWaits, frameAsked;

    private static async void NextFrame()
    {
        // Once a frame, whatever asks: a second one would start the frame's disk budget again.
        if (frameAsked) return;
        frameAsked = true;
        await Task.Yield();
        frameAsked = false;
        diskMs = 0;
        if (!diskWaits) return;
        diskWaits = false;
        DiskImagesDue?.Invoke();
    }

    private static Texture2D GetImage(string url, string kind, int assetId)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        url = ExpandImageUrl(url);
        url = NormalizeImageUrl(url, kind, assetId);
        if (string.IsNullOrWhiteSpace(url) || IsDefaultPlaceholderImageUrl(url))
        {
            return null;
        }

        string cacheKey = GetImageCacheKey(kind, assetId, url);
        if (MCBImageCache.TryGetLive(ThumbnailCache, cacheKey, out var cachedTexture))
        {
            return cachedTexture;
        }

        if (FailedImageDownloads.Contains(cacheKey))
        {
            return null;
        }

        ClearStalePendingDownload(cacheKey, kind, assetId, url);

        string localPath = GetImageLocalPath(kind, assetId, url);
        if (!bypassDiskImages && File.Exists(localPath))
        {
            if (diskMs > DiskMsPerFrame)
            {
                diskWaits = true;
                return null;
            }
            if (diskMs == 0) NextFrame();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var localTexture = LoadTextureFromDisk(localPath);
            diskMs += watch.Elapsed.TotalMilliseconds;
            if (localTexture != null)
            {
                ThumbnailCache[cacheKey] = localTexture;
                if (string.Equals(kind, "banner", StringComparison.Ordinal))
                {
                    MCBLogger.Log($"[AvatarAssetDiscovery] Loaded cached banner for assetId={assetId} from {localPath}");
                }
                return localTexture;
            }
        }

        DateTime pendingSince;
        if (!PendingThumbnailDownloads.TryGetValue(cacheKey, out pendingSince))
        {
            PendingThumbnailDownloads[cacheKey] = DateTime.UtcNow;
            EditorCoroutineUtility.StartCoroutineOwnerless(DownloadImageCoroutine(url, cacheKey, localPath, kind, assetId, imageGeneration));
        }

        return null;
    }

    private static IEnumerator DownloadImageCoroutine(string url, string cacheKey, string localPath, string kind, int assetId, int generation)
    {
        Task<(byte[] bytes, string error)> downloadTask = DownloadImageBytesAsync(url, kind, assetId);
        while (!downloadTask.IsCompleted)
        {
            yield return null;
        }

        try
        {
            // A manual reload supersedes old requests, including their failures and disk writes.
            if (generation != imageGeneration) yield break;
            if (downloadTask.IsFaulted)
            {
                FailedImageDownloads.Add(cacheKey);
                MCBLogger.LogWarning($"[AvatarAssetDiscovery] Failed to download {kind} for assetId={assetId}: {downloadTask.Exception?.GetBaseException().Message} (url: {NetworkService.SanitizeUrlForLogs(url)})");
                yield break;
            }

            var result = downloadTask.Result;
            if (!string.IsNullOrEmpty(result.error))
            {
                FailedImageDownloads.Add(cacheKey);
                MCBLogger.LogWarning($"[AvatarAssetDiscovery] Failed to download {kind} for assetId={assetId}: {result.error} (url: {NetworkService.SanitizeUrlForLogs(url)})");
                yield break;
            }

            Texture2D texture = null;
            try
            {
                if (result.bytes == null || result.bytes.Length == 0)
                {
                    FailedImageDownloads.Add(cacheKey);
                    MCBConnectivityMonitor.ReportManagedException(url, new InvalidOperationException("Image content was empty."), MCBRequestPolicy.ExternalResource(
                        $"Download {kind} image",
                        $"asset-image:{kind}:{assetId}",
                        "Asset image unavailable"));
                    MCBLogger.LogWarning($"[AvatarAssetDiscovery] Downloaded {kind} request for assetId={assetId} but image content was empty.");
                    yield break;
                }

                texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!texture.LoadImage(result.bytes))
                {
                    FailedImageDownloads.Add(cacheKey);
                    Object.DestroyImmediate(texture);
                    MCBConnectivityMonitor.ReportManagedException(url, new InvalidOperationException("Unity could not decode the image bytes."), MCBRequestPolicy.ExternalResource(
                        $"Decode {kind} image",
                        $"asset-image:{kind}:{assetId}",
                        "Asset image unavailable"));
                    MCBLogger.LogWarning($"[AvatarAssetDiscovery] Downloaded {kind} request for assetId={assetId} but Unity could not decode the image bytes.");
                    yield break;
                }

                texture.wrapMode = TextureWrapMode.Clamp;
                texture.filterMode = FilterMode.Bilinear;
                // The file as it came: making a PNG of it again froze the editor 100 ms per banner.
                File.WriteAllBytes(localPath, result.bytes);
                FailedImageDownloads.Remove(cacheKey);
                MCBConnectivityMonitor.ClearRequestWarning($"asset-image:{kind}:{assetId}");
                ThumbnailCache[cacheKey] = MCBImageCache.Retain(texture);
                diskWaits = true;
                NextFrame();
                if (string.Equals(kind, "banner", StringComparison.Ordinal))
                {
                    MCBLogger.Log($"[AvatarAssetDiscovery] Cached banner for assetId={assetId} at {localPath}");
                }
            }
            catch (Exception ex)
            {
                FailedImageDownloads.Add(cacheKey);
                MCBLogger.LogError($"[AvatarAssetDiscovery] Failed to cache {kind} for assetId={assetId}: {ex.Message}");
                if (texture != null && !ThumbnailCache.ContainsKey(cacheKey))
                {
                    Object.DestroyImmediate(texture);
                }
            }
        }
        finally
        {
            if (generation == imageGeneration) PendingThumbnailDownloads.Remove(cacheKey);
        }

        QueueRepaintAllViews();
    }

    private static async Task<(byte[] bytes, string error)> DownloadImageBytesAsync(string url, string kind, int assetId)
    {
        var policy = MCBManagedRequest.ResourcePolicyForUrl(
            url,
            $"Download {kind} image",
            $"asset-image:{kind}:{assetId}",
            "Asset image unavailable");
        try
        {
            using (var client = new HttpClient())
            {
                client.Timeout = TimeSpan.FromSeconds(NetworkService.GetTimeoutSeconds(NetworkRequestType.AssetImageDownload));
                client.DefaultRequestHeaders.UserAgent.ParseAdd("Orbiters-MCB-UnityEditor/1.0");
                client.DefaultRequestHeaders.Accept.ParseAdd("image/*");
                using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
                {
                    MCBManagedRequest.ReportHttpResponse(response, url, policy);
                    if (!response.IsSuccessStatusCode)
                    {
                        return (null, $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
                    }

                    var bytes = await response.Content.ReadAsByteArrayAsync();
                    MCBUtils.ReportFileUsage(url, bytes != null ? bytes.LongLength : 0L, $"mcb-asset-{kind}");
                    return (bytes, null);
                }
            }
        }
        catch (Exception ex)
        {
            MCBManagedRequest.ReportException(url, ex, policy);
            return (null, ex.Message);
        }
    }

    private static string ExpandImageUrl(string url)
    {
        return MCBUtils.ResolveImageUrl(url);
    }

    private static string NormalizeImageUrl(string url, string kind, int assetId)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return url;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            return url;
        }

        bool isLocalhost =
            string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(uri.Host, "::1", StringComparison.OrdinalIgnoreCase);

        if (isLocalhost)
        {
            if (MCBUtils.isDevEnvironment)
            {
                return url;
            }

            if (LoggedInsecureImageUrls.Add(url))
            {
                MCBLogger.LogWarning($"[AvatarAssetDiscovery] Skipping insecure local {kind} image for assetId={assetId}: {NetworkService.SanitizeUrlForLogs(url)}");
            }
            return null;
        }

        var builder = new UriBuilder(uri)
        {
            Scheme = Uri.UriSchemeHttps,
            Port = -1
        };
        return builder.Uri.ToString();
    }

    private static bool IsDefaultPlaceholderImageUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return uri.AbsolutePath.EndsWith("/uploads/default.png", StringComparison.OrdinalIgnoreCase);
    }

    private static void ClearStalePendingDownload(string cacheKey, string kind, int assetId, string url)
    {
        DateTime pendingSince;
        if (!PendingThumbnailDownloads.TryGetValue(cacheKey, out pendingSince))
        {
            return;
        }

        if (DateTime.UtcNow - pendingSince <= PendingDownloadTimeout)
        {
            return;
        }

        PendingThumbnailDownloads.Remove(cacheKey);
        MCBLogger.LogWarning($"[AvatarAssetDiscovery] Cleared stale pending {kind} download for assetId={assetId} url={NetworkService.SanitizeUrlForLogs(url)}");
    }

    private static Texture2D LoadTextureFromDisk(string localPath)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(localPath);
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (texture.LoadImage(bytes))
            {
                texture.wrapMode = TextureWrapMode.Clamp;
                texture.filterMode = FilterMode.Bilinear;
                return MCBImageCache.Retain(texture);
            }

            Object.DestroyImmediate(texture);
        }
        catch (Exception ex)
        {
            MCBLogger.LogWarning($"[MCB] Failed to load cached asset thumbnail '{localPath}': {ex.Message}");
        }

        return null;
    }

    private static Texture2D CacheImage(string url, string kind, int assetId, Texture2D texture)
    {
        if (texture == null || assetId <= 0 || string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        url = ExpandImageUrl(url);
        url = NormalizeImageUrl(url, kind, assetId);
        if (string.IsNullOrWhiteSpace(url) || IsDefaultPlaceholderImageUrl(url))
        {
            return null;
        }

        byte[] pngBytes = EncodeTextureToPng(texture);
        if (pngBytes == null || pngBytes.Length == 0)
        {
            return null;
        }

        var cachedTexture = LoadTextureFromBytes(pngBytes, $"mcb-{kind}-{assetId}-cached");
        if (cachedTexture == null)
        {
            return null;
        }

        string cacheKey = GetImageCacheKey(kind, assetId, url);
        string localPath = GetImageLocalPath(kind, assetId, url);
        if (ThumbnailCache.TryGetValue(cacheKey, out var previousTexture) && previousTexture != null && previousTexture != cachedTexture)
        {
            Object.DestroyImmediate(previousTexture);
        }

        try
        {
            File.WriteAllBytes(localPath, pngBytes);
        }
        catch (Exception ex)
        {
            MCBLogger.LogWarning($"[AvatarAssetDiscovery] Failed to persist updated {kind} for assetId={assetId}: {ex.Message}");
        }

        PendingThumbnailDownloads.Remove(cacheKey);
        FailedImageDownloads.Remove(cacheKey);
        ThumbnailCache[cacheKey] = MCBImageCache.Retain(cachedTexture);
        QueueRepaintAllViews();
        return cachedTexture;
    }

    private static Texture2D LoadTextureFromBytes(byte[] pngBytes, string name)
    {
        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        if (!texture.LoadImage(pngBytes))
        {
            Object.DestroyImmediate(texture);
            return null;
        }

        texture.name = name;
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.filterMode = FilterMode.Bilinear;
        return texture;
    }

    private static byte[] EncodeTextureToPng(Texture2D texture)
    {
        if (texture == null || texture.width <= 0 || texture.height <= 0)
        {
            return null;
        }

        try
        {
            return texture.EncodeToPNG();
        }
        catch (Exception)
        {
            // Non-readable textures need a GPU readback path before PNG encoding.
        }

        RenderTexture previous = RenderTexture.active;
        RenderTexture temporary = null;
        Texture2D readable = null;
        try
        {
            temporary = RenderTexture.GetTemporary(texture.width, texture.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Graphics.Blit(texture, temporary);
            RenderTexture.active = temporary;

            readable = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false);
            readable.ReadPixels(new Rect(0, 0, texture.width, texture.height), 0, 0);
            readable.Apply();
            return readable.EncodeToPNG();
        }
        catch (Exception ex)
        {
            MCBLogger.LogWarning($"[AvatarAssetDiscovery] Failed to encode refreshed asset image: {ex.Message}");
            return null;
        }
        finally
        {
            RenderTexture.active = previous;
            if (temporary != null)
            {
                RenderTexture.ReleaseTemporary(temporary);
            }
            if (readable != null)
            {
                Object.DestroyImmediate(readable);
            }
        }
    }

    private static string GetImageCacheKey(string kind, int assetId, string url)
    {
        return $"{kind}:{assetId}:{ComputeStableHash(url)}";
    }

    private static string GetImageLocalPath(string kind, int assetId, string url)
    {
        return Path.Combine(THUMBNAILS_FOLDER, $"{kind}_{assetId}_{ComputeStableHash(url)}.png");
    }

    private static string ComputeStableHash(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "none";
        }

        using (var sha1 = SHA1.Create())
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            byte[] hash = sha1.ComputeHash(bytes);
            var builder = new StringBuilder(hash.Length * 2);
            foreach (byte b in hash)
            {
                builder.Append(b.ToString("x2"));
            }

            return builder.ToString();
        }
    }

    private static string NormalizeUnityPath(string path)
    {
        return string.IsNullOrWhiteSpace(path) ? path : path.Replace("\\", "/");
    }

    private static string ExtractServerError(UnityWebRequest request)
    {
        string body = null;
        try
        {
            body = request.downloadHandler?.text;
        }
        catch
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            var payload = JsonConvert.DeserializeObject<JObject>(body);
            if (payload == null)
            {
                return null;
            }

            return payload.Value<string>("error") ?? payload.Value<string>("message");
        }
        catch
        {
            return null;
        }
    }

    private static string BuildRequestSummary(string url, List<string> normalizedPaths, bool filterOnlyCompatible)
    {
        return $"url={NetworkService.SanitizeUrlForLogs(url)} | filterOnlyCompatible={filterOnlyCompatible} | paths=[{string.Join(", ", normalizedPaths ?? new List<string>())}]";
    }

    private static string BuildResponseContext(UnityWebRequest request, string url, string body)
    {
        return $"HTTP {(long)request.responseCode} {request.error} | url={NetworkService.SanitizeUrlForLogs(url)}" +
               (string.IsNullOrWhiteSpace(body) ? string.Empty : $" | body={CreateBodySnippet(body)}");
    }

    private static string CreateBodySnippet(string body, int maxLength = 240)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        string compact = System.Text.RegularExpressions.Regex.Replace(body, @"\s+", " ").Trim();
        if (compact.Length <= maxLength)
        {
            return compact;
        }

        return compact.Substring(0, maxLength) + "...";
    }

    private static void RepaintAllViews()
    {
        repaintQueued = false;
        try
        {
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
        }
        catch
        {
        }
    }

    private static void QueueRepaintAllViews()
    {
        if (repaintQueued)
        {
            return;
        }

        repaintQueued = true;
        EditorApplication.delayCall += RepaintAllViews;
    }
}
#endif
