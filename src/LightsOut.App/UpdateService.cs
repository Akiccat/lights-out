using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using LightsOut.Core;

namespace LightsOut.App;

internal sealed record UpdateRelease(string Tag, Version Version, string AssetName, string AssetUrl, long AssetSize, string? Sha256, string PageUrl);

/// <summary>
/// 在线更新：只读 GitHub Releases。检查用 /releases/latest（自动排除草稿与预发布），
/// 下载后核对资产大小与 API 返回的 sha256 摘要，解压到 local/update/stage，最后由便携启动器在
/// 本进程退出后替换 app 目录并重新启动。local/ 下的设置与会话记录不在更新包内，原地保留。
/// </summary>
internal static class UpdateService
{
    private const string ReleasesApi = "https://api.github.com/repos/Akiccat/lights-out/releases/latest";
    private const string ReleasesWeb = "https://github.com/Akiccat/lights-out/releases/latest";
    private const string ReleasesDownload = "https://github.com/Akiccat/lights-out/releases/download";
    private static readonly string UpdateDir = Path.Combine(ProductPaths.Root, "local", "update");
    private static readonly string StageDir = Path.Combine(UpdateDir, "stage");
    private static readonly string ZipPath = Path.Combine(UpdateDir, "download.zip");
    private static readonly string ResultPath = Path.Combine(UpdateDir, "result.txt");

    public static string UserAgent => "LightsOut/" + App.ReleaseVersion;

    /// <summary>自动更新依赖便携包根目录的 LightsOut.exe 启动器。</summary>
    public static string? PortableBlockReason() =>
        File.Exists(Path.Combine(ProductPaths.Root, "LightsOut.portable"))
            ? null : "自动更新只支持便携包（缺少 LightsOut.portable）。";

