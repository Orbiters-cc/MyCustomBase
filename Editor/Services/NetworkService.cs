#if UNITY_EDITOR
using Orbiters.Toolkit;
using Orbiters.Toolkit.Editor;
using Orbiters.Toolkit.Editor.Net;
using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Net.Http;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;

public enum NetworkRequestType
{
    UserInfo,
    AvatarDownload,
    AssetImageDownload,
    AssetDiscovery,
    VersionFetch,
    Upload,
    ConnectionCheck
}

public class NetworkService
{
    public static int GetTimeoutSeconds(NetworkRequestType type)
    {
        switch (type)
        {
            case NetworkRequestType.UserInfo: return 2;
            case NetworkRequestType.AvatarDownload: return 10;
            case NetworkRequestType.AssetImageDownload: return 10;
            case NetworkRequestType.AssetDiscovery: return 8;
            case NetworkRequestType.VersionFetch: return 5;
            case NetworkRequestType.Upload: return 300;
            case NetworkRequestType.ConnectionCheck: return 3;
            default: return 30;
        }
    }

    // Still a UnityWebRequest: OrbitersHttp follows redirects (to another server without the token), and trust must
    // come from the authenticated API's own answer.
    public async Task<VersionContentTrust.CreatorTrustSnapshot> FetchCreatorTrustAsync(string url, string authToken)
    {
        try
        {
            using (var request = UnityWebRequest.Get(url))
            {
                MCBRequestHeaders.SetAuthorization(request, authToken);
                request.timeout = GetTimeoutSeconds(NetworkRequestType.VersionFetch);
                request.redirectLimit = 0; // Trust must come from the authenticated API, never a file/CDN redirect.
                await MCBManagedRequest.SendUnityWebRequestAsync(request, url, MCBRequestPolicy.Backend("Verify version creator"));
                if (request.result != UnityWebRequest.Result.Success || request.responseCode != 200) return null;
                return JsonConvert.DeserializeObject<VersionContentTrust.CreatorTrustSnapshot>(request.downloadHandler.text);
            }
        }
        catch (Exception)
        {
            // Unknown trust requires the same explicit code consent as an untrusted creator. No cached fallback.
            return null;
        }
    }

    public async Task<(bool success, CustomBaseVersionResponse response, string error)> FetchVersionsAsync(string url, string authToken)
    {
        MCBLogger.Log($"[NetworkService] FetchVersionsAsync GET {SanitizeUrlForLogs(url)}");
        string body;
        try
        {
            body = await McbHttp.TextAsync(url, authToken, MCBRequestPolicy.Backend("Fetch versions"), GetTimeoutSeconds(NetworkRequestType.VersionFetch));
        }
        catch (OrbitersHttpException ex)
        {
            // A member who does not own the asset gets 403 {"code": "ACCESS_DENIED", "assetId"}: callers show the store link.
            // Other 403s (a Discord role, ...) keep their server message below.
            if (ex.StatusCode == 403 && TryReadAccessDenied(ex.Body, out string deniedAssetId))
            {
                MCBLogger.LogWarning($"[NetworkService] FetchVersionsAsync access denied: {McbHttp.Context(ex, url)}");
                return (false, null, AccessDeniedPrefix + deniedAssetId);
            }

            string httpContext = McbHttp.Context(ex, url);
            MCBLogger.LogError($"[NetworkService] FetchVersionsAsync failed: {httpContext}");

            // Try to extract specific error message from JSON body
            if (!string.IsNullOrEmpty(ex.Body))
            {
                try
                {
                    var errorObj = JsonConvert.DeserializeObject<AccessDeniedPayload>(ex.Body);
                    if (!string.IsNullOrEmpty(errorObj?.errorMessage)) return (false, null, $"{errorObj.errorMessage}\n{httpContext}");
                    if (!string.IsNullOrEmpty(errorObj?.error)) return (false, null, $"{errorObj.error}\n{httpContext}");
                }
                catch (JsonException) { /* not JSON */ }
            }

            switch (ex.StatusCode)
            {
                case 401:
                    return (false, null, $"Unauthorized while fetching versions.\n{httpContext}");
                case 404:
                    return (false, null, $"Version discovery endpoint returned 404.\n{httpContext}");
                case 500:
                    return (false, null, $"Server error while fetching versions.\n{httpContext}");
            }
            return (false, null, $"Version fetch request failed.\n{httpContext}");
        }
        catch (Exception ex) when (ex is UriFormatException || ex is ArgumentException)
        {
            MCBLogger.LogError($"[NetworkService] FetchVersionsAsync failed: {ex.Message} | url={SanitizeUrlForLogs(url)}");
            return (false, null, $"Version fetch request failed.\n{ex.Message}");
        }

        try
        {
            var response = JsonConvert.DeserializeObject<CustomBaseVersionResponse>(body);
            return (true, response, null);
        }
        catch (Exception e)
        {
            string parseContext = $"HTTP 200 | url={SanitizeUrlForLogs(url)}" + (CreateBodySnippet(body) is string snippet ? $" | body={snippet}" : string.Empty);
            MCBLogger.LogError($"[NetworkService] FetchVersionsAsync parse failure: {e.Message}. {parseContext}");
            return (false, null, $"Failed to parse version response: {e.Message}\n{parseContext}");
        }
    }

    /// <summary>Error of a version fetch the member has no access to, followed by the asset id.</summary>
    public const string AccessDeniedPrefix = "ACCESS_DENIED:";

    // Server error answers: {"error"} or {"errorMessage"}; access denials add "code" and "assetId".
    private class AccessDeniedPayload { public string error; public string assetId; public string errorMessage; public string code; }