    /// <summary>上次更新器留下的失败原因；读取后由启动清理删掉整个 local/update。</summary>
    public static string? ConsumeLastResult()
    {
        try
        {
            if (!File.Exists(ResultPath)) return null;
            var text = File.ReadAllText(ResultPath).Trim();
            return text.StartsWith("error:", StringComparison.Ordinal) ? text[6..].Trim() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static void Cleanup()
    {
        try
        {
            // 有暂存记录说明更新器还没跑完（例如上次中途被杀），留给它继续；其余情况清掉上次遗留，
            // 但保留可续传的下载残包（download.zip + download.src），重新打开后点更新仍能接着下。
            if (Directory.Exists(StageDir) && File.Exists(Path.Combine(StageDir, "LightsOut.portable"))) return;
            if (!Directory.Exists(UpdateDir)) return;
            foreach (var entry in Directory.GetFileSystemEntries(UpdateDir))
            {
                var name = Path.GetFileName(entry);
                if (name.Equals("download.zip", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("download.src", StringComparison.OrdinalIgnoreCase)) continue;
                try { if (Directory.Exists(entry)) Directory.Delete(entry, recursive: true); else File.Delete(entry); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>返回比当前版本新的 Release；已是最新或本地版本更高时返回 null。</summary>
    public static async Task<UpdateRelease?> FetchNewerAsync(CancellationToken token)
    {
        try { return await FetchViaApiAsync(token); }
        catch (RateLimitException limited)
        {
            // 匿名 API 每出口 IP 每小时只有 60 次（共享代理出口很容易用完）；换成网页重定向通道，它不占这个配额。
            try { return await FetchViaWebAsync(token); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new InvalidOperationException($"{limited.Message}；网页通道也未能确认最新版本：{ex.Message}");
            }
        }
    }

    private sealed class RateLimitException(string message) : Exception(message);

    private static async Task<UpdateRelease?> FetchViaApiAsync(CancellationToken token)
    {
        using var document = await GetJsonAsync(ReleasesApi, token);
        var root = document.RootElement;
        var tag = root.TryGetProperty("tag_name", out var tagProperty) ? tagProperty.GetString() : null;
        if (string.IsNullOrWhiteSpace(tag) || !Version.TryParse(tag.TrimStart('v', 'V'), out var version))
            throw new InvalidDataException("发布标签格式无法识别。");
        if (!Version.TryParse(App.ReleaseVersion, out var current) || version <= current) return null;

        string? name = null, url = null, digest = null;
        long size = 0;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var assetName = asset.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                if (assetName is null || !assetName.StartsWith("LightsOut-", StringComparison.OrdinalIgnoreCase)
                    || !assetName.EndsWith("-win-x64.zip", StringComparison.OrdinalIgnoreCase)) continue;
                if (name is null || assetName.Contains(version.ToString(3), StringComparison.Ordinal))
                {
                    name = assetName;
                    url = asset.TryGetProperty("browser_download_url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
                    size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var bytes) ? bytes : 0;
                    digest = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
                    if (assetName.Contains(version.ToString(3), StringComparison.Ordinal)) break;
                }
            }
        }
        if (name is null || url is null) throw new InvalidOperationException($"{tag} 的发布里没有 Windows 便携包。");
        var sha256 = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..] : null;
        var page = root.TryGetProperty("html_url", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString() ?? "" : "";
        return new UpdateRelease(tag, version, name, url, size, sha256, page);
    }

    /// <summary>
    /// 网页通道兜底：/releases/latest 会 302 到 /releases/tag/vX.Y.Z，不需要 API 配额。
    /// 资产地址按发布工作流的固定命名拼出，大小用响应头探测；拿不到官方 sha256，由 Stage 的包内版本标记兜底校验。
    /// </summary>
    private static async Task<UpdateRelease?> FetchViaWebAsync(CancellationToken token)
    {
        Uri? location = null;
        Exception? failure = null;
        foreach (var useProxy in new[] { true, false })
        {
            try
            {
                using var client = new HttpClient(new HttpClientHandler { UseProxy = useProxy, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };
                client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
                using var response = await client.GetAsync(ReleasesWeb, HttpCompletionOption.ResponseHeadersRead, token);
                if (response.Headers.Location is { } target)
                {
                    location = target.IsAbsoluteUri ? target : new Uri(new Uri(ReleasesWeb), target);
                    break;
                }
                throw new HttpRequestException($"网页通道返回 {(int)response.StatusCode} {response.ReasonPhrase}。");
            }
            catch (HttpRequestException ex) { failure = ex; }
            catch (TaskCanceledException) when (!token.IsCancellationRequested)
            { failure = new TimeoutException("连接 GitHub 超时。"); }
        }
        if (location is null) throw failure ?? new HttpRequestException("无法连接 GitHub。");
        var segments = location.AbsolutePath.TrimEnd('/').Split('/');
        var tag = segments.Length >= 2 && segments[^2] == "tag" ? segments[^1] : "";
        if (string.IsNullOrWhiteSpace(tag) || !Version.TryParse(tag.TrimStart('v', 'V'), out var version))
            throw new InvalidDataException("网页通道返回的版本标签无法识别。");
        if (!Version.TryParse(App.ReleaseVersion, out var current) || version <= current) return null;

        var assetName = $"LightsOut-{version.ToString(3)}-win-x64.zip";
        var assetUrl = $"{ReleasesDownload}/{tag}/{assetName}";
        long size = 0;
        foreach (var useProxy in new[] { true, false })
        {
            try
            {
                using var client = new HttpClient(new HttpClientHandler { UseProxy = useProxy }) { Timeout = TimeSpan.FromSeconds(20) };
                client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
                using var probe = await client.GetAsync(assetUrl, HttpCompletionOption.ResponseHeadersRead, token);
                if (probe.IsSuccessStatusCode) { size = probe.Content.Headers.ContentLength ?? 0; break; }
            }
            catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException) && !token.IsCancellationRequested) { }
        }
        return new UpdateRelease(tag, version, assetName, assetUrl, size, null, $"https://github.com/Akiccat/lights-out/releases/tag/{tag}");
    }

    private static string DescribeReset(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues("X-RateLimit-Reset", out var values)
            && long.TryParse(values.FirstOrDefault(), out var epoch))
        {
            var local = DateTimeOffset.FromUnixTimeSeconds(epoch).ToLocalTime();
            var remaining = local - DateTimeOffset.Now;
            if (remaining > TimeSpan.Zero)
                return remaining.TotalMinutes >= 1 ? $"约 {local:HH:mm} 恢复" : $"约 {Math.Max(1, (int)remaining.TotalSeconds)} 秒后恢复";
        }
        return "稍后恢复";
    }

    public static async Task DownloadAsync(UpdateRelease release, IProgress<int> progress, CancellationToken token)
    {
        Directory.CreateDirectory(UpdateDir);
        // 同一发布资产的残包才续传；换了版本就丢掉旧的。
        var sourceFile = Path.Combine(UpdateDir, "download.src");
        try
        {
            var same = File.Exists(sourceFile) && File.ReadAllText(sourceFile).Trim() == release.AssetUrl;
            if (!same) { TryDelete(ZipPath); TryDelete(sourceFile); }
            File.WriteAllText(sourceFile, release.AssetUrl);
            if (File.Exists(ZipPath))
            {
                var existing = new FileInfo(ZipPath).Length;
                if (release.AssetSize > 0 && existing >= release.AssetSize) TryDelete(ZipPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { TryDelete(ZipPath); }

        Exception? failure = null;
        // 代理 / 直连轮流最多 4 次；断开时保留已下载字节，下一次用 Range 续传（服务器不支持 Range 就自动从头下）。
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                await DownloadOnceAsync(release, progress, useProxy: attempt % 2 == 0, token);
                failure = null;
                break;
            }
            catch (Exception ex) when ((ex is HttpRequestException or IOException or TimeoutException
                or System.Security.Authentication.AuthenticationException) && !token.IsCancellationRequested)
            {
                failure = ex;
                if (attempt < 3)
                {
                    try { await Task.Delay(TimeSpan.FromSeconds(2 + attempt * 2), token); }
                    catch (OperationCanceledException) { throw; }
                }
            }
        }
        if (failure is not null)
        {
            var kept = File.Exists(ZipPath) ? new FileInfo(ZipPath).Length : 0;
            var reason = failure is IOException or System.Security.Authentication.AuthenticationException
                ? "下载连接中断" : failure.Message;
            throw new HttpRequestException(kept > 0
                ? $"{reason}（已下 {kept / 1048576.0:F1} MB，再点更新会续传）" : reason, failure);
        }

        token.ThrowIfCancellationRequested();
        var length = new FileInfo(ZipPath).Length;
        if (release.AssetSize > 0 && length != release.AssetSize)
        {
            TryDelete(ZipPath);
            throw new InvalidDataException($"下载大小不符（{length} / {release.AssetSize}），文件可能不完整。");
        }
        if (release.Sha256 is { Length: 64 } expected)
        {
            using var sha = SHA256.Create();
            await using var stream = File.OpenRead(ZipPath);
            var actual = Convert.ToHexString(await sha.ComputeHashAsync(stream, token));
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(ZipPath);
                throw new InvalidDataException("下载文件的 SHA-256 与发布摘要不一致，已丢弃。");
            }
        }
    }

    public static void Stage(UpdateRelease release, CancellationToken token)
    {
        if (Directory.Exists(StageDir)) Directory.Delete(StageDir, recursive: true);
        Directory.CreateDirectory(StageDir);
        ZipFile.ExtractToDirectory(ZipPath, StageDir);
        token.ThrowIfCancellationRequested();
        foreach (var required in new[] { "LightsOut.exe", "LightsOut.portable", "app/LightsOut.App.exe", "app/LightsOut.Host.exe", "app/LightsOut.App.deps.json" })
            if (!File.Exists(Path.Combine(StageDir, required)))
                throw new InvalidDataException($"更新包不完整：缺少 {required}。");
        var staged = File.ReadAllText(Path.Combine(StageDir, "LightsOut.portable")).Trim();
        if (staged != release.Version.ToString(3))
            throw new InvalidDataException($"更新包版本（{staged}）与发布 {release.Tag} 不一致。");
    }

    /// <summary>
    /// 启动更新器副本（不能直接运行根目录的 LightsOut.exe，它马上会被替换），
    /// 之后调用方应立刻退出；更新器等本进程退出后替换 app 目录并重新拉起新版本。
    /// </summary>
    public static void LaunchUpdater(UpdateRelease release, int appProcessId)
    {
        var launcher = Path.Combine(ProductPaths.Root, "LightsOut.exe");
        if (!File.Exists(launcher)) throw new FileNotFoundException("缺少 LightsOut.exe 启动器，无法应用更新。");
        Directory.CreateDirectory(UpdateDir);
        var updater = Path.Combine(UpdateDir, "updater.exe");
        File.Copy(launcher, updater, overwrite: true);
        var start = new ProcessStartInfo(updater) { UseShellExecute = false, WorkingDirectory = UpdateDir };
        start.ArgumentList.Add("--apply-update");
        start.ArgumentList.Add(ProductPaths.Root);
        start.ArgumentList.Add(appProcessId.ToString(CultureInfo.InvariantCulture));
        Process.Start(start)?.Dispose();
    }

    private static async Task DownloadOnceAsync(UpdateRelease release, IProgress<int> progress, bool useProxy, CancellationToken token)
    {
        long offset = 0;
        if (File.Exists(ZipPath))
        {
            offset = new FileInfo(ZipPath).Length;
            if (release.AssetSize > 0 && offset > release.AssetSize) { TryDelete(ZipPath); offset = 0; }
        }
        using var client = new HttpClient(new HttpClientHandler { UseProxy = useProxy }) { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        using var request = new HttpRequestMessage(HttpMethod.Get, release.AssetUrl);
        if (offset > 0) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(offset, null);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        long start;
        if (response.StatusCode == System.Net.HttpStatusCode.PartialContent) start = offset;
        else if (response.IsSuccessStatusCode)
        {
            // 服务器没理 Range（返回 200 整包）就从头覆盖。
            start = 0;
            if (offset > 0) TryDelete(ZipPath);
        }
        else if (response.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            TryDelete(ZipPath);
            throw new HttpRequestException("续传位置已失效，将重新下载。");
        }
        else throw new HttpRequestException($"GitHub 返回 {(int)response.StatusCode} {response.ReasonPhrase}。");

        long total = start + (response.Content.Headers.ContentLength ?? 0);
        if (response.Content.Headers.ContentRange is { Length: { } rangeTotal } && rangeTotal > 0) total = rangeTotal;
        if (total <= 0) total = release.AssetSize;

        // 读了响应头就不再受 HttpClient.Timeout 约束；卡死的代理会永远停住，所以每 45 秒没有新数据就算停滞，
        // 交给外层换线路，保留已下载字节续传。
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(token);
        stall.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            await using var network = await response.Content.ReadAsStreamAsync(stall.Token);
            await using var file = new FileStream(ZipPath, start > 0 ? FileMode.Open : FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            if (start > 0)
            {
                file.SetLength(start);
                file.Seek(start, SeekOrigin.Begin);
            }
            var buffer = new byte[81920];
            long done = start;
            var reported = -1;
            int read;
            while ((read = await network.ReadAsync(buffer, stall.Token)) > 0)
            {
                stall.CancelAfter(TimeSpan.FromSeconds(45));
                await file.WriteAsync(buffer.AsMemory(0, read), stall.Token);
                done += read;
                if (total > 0)
                {
                    var percent = (int)Math.Min(100, done * 100 / total);
                    if (percent != reported) { reported = percent; progress.Report(percent); }
                }
            }
            await file.FlushAsync(token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("下载超过 45 秒没有收到新数据。");
        }
        progress.Report(100);
    }

    private static async Task<JsonDocument> GetJsonAsync(string url, CancellationToken token)
    {
        Exception? failure = null;
        foreach (var useProxy in new[] { true, false })
        {
            try
            {
                using var client = new HttpClient(new HttpClientHandler { UseProxy = useProxy }) { Timeout = TimeSpan.FromSeconds(20) };
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
                request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                    throw new InvalidOperationException("仓库还没有发布版本。");
                if (response.StatusCode == System.Net.HttpStatusCode.Forbidden && response.Headers.Contains("X-RateLimit-Remaining"))
                    throw new RateLimitException($"GitHub 匿名接口已限流（每出口 IP 60 次/小时，{DescribeReset(response)}）");
                if (!response.IsSuccessStatusCode)
                    throw new HttpRequestException($"GitHub 返回 {(int)response.StatusCode} {response.ReasonPhrase}。");
                await using var stream = await response.Content.ReadAsStreamAsync(token);
                return await JsonDocument.ParseAsync(stream, cancellationToken: token);
            }
            catch (HttpRequestException ex) { failure = ex; }
            catch (TaskCanceledException) when (!token.IsCancellationRequested)
            { failure = new TimeoutException("连接 GitHub 超时。"); }
        }
        throw failure ?? new HttpRequestException("无法连接 GitHub。");
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