    internal static bool TryReadAccessDenied(string body, out string assetId)
    {
        assetId = null;
        if (string.IsNullOrWhiteSpace(body)) return false;
        try
        {
            var payload = JsonConvert.DeserializeObject<AccessDeniedPayload>(body);
            if (payload?.code != "ACCESS_DENIED" || string.IsNullOrWhiteSpace(payload.assetId)) return false;
            assetId = payload.assetId.Trim();
            return true;
        }
        catch (Exception) { return false; }
    }

    public static string SanitizeUrlForLogs(string url)
    {
        if (string.IsNullOrEmpty(url))
        {
            return url;
        }

        return Regex.Replace(url, @"([?&]t=)([^&]+)", "$1<redacted>", RegexOptions.IgnoreCase);
    }

    internal static string CreateBodySnippet(string body, int maxLength = 240)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        string compact = Regex.Replace(body, @"\s+", " ").Trim();
        if (compact.Length <= maxLength)
        {
            return compact;
        }

        return compact.Substring(0, maxLength) + "...";
    }

    // --- Version downloads: no total time limit. An attempt ends when no byte arrives for a while; the next one resumes
    // with HTTP Range at the bytes already on disk (signed storage honours it), a bounded number of times. ---

    /// <summary>Seconds without a received byte before a download attempt is abandoned and retried.</summary>
    internal const double DownloadStallSeconds = 60d;
    /// <summary>Attempts per download: the first one and its retries.</summary>
    internal const int DownloadAttempts = 4;
    // The backend signs storage URLs for 300 s: a retry resumes there without asking (and counting at) the backend again.
    private const double SignedUrlReuseSeconds = 240d;
    private const int ErrorBodyLimit = 64 * 1024;

    /// <summary>How one attempt ended: the request and the signed storage hop it may redirect to.</summary>
    internal sealed class TransferAttempt
    {
        public long StatusCode, ContentLength = -1, Total = -1;
        public bool Answered, Redirected, Completed, Stalled, TooLarge, RangeIgnored, RangeMismatch, Encoded;
        public string Error, FinalUrl, Body;
        public byte[] Data;
    }

    /// <summary>The most a download may write when its size is not known: a version's whole expanded budget.</summary>
    internal const long MaxDownloadBytes = VersionArchiveBudget.DefaultMaxTotalBytes;

    private static string TooLargeError(long limit) =>
        "The download is larger than the " + Orbiters.Toolkit.Editor.Storage.ArchiveBudget.Format(limit) + " expected.";

    /// <summary>
    /// The bytes a download of <paramref name="expectedBytes"/> may take: the listed size of a package plus room for its ZIP
    /// headers (the listing sums its parts), or <see cref="MaxDownloadBytes"/> when the size is unknown.
    /// </summary>
    internal static long DownloadBudget(long expectedBytes) => expectedBytes > 0
        ? Math.Min(MaxDownloadBytes, expectedBytes + Math.Max(expectedBytes / 16, 1024 * 1024))
        : MaxDownloadBytes;

    /// <param name="maxBytes">The answer is refused once it grows past this many bytes (0: <see cref="MaxDownloadBytes"/>).
    /// Pass the exact size of a file verified by size afterwards, else <see cref="DownloadBudget"/>.</param>
    public async Task<(bool success, string error)> DownloadFileAsync(
        string url,
        string destinationPath,
        Action<float> onProgress = null,
        Action<ulong> onDownloadedBytes = null,
        string authToken = null,
        long maxBytes = 0)
    {
        long limit = maxBytes > 0 ? maxBytes : MaxDownloadBytes;
        bool succeeded = false;
        MCBDownloadTempFiles.Track(destinationPath);
        try
        {
            string directory = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            if (File.Exists(destinationPath)) File.Delete(destinationPath);

            string signedUrl = null, error = null;
            double signedAt = 0;
            long total = -1;
            bool answered = false, resumable = true;
            for (int attempt = 1; ; attempt++)
            {
                if (!resumable) SetFileLength(destinationPath, 0);
                long offset = FileLength(destinationPath);
                bool direct = signedUrl != null && EditorApplication.timeSinceStartup - signedAt < SignedUrlReuseSeconds;
                var result = await SendTransferAsync(direct ? signedUrl : url, direct ? null : authToken, target =>
                {
                    // Every hop writes at the offset: the body of a redirect answered before it is dropped.
                    SetFileLength(destinationPath, offset);
                    return MCBDownloadTempFiles.Attach(destinationPath, new UnityWebRequest(target, UnityWebRequest.kHttpVerbGET)
                    {
                        downloadHandler = new DownloadHandlerFile(destinationPath, offset > 0) { removeFileOnAbort = false }
                    });
                }, offset, Math.Max(1, limit - offset), running =>
                {
                    long received = offset + (long)running.downloadedBytes, length = ContentLength(running);
                    long expected = length >= 0 ? offset + length : total;
                    onProgress?.Invoke(expected > 0 ? Mathf.Clamp01((float)((double)received / expected)) : NormalizeDownloadProgress(running.downloadProgress));
                    onDownloadedBytes?.Invoke((ulong)received);
                });
                answered |= result.Answered;
                if (result.Redirected)
                {
                    signedUrl = result.FinalUrl;
                    signedAt = EditorApplication.timeSinceStartup;
                }
                if (result.Total > 0) total = result.Total;
                long code = result.StatusCode;
                bool storage = direct || result.Redirected;
                if (result.RangeIgnored || result.RangeMismatch || code == 416 || (offset > 0 && code == 200))
                {
                    if (code == 416 && total > 0 && offset == total) { succeeded = true; break; }
                    // This server cannot resume: start over, at once since nothing was kept.
                    resumable = false;
                    error = "The server could not resume the download.";
                    if (offset > 0) { attempt--; continue; }
                }
                else if (result.TooLarge || (total > limit && (code == 200 || code == 206)))
                {
                    error = TooLargeError(limit);
                    break;
                }
                else if (result.Completed && (code == 200 || code == 206))
                {
                    long received = FileLength(destinationPath);
                    if (received > limit) { error = TooLargeError(limit); break; }
                    if (total <= 0 || result.Encoded || received == total) { succeeded = true; break; }
                    error = $"The download ended early ({received} of {total} bytes).";
                }
                else if (code >= 300)
                {
                    // The error answer was written after the received bytes: keep its message, then drop it.
                    string body = ReadErrorBody(destinationPath, offset);
                    SetFileLength(destinationPath, offset);
                    error = ServerError(code, result.Error, body);
                    if (storage && code < 500) signedUrl = null; // an expired signature: ask the backend for a new one
                    if (!Retryable(code, storage)) break;
                }
                else
                {
                    error = TransferFailure(result);
                }

                if (attempt >= DownloadAttempts) break;
                MCBLogger.LogWarning($"[NetworkService] Download attempt {attempt} failed: {error} Resuming at {FileLength(destinationPath)} bytes, url = {SanitizeUrlForLogs(url)}");
                await Task.Delay(RetryDelay(attempt));
            }

            if (succeeded)
            {
                onProgress?.Invoke(1f);
                onDownloadedBytes?.Invoke((ulong)FileLength(destinationPath));
                return (true, null);
            }

            if (!answered) ReportUnreachable(url, "Download file", error);
            MCBLogger.LogError($"[NetworkService] {error} url = {SanitizeUrlForLogs(url)}");
            return (false, error);
        }
        catch (Exception ex)
        {
            MCBLogger.LogError($"[NetworkService] Download exception: {ex.Message}, url = {SanitizeUrlForLogs(url)}");
            return (false, $"Download exception: {ex.Message}");
        }
        finally
        {
            if (!succeeded)
            {
                try { if (File.Exists(destinationPath)) File.Delete(destinationPath); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            }
            // A file that could not be deleted stays tracked: it goes before the next reload.
            MCBDownloadTempFiles.Finish(destinationPath, succeeded || File.Exists(destinationPath));
        }
    }

    /// <param name="maxBytes">Larger answers are refused while they download (0: no limit).</param>
    public async Task<(bool success, byte[] data, string error)> DownloadBytesAsync(
        string url,
        Action<float> onProgress = null,
        Action<ulong> onDownloadedBytes = null,
        string authToken = null,
        long maxBytes = 0)
    {
        try
        {
            string error = null;
            bool answered = false;
            for (int attempt = 1; ; attempt++)
            {
                var result = await SendTransferAsync(url, authToken, target => new UnityWebRequest(target, UnityWebRequest.kHttpVerbGET)
                {
                    downloadHandler = new DownloadHandlerBuffer()
                }, 0, maxBytes, running =>
                {
                    onProgress?.Invoke(NormalizeDownloadProgress(running.downloadProgress));
                    onDownloadedBytes?.Invoke(running.downloadedBytes);
                });
                answered |= result.Answered;
                if (result.Completed && (maxBytes <= 0 || (result.Data?.Length ?? 0) <= maxBytes))
                {
                    byte[] data = result.Data ?? Array.Empty<byte>();
                    onProgress?.Invoke(1f);
                    onDownloadedBytes?.Invoke((ulong)data.Length);
                    return (true, data, null);
                }

                bool retry = true;
                if (result.TooLarge || result.Completed)
                {
                    error = $"The server's answer is larger than the {maxBytes / 1024} KB expected.";
                    retry = false;
                }
                else if (result.StatusCode >= 300)
                {
                    error = ServerError(result.StatusCode, result.Error, result.Body);
                    retry = Retryable(result.StatusCode, result.Redirected);
                }
                else
                {
                    error = TransferFailure(result);
                }

                if (!retry || attempt >= DownloadAttempts)
                {
                    if (!answered) ReportUnreachable(url, "Download bytes", error);
                    // The server knows the project's model and no version is made for it: the caller shows it, nothing broke.
                    if (result.StatusCode == 400 && error.Contains("match with any supported version")) MCBLogger.Log($"[NetworkService] {error}");
                    else MCBLogger.LogError($"[NetworkService] {error} url = {SanitizeUrlForLogs(url)}");
                    return (false, null, error);
                }
                MCBLogger.LogWarning($"[NetworkService] Download attempt {attempt} failed: {error} Retrying, url = {SanitizeUrlForLogs(url)}");
                await Task.Delay(RetryDelay(attempt));
            }
        }
        catch (Exception ex)
        {
            MCBLogger.LogError($"[NetworkService] Download bytes exception: {ex.Message}, url = {SanitizeUrlForLogs(url)}");
            return (false, null, $"Download exception: {ex.Message}");
        }
    }

    /// <summary>
    /// One attempt with stall detection instead of a whole-request time limit: the request (authorized redirects to signed
    /// storage are followed without the token) is aborted once no byte arrived for <see cref="DownloadStallSeconds"/>, when
    /// a resumed (<paramref name="offset"/>) answer restarts the whole file, or when it grows past <paramref name="maxBytes"/>.
    /// </summary>
    private static async Task<TransferAttempt> SendTransferAsync(string url, string authToken, Func<string, UnityWebRequest> create,
        long offset, long maxBytes, Action<UnityWebRequest> progress)
    {
        var attempt = new TransferAttempt();
        UnityWebRequest watched = null;
        ulong seen = 0;
        double movedAt = 0;
        bool aborted = false;
        int hops = 0;
        using (var request = await MCBManagedRequest.SendAuthorizedAsync(target =>
               {
                   hops++;
                   attempt.FinalUrl = target;
                   var hop = create(target);
                   hop.timeout = 0;
                   if (offset > 0) hop.SetRequestHeader("Range", "bytes=" + offset + "-");
                   return hop;
               }, url, authToken, MCBRequestPolicy.Transfer("Download"), running =>
               {
                   double now = EditorApplication.timeSinceStartup;
                   if (running != watched || running.downloadedBytes != seen)
                   {
                       watched = running;
                       seen = running.downloadedBytes;
                       movedAt = now;
                   }
                   if (aborted) return;
                   long code = running.responseCode;
                   bool content = code == 200 || code == 206;
                   if (content && offset > 0 && code == 200) attempt.RangeIgnored = aborted = true;
                   else if (content && maxBytes > 0 && ((long)seen > maxBytes || ContentLength(running) > maxBytes)) attempt.TooLarge = aborted = true;
                   else if (IsStalled(movedAt, now)) attempt.Stalled = aborted = true;
                   if (aborted) running.Abort();
                   else if (content) progress?.Invoke(running);
               }))
        {
            attempt.StatusCode = request.responseCode;
            attempt.Redirected = hops > 1;
            attempt.Answered = request.responseCode > 0 || attempt.Redirected;
            attempt.Error = request.error;
            attempt.Completed = !aborted && request.result == UnityWebRequest.Result.Success;
            attempt.ContentLength = ContentLength(request);
            string encoding = request.GetResponseHeader("Content-Encoding");
            attempt.Encoded = !string.IsNullOrEmpty(encoding) && !string.Equals(encoding, "identity", StringComparison.OrdinalIgnoreCase);
            if (attempt.StatusCode == 200) attempt.Total = attempt.ContentLength;
            else if (attempt.StatusCode == 206) attempt.RangeMismatch = !TryParseContentRange(request.GetResponseHeader("Content-Range"), offset, out attempt.Total);
            if (request.downloadHandler is DownloadHandlerBuffer buffer)
            {
                if (attempt.Completed) attempt.Data = buffer.data;
                else
                {
                    try { attempt.Body = buffer.text; } catch (Exception) { /* aborted: no body */ }
                }
            }
        }
        return attempt;
    }

    internal static bool IsStalled(double movedAt, double now) => now - movedAt > DownloadStallSeconds;

    /// <summary>"bytes start-end/total": a resumed answer must start exactly at the bytes already on disk.</summary>
    internal static bool TryParseContentRange(string header, long offset, out long total)
    {
        total = -1;
        var match = Regex.Match(header ?? string.Empty, @"^\s*bytes\s+(\d+)-(\d+)/(\d+|\*)\s*$", RegexOptions.IgnoreCase);
        if (!match.Success || !long.TryParse(match.Groups[1].Value, out long start) || start != offset) return false;
        if (long.TryParse(match.Groups[3].Value, out long size)) total = size;
        return true;
    }

    /// <summary>The server's {"errorMessage"} or {"error"} (an update request, a model mismatch, ...), else the HTTP status.</summary>
    internal static string ServerError(long code, string requestError, string body)
    {
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                var payload = JsonConvert.DeserializeObject<AccessDeniedPayload>(body);
                if (!string.IsNullOrEmpty(payload?.errorMessage)) return payload.errorMessage;
                if (!string.IsNullOrEmpty(payload?.error)) return payload.error;
            }
            catch (Exception) { /* not JSON: storage errors are XML */ }
        }
        return $"Download failed: HTTP {code} {requestError}".TrimEnd();
    }

    /// <summary>The text of an error answer a disk download wrote after the <paramref name="offset"/> bytes it had.</summary>
    internal static string ReadErrorBody(string path, long offset)
    {
        try
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                long length = stream.Length - offset;
                if (length <= 0 || length > ErrorBodyLimit) return null;
                stream.Position = offset;
                var bytes = new byte[length];
                int read = 0, count;
                while (read < bytes.Length && (count = stream.Read(bytes, read, bytes.Length - read)) > 0) read += count;
                return System.Text.Encoding.UTF8.GetString(bytes, 0, read);
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return null; }
    }

    // Server hiccups and dropped connections are retried; a storage 4xx is usually an expired signature a new redirect fixes.
    private static bool Retryable(long code, bool storage) => code == 0 || code == 408 || code == 429 || code >= 500 || (storage && code >= 400);

    private static TimeSpan RetryDelay(int attempt) => TimeSpan.FromSeconds(1 << Math.Min(attempt - 1, 4));

    private static string TransferFailure(TransferAttempt result) => result.Stalled
        ? $"The download stopped: no data arrived for {DownloadStallSeconds:0} seconds."
        : $"The connection was lost ({(string.IsNullOrEmpty(result.Error) ? "no answer" : result.Error)}).";

    // Every attempt failed before any server answered: MCB is offline, as for other backend requests.
    private static void ReportUnreachable(string url, string context, string error) =>
        MCBManagedRequest.ReportException(url, new IOException(error ?? "No answer."), MCBRequestPolicy.Backend(context));

    private static long ContentLength(UnityWebRequest request) =>
        long.TryParse(request.GetResponseHeader("Content-Length"), out long length) && length >= 0 ? length : -1;

    private static long FileLength(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;

    private static void SetFileLength(string path, long length)
    {
        using (var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read)) stream.SetLength(length);
    }

    private static float NormalizeDownloadProgress(float progress)
    {
        if (float.IsNaN(progress) || progress < 0f)
        {
            return 0f;
        }

        return Mathf.Clamp01(progress);
    }
    
    // --- Creator Mode Upload: streaming multipart with progress, cancel and stall detection ---

    /// <summary>Seconds without any uploaded-bytes movement before a staged part is considered stalled and aborted.</summary>
    private const double UploadStallTimeoutSeconds = 120d;

    /// <summary>
    /// Uploads a version package as multipart/form-data ("metadata" JSON field + "packageFile" zip part), streamed from the
    /// zip itself by Orbiters Toolkit (<see cref="OrbitersHttp.UploadMultipartAsync"/>): the same body, byte for byte, as
    /// the file the previous uploader wrote first, without that copy. Stopped when nothing moved for
    /// <see cref="OrbitersHttp.StallSeconds"/>.
    /// </summary>
    public async Task<(bool success, string serverResponse, string error, bool cancelled)> SubmitNewVersionStreamingAsync(
        string url,
        string authToken,
        string zipFilePath,
        string metadataJson,
        Action<float, ulong> onProgress = null,
        System.Threading.CancellationToken cancellationToken = default)
    {
        // Production sits behind Cloudflare, which refuses request bodies over 100 MB: a larger package is staged in parts
        // first, and the upload then names it instead of carrying it.
        string stagedId = null;
        long packageBytes = new FileInfo(zipFilePath).Length;
        if (packageBytes > StageAbovePackageBytes)
        {
            var staged = await StagePackageAsync(zipFilePath, authToken, onProgress, cancellationToken);
            if (!staged.success) return (false, null, staged.error, staged.cancelled);
            stagedId = staged.uploadId;
            url += (url.Contains("?") ? "&" : "?") + "packageUpload=" + Uri.EscapeDataString(stagedId);
        }

        var parts = new System.Collections.Generic.List<OrbitersFormPart> { OrbitersFormPart.Field("metadata", metadataJson) };
        if (stagedId == null) parts.Add(OrbitersFormPart.File("packageFile", zipFilePath, Path.GetFileName(zipFilePath), "application/zip"));
        // A staged package already reported its bytes; the small form that names it only finishes the bar.
        Action<long, long> progress = null;
        if (stagedId == null && onProgress != null)
            progress = (sent, total) => onProgress(total > 0 ? Mathf.Clamp01((float)((double)sent / total)) : 0f, (ulong)Math.Max(0, sent));
        OrbitersTransferResult result;
        try
        {
            result = await OrbitersHttp.UploadMultipartAsync(url, authToken, parts, progress, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is UriFormatException || ex is ArgumentException)
        {
            MCBManagedRequest.ReportException(url, ex, MCBRequestPolicy.Backend("Upload version"));
            return (false, null, $"Upload failed to start: {ex.Message}", false);
        }

        onProgress?.Invoke(1f, stagedId == null ? (ulong)Math.Max(0, result.Bytes) : (ulong)packageBytes);
        if (result.Cancelled) return (false, null, "The upload was cancelled.", true);
        // An answer proves the server reachable. No answer takes MCB offline, as a failed UnityWebRequest did, unless the
        // upload stalled: a stall never did.
        if (UploadStalled(result)) MCBConnectivityMonitor.ReportAnswer(url, result.StatusCode, result.Error, MCBRequestPolicy.Transfer("Upload version"));
        else MCBConnectivityMonitor.ReportAnswer(url, result.StatusCode, result.Error, MCBRequestPolicy.Backend("Upload version"));

        if (!result.Success)
        {
            string serverMessage = CreateBodySnippet(result.Body, 500);
            string error = result.StatusCode > 0 ? $"Upload failed: [{result.StatusCode}] {result.Error}" : result.Error;
            if (!string.IsNullOrWhiteSpace(serverMessage)) error += $" | {serverMessage}";
            return (false, result.Body, error, false);
        }

        return (true, result.Body, null, false);
    }

    /// <summary>
    /// Whether an upload ended because nothing moved for <see cref="OrbitersHttp.StallSeconds"/>, read from this upload's
    /// own result: no answer, not cancelled, not cut off, and OrbitersHttp's stall message (its result has no stall flag).
    /// A connection that failed or broke off says so in other words.
    /// </summary>
    internal static bool UploadStalled(OrbitersTransferResult result) =>
        result != null && !result.Success && !result.Cancelled && !result.CutOff && result.StatusCode == 0 &&
        (result.Error ?? string.Empty).StartsWith("The upload timed out:", StringComparison.Ordinal);

    /// <summary>Packages above this go up in parts (Cloudflare's 100 MB request limit in front of production).</summary>
    private const long StageAbovePackageBytes = 90L * 1024 * 1024;
    private const int StagedPartAttempts = 3;

    // The answer to POST /package-uploads.
    private sealed class StagedUpload { public string uploadId; public int partBytes, parts; }

    /// <summary>
    /// Stages a package on the server in parts (POST /package-uploads with its size and SHA-256, then each part as
    /// PUT /package-uploads/{id}/parts/{index}), retrying a part that failed in transit; returns the id the upload names.
    /// </summary>
    private async Task<(bool success, string uploadId, string error, bool cancelled)> StagePackageAsync(string zipFilePath, string authToken,
        Action<float, ulong> onProgress, System.Threading.CancellationToken cancellationToken)
    {
        long size = new FileInfo(zipFilePath).Length;
        string hash = await Task.Run(() => ContentHash.Proof(zipFilePath), cancellationToken);
        string root = MCBUtils.getApiUrl() + "/package-uploads";
        StagedUpload staged;
        try
        {
            staged = await McbHttp.JsonAsync<StagedUpload>(HttpMethod.Post, root, authToken, new { size, sha256 = hash },
                MCBRequestPolicy.Backend("Stage version package"), GetTimeoutSeconds(NetworkRequestType.VersionFetch), cancellationToken);
        }
        catch (OrbitersHttpException ex) { return (false, null, $"Upload failed: [{ex.StatusCode}] {ex.Message} | {CreateBodySnippet(ex.Body, 500)}", false); }
        catch (OperationCanceledException) { return (false, null, "The upload was cancelled.", true); }
        catch (JsonException ex) { return (false, null, $"Upload failed: the server's answer was not understood ({ex.Message}).", false); }
        if (staged == null || string.IsNullOrEmpty(staged.uploadId) || staged.partBytes <= 0 || staged.parts <= 0)
            return (false, null, "Upload failed: the server did not say how to send the package in parts.", false);
        string uploadId = staged.uploadId;
        int partBytes = staged.partBytes, parts = staged.parts;
        // OrbitersHttp sends no raw (non-multipart) body yet: each part is a UnityWebRequest PUT of its bytes.
        var buffer = new byte[partBytes];
        using (var file = File.OpenRead(zipFilePath))
        {
            for (int part = 0; part < parts; part++)
            {
                long offset = (long)part * partBytes;
                int length = (int)Math.Min(partBytes, size - offset);
                file.Position = offset;
                for (int read = 0; read < length;)
                {
                    int count = file.Read(buffer, read, length - read);
                    if (count <= 0) return (false, null, "The package file changed while it was uploading.", false);
                    read += count;
                }
                byte[] data = buffer;
                if (length != partBytes)
                {
                    data = new byte[length];
                    Buffer.BlockCopy(buffer, 0, data, 0, length);
                }
                string url = root + "/" + Uri.EscapeDataString(uploadId) + "/parts/" + part;
                string error = null;
                for (int attempt = 1; attempt <= StagedPartAttempts; attempt++)
                {
                    using (var put = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPUT))
                    {
                        put.uploadHandler = new UploadHandlerRaw(data);
                        put.downloadHandler = new DownloadHandlerBuffer();
                        put.SetRequestHeader("Content-Type", "application/octet-stream");
                        MCBRequestHeaders.SetAuthorization(put, authToken);
                        put.timeout = 0; // stall detection replaces the fixed timeout
                        var end = await OrbitersTransfer.WaitAsync(put, put.SendWebRequest(),
                            running => onProgress?.Invoke(Mathf.Clamp01((offset + (long)running.uploadedBytes) / (float)size), (ulong)offset + running.uploadedBytes),
                            cancellationToken, UploadStallTimeoutSeconds, upload: true);
                        if (end == OrbitersTransfer.End.Cancelled) return (false, null, "The upload was cancelled.", true);
                        if (end == OrbitersTransfer.End.Done && put.result == UnityWebRequest.Result.Success) { error = null; break; }
                        error = end == OrbitersTransfer.End.Stalled
                            ? $"The upload timed out: no data was sent for {UploadStallTimeoutSeconds:0} seconds."
                            : $"Upload failed: [{put.responseCode}] {put.error} | {CreateBodySnippet(put.downloadHandler?.text, 500)}";
                        // A refusal (wrong part, unknown package) does not get better on retry.
                        if (put.responseCode >= 400 && put.responseCode < 500) break;
                    }
                }
                if (error != null) return (false, null, $"Part {part + 1} of {parts}: {error}", false);
            }
        }
        return (true, uploadId, null, false);
    }

    public async Task<(bool success, CustomBaseVersion version, string error)> UpdateCreatorVersionMetadataAsync(string url, string authToken, string title, string changelog)
    {
        var payload = new CreatorVersionMetadataUpdateRequest
        {
            title = title,
            changelog = changelog ?? string.Empty
        };

        CreatorVersionMetadataUpdateResponse response;
        try
        {
            // MCB's 300 s, as before: McbHttp sends it as a call without a limit of its own (OrbitersHttp's API limit is 90 s).
            response = await McbHttp.JsonAsync<CreatorVersionMetadataUpdateResponse>(HttpMethod.Put, url, authToken, payload,
                MCBRequestPolicy.Backend("Update version metadata"), GetTimeoutSeconds(NetworkRequestType.Upload));
        }
        catch (OrbitersHttpException ex)
        {
            string serverMessage = CreateBodySnippet(ex.Body, 500);
            string error = $"Update failed: [{ex.StatusCode}] {ex.Message}";
            if (!string.IsNullOrWhiteSpace(serverMessage))
            {
                error += $" | {serverMessage}";
            }
            return (false, null, error);
        }
        catch (JsonException ex)
        {
            return (false, null, $"Failed to parse update response: {ex.Message}");
        }

        if (response?.version == null)
        {
            return (false, null, "The server did not return the updated version.");
        }

        return (true, response.version, null);
    }

    public async Task<(bool success, CustomBaseVersion version, string error)> UpdateCreatorVersionStatsAsync(string url, string authToken, CustomBaseStats stats, int revision = 1)
    {
        if (stats == null)
        {
            return (false, null, "Base stats are required.");
        }

        var payload = BuildCreatorVersionStatsRequest(stats, revision);

        CreatorVersionMetadataUpdateResponse response;
        try
        {
            response = await McbHttp.JsonAsync<CreatorVersionMetadataUpdateResponse>(HttpMethod.Put, url, authToken, payload,
                MCBRequestPolicy.Backend("Update version base stats"), GetTimeoutSeconds(NetworkRequestType.Upload));
        }
        catch (OrbitersHttpException ex)
        {
            return (false, null, StatsUpdateError(ex.StatusCode, ex.Message, ex.Body));
        }
        catch (JsonException ex)
        {
            return (false, null, $"Failed to parse stats update response: {ex.Message}");
        }

        return ValidateCreatorVersionStatsResponse(response?.version, stats);
    }

    /// <summary>
    /// What the creator reads when a stats submit fails. A refusal (4xx) is the server's own sentence, such as
    /// "This version was replaced...", without status code or raw JSON; any other failure keeps both for a report.
    /// </summary>
    internal static string StatsUpdateError(int statusCode, string message, string body)
    {
        if (statusCode >= 400 && statusCode < 500)
        {
            string sentence = null;
            try
            {
                var json = string.IsNullOrWhiteSpace(body) ? null : Newtonsoft.Json.Linq.JObject.Parse(body);
                sentence = json?.Value<string>("error") ?? json?.Value<string>("message");
            }
            catch (JsonException) { }
            if (string.IsNullOrWhiteSpace(sentence)) sentence = message;
            if (!string.IsNullOrWhiteSpace(sentence)) return sentence.Trim();
        }

        string error = $"Stats update failed: [{statusCode}] {message}";
        string serverMessage = CreateBodySnippet(body, 500);
        return string.IsNullOrWhiteSpace(serverMessage) ? error : $"{error} | {serverMessage}";
    }

    internal static object BuildCreatorVersionStatsRequest(CustomBaseStats stats, int revision)
    {
        return new CreatorVersionStatsUpdateRequest
        {
            stats = stats,
            revision = revision > 0 ? revision : 1
        };
    }

    internal static (bool success, CustomBaseVersion version, string error) ValidateCreatorVersionStatsResponse(CustomBaseVersion returnedVersion, CustomBaseStats sentStats)
    {
        if (returnedVersion == null)
        {
            return (false, null, "The server did not return the updated version.");
        }

        if (sentStats != null && (returnedVersion.stats == null || returnedVersion.stats.original == null || returnedVersion.stats.custom == null))
        {
            return (false, null, "This server does not store base stats yet.");
        }

        return (true, returnedVersion, null);
    }

    private class CreatorVersionMetadataUpdateRequest
    {
        public string title;
        public string changelog;
    }

    private class CreatorVersionStatsUpdateRequest
    {
        public CustomBaseStats stats;
        public int revision;
    }

    private class CreatorVersionMetadataUpdateResponse
    {
        public CustomBaseVersion version;
    }

    public class CheckConnectionResponse
    {
        public string state;
        public string latestVersion;
        public string updateMessage;
        public string supportStatus;
    }

    public async Task<CheckConnectionResponse> CheckConnectionDetailedAsync(string url, string authToken = null)
    {
        try
        {
            string text;
            try
            {
                text = await McbHttp.TextAsync(url, authToken, MCBRequestPolicy.Backend("Check connection"), GetTimeoutSeconds(NetworkRequestType.ConnectionCheck));
            }
            // The sign-in ended: MCB shows it and asks to sign in again. Nothing failed.
            catch (OrbitersHttpException ex) when (ex.StatusCode == 401)
            {
                MCBLogger.Log("[MCB] Connection check: the sign-in has ended.");
                return new CheckConnectionResponse { state = "disconnected" };
            }
            catch (OrbitersHttpException ex)
            {
                MCBLogger.LogWarning($"[MCB] Connection check failed: [{ex.StatusCode}] [url: {SanitizeUrlForLogs(url)}] {ex.Message} {(string.IsNullOrEmpty(ex.Body) ? string.Empty : "- " + ex.Body)}");
                return new CheckConnectionResponse { state = "disconnected" };
            }

            CheckConnectionResponse resp = null;
            try { resp = JsonConvert.DeserializeObject<CheckConnectionResponse>(text); }
            catch (Exception jex)
            {
                MCBLogger.LogWarning($"[MCB] Invalid connection check response JSON: {jex.Message}");
                return new CheckConnectionResponse { state = "disconnected" };
            }
            if (resp == null || string.IsNullOrEmpty(resp.state))
            {
                MCBLogger.LogWarning("[MCB] Connection check response missing 'state'.");
                return new CheckConnectionResponse { state = "disconnected" };
            }
            if (resp.state == "connected" || resp.state == "limited" || resp.state == "disconnected") return resp;
            MCBLogger.LogWarning($"[MCB] Connection check returned unexpected state '{resp.state}'. Treating as disconnected.");
            return new CheckConnectionResponse { state = "disconnected" };
        }
        catch (Exception ex)
        {
            MCBLogger.LogWarning($"[MCB] Connection check error: {ex.Message}");
            return new CheckConnectionResponse { state = "disconnected" };
        }
    }

    public async Task<string> CheckConnectionAsync(string url, string authToken = null)
    {
        var response = await CheckConnectionDetailedAsync(url, authToken);
        return response != null && !string.IsNullOrEmpty(response.state) ? response.state : "disconnected";
    }

}

/// <summary>
/// Version downloads staged in the system temp folder (mcb_dl_*.zip, mcb-mesh-delivery-*, ...). A domain reload ends a
/// running download, or the work that would have used and deleted its file, without any cleanup: the version's data (plain
/// meshes unencrypted) would stay in %TEMP%. The files of this editor's downloads are deleted before the reload (or right
/// after it, while the aborted request still held them), and leftovers of crashed editors are swept on load once a day old.
/// </summary>
[InitializeOnLoad]
public static class MCBDownloadTempFiles
{
    private const string PendingSessionKey = "MCB.DownloadTempFiles.Pending";
    private static readonly TimeSpan StaleAge = TimeSpan.FromDays(1);
    private static readonly (string prefix, string extension)[] StaleFiles =
        { ("mcb_dl_", ".zip"), ("mcb_upload_", ".zip"), ("mcb-rekey-", ".fbx"), ("mcb-logic-", ".unitypackage") };
    private static readonly string[] StagingFolderPrefixes = { "mcb-mesh-delivery-", "mcb-source-support-" };
    // Tracked files and the request writing each (null once finished): another editor's downloads are never touched.
    private static readonly System.Collections.Generic.Dictionary<string, UnityWebRequest> Tracked =
        new System.Collections.Generic.Dictionary<string, UnityWebRequest>(StringComparer.OrdinalIgnoreCase);

    static MCBDownloadTempFiles()
    {
        AssemblyReloadEvents.beforeAssemblyReload += DeleteTracked;
        // Only when there is something to do: files a reload left behind, or the first sweep of this editor session.
        if (!string.IsNullOrEmpty(SessionState.GetString(PendingSessionKey, string.Empty)) || !SessionState.GetBool(SweptSessionKey, false))
            OrbitersEditorHost.Once("MCB download files", Sweep);
    }

    // Leftovers of crashed editors are a day old at least: one listing of the temp folder per editor session is enough.
    private const string SweptSessionKey = "MCB.DownloadTempFiles.Swept";

    /// <summary>Marks <paramref name="path"/> as a file of a download (or download work) running in this editor.</summary>
    public static void Track(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        lock (Tracked) Tracked[Path.GetFullPath(path)] = null;
    }

    internal static UnityWebRequest Attach(string path, UnityWebRequest request)
    {
        lock (Tracked) Tracked[Path.GetFullPath(path)] = request;
        return request;
    }

    /// <summary>
    /// The download of <paramref name="path"/> ended. A file in the temp folder stays tracked until a reload, unless its
    /// caller removed it: the reload would also end the work that reads and deletes it.
    /// </summary>
    public static void Finish(string path, bool succeeded)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        string fullPath = Path.GetFullPath(path);
        lock (Tracked)
        {
            if (succeeded && IsInTemp(fullPath)) Tracked[fullPath] = null;
            else Tracked.Remove(fullPath);
            foreach (string gone in Tracked.Where(entry => entry.Value == null && !File.Exists(entry.Key) && !Directory.Exists(entry.Key)).Select(entry => entry.Key).ToList())
                Tracked.Remove(gone);
        }
    }

    private static void DeleteTracked()
    {
        System.Collections.Generic.KeyValuePair<string, UnityWebRequest>[] entries;
        lock (Tracked)
        {
            entries = Tracked.ToArray();
            Tracked.Clear();
        }

        var left = new System.Collections.Generic.List<string>();
        foreach (var entry in entries)
        {
            // Aborting releases the file the native download handler still holds open.
            try
            {
                entry.Value?.Abort();
                entry.Value?.Dispose();
            }
            catch (Exception) { }
            if (!TryDelete(entry.Key)) left.Add(entry.Key);
        }
        SessionState.SetString(PendingSessionKey, string.Join("\n", left));
    }

    private static void Sweep()
    {
        string pending = SessionState.GetString(PendingSessionKey, string.Empty);
        SessionState.EraseString(PendingSessionKey);
        foreach (string path in pending.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries)) TryDelete(path);
        if (SessionState.GetBool(SweptSessionKey, false)) return;
        SessionState.SetBool(SweptSessionKey, true);

        try
        {
            string temp = Path.GetTempPath();
            DateTime staleBefore = DateTime.UtcNow - StaleAge;
            // One listing of the temp folder, which can be large: every name MCB stages there starts with "mcb".
            foreach (string entry in Directory.EnumerateFileSystemEntries(temp, "mcb*", SearchOption.TopDirectoryOnly).ToList())
            {
                string name = Path.GetFileName(entry);
                bool ours = File.Exists(entry)
                    ? StaleFiles.Any(file => name.StartsWith(file.prefix, StringComparison.OrdinalIgnoreCase) && name.EndsWith(file.extension, StringComparison.OrdinalIgnoreCase))
                    : StagingFolderPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
                if (ours && File.GetLastWriteTimeUtc(entry) < staleBefore) TryDelete(entry);
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            MCBLogger.LogWarning($"[NetworkService] Could not sweep stale download files: {ex.Message}");
        }
    }

    /// <summary>Deletes the file or folder, and the download's staging folder in the temp folder when it is in one.</summary>
    /// <returns>False when something is still in use; nothing is thrown.</returns>
    internal static bool TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
            else if (Directory.Exists(path)) Directory.Delete(path, true);
            string staging = StagingFolderOf(path);
            if (staging != null && Directory.Exists(staging)) Directory.Delete(staging, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string StagingFolderOf(string path)
    {
        string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        for (string folder = Path.GetDirectoryName(Path.GetFullPath(path)); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            if (!string.Equals(Path.GetDirectoryName(folder), temp, StringComparison.OrdinalIgnoreCase)) continue;
            string name = Path.GetFileName(folder);
            return StagingFolderPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) ? folder : null;
        }
        return null;
    }

    private static bool IsInTemp(string fullPath) =>
        fullPath.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase);
}

public static class EditorAsyncExtensions
{
    public static TaskAwaiter GetAwaiter(this AsyncOperation asyncOp)
    {
        var tcs = new TaskCompletionSource<object>();
        asyncOp.completed += obj => { tcs.SetResult(null); };
        return ((Task)tcs.Task).GetAwaiter();
    }
}
#endif
