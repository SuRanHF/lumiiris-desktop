using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LumiIris.Core.Models;
using LumiIris.Core.Storage;

namespace LumiIris.Core.Remote;

public sealed record NoticesEnvelope(IReadOnlyList<InAppNotice>? Notices = null);
public sealed record ResourcesEnvelope(IReadOnlyList<RemoteResourcePack>? Resources = null);

internal sealed record GitHubAssetDto(
    [property: JsonPropertyName("name")] string Name = "",
    [property: JsonPropertyName("browser_download_url")] string BrowserDownloadUrl = "",
    [property: JsonPropertyName("size")] long Size = 0L
);

internal sealed record GitHubReleaseDto(
    [property: JsonPropertyName("tag_name")] string TagName = "",
    [property: JsonPropertyName("name")] string Name = "",
    [property: JsonPropertyName("body")] string Body = "",
    [property: JsonPropertyName("published_at")] string PublishedAt = "",
    [property: JsonPropertyName("created_at")] string CreatedAt = "",
    [property: JsonPropertyName("assets")] IReadOnlyList<GitHubAssetDto>? Assets = null
);

public abstract record UpdateCheckResult
{
    public sealed record UpToDate : UpdateCheckResult;
    public sealed record UpdateAvailable(AppVersionInfo Info, bool ForceUpdate) : UpdateCheckResult;
    public sealed record Failed(string Message) : UpdateCheckResult;
}

public sealed class DesktopUpdateClient : IDisposable
{
    public const string GitHubFallbackRepo = DesktopReleaseDefaults.GitHubFallbackRepoUrl;
    private static readonly string[] DesktopManifestFiles = ["desktop-version.json"];

    private readonly HttpClient _http;
    private readonly bool _ownsClient;

    public DesktopUpdateClient(HttpClient? httpClient = null)
    {
        if (httpClient != null)
        {
            _http = httpClient;
            _ownsClient = false;
        }
        else
        {
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("LumiIrisStudioDesktop/1.0");
            _ownsClient = true;
        }
    }

    public string LastResolvedWebUrl { get; private set; } = DesktopReleaseDefaults.GiteeRepoUrl + "/releases";

    public static bool IsExternalSharePageUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        var lower = url.Trim().ToLowerInvariant();
        return lower.Contains("cloud.189.cn") ||
               lower.Contains("189.cn/") ||
               lower.Contains("123pan.") ||
               lower.Contains("123865.") ||
               lower.Contains("123684.") ||
               lower.Contains("123912.") ||
               lower.Contains("pan.baidu.") ||
               lower.Contains("quark.cn") ||
               lower.Contains("lanzou") ||
               lower.Contains("alipan.") ||
               lower.Contains("aliyundrive.") ||
               lower.Contains("drive.uc.cn") ||
               lower.Contains("ctfile.");
    }

    public async Task<(bool Ok, long LatencyMs, string? Error)> PingServerAsync(string baseUrl)
    {
        try
        {
            var clean = NormalizeUrl(baseUrl);
            var sw = Stopwatch.StartNew();
            var gitee = ParseGiteeRepo(clean);
            var gh = ParseGitHubRepo(clean);

            if (gitee != null)
            {
                // Default Gitee primary probe only; never silently hijack to GitHub repo.
                var giteeBranches = string.IsNullOrWhiteSpace(gitee.Value.Branch)
                    ? new[] { "main", "master" }
                    : new[] { gitee.Value.Branch, "main", "master" }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                foreach (var branch in giteeBranches)
                {
                    try
                    {
                        using var rawResp = await _http.GetAsync($"https://gitee.com/{gitee.Value.Owner}/{gitee.Value.Repo}/raw/{branch}/desktop-version.json");
                        if (rawResp.IsSuccessStatusCode)
                        {
                            LastResolvedWebUrl = $"https://gitee.com/{gitee.Value.Owner}/{gitee.Value.Repo}/releases";
                            return (true, sw.ElapsedMilliseconds, null);
                        }
                    }
                    catch { }
                }

                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, $"https://gitee.com/api/v5/repos/{gitee.Value.Owner}/{gitee.Value.Repo}");
                    req.Headers.Accept.ParseAdd("application/json");
                    using var resp = await _http.SendAsync(req);
                    if (resp.IsSuccessStatusCode)
                    {
                        LastResolvedWebUrl = $"https://gitee.com/{gitee.Value.Owner}/{gitee.Value.Repo}/releases";
                        return (true, sw.ElapsedMilliseconds, null);
                    }
                    return (false, sw.ElapsedMilliseconds, $"Gitee HTTP {(int)resp.StatusCode}，可点击改走备用链接 / 天翼云盘下载");
                }
                catch (Exception ex)
                {
                    return (false, sw.ElapsedMilliseconds, $"Gitee 连接失败：{ex.Message}");
                }
            }

            if (gh != null)
            {
                var (ghOk, ghErr) = await ProbeGitHubRepoAsync(gh.Value.Owner, gh.Value.Repo, gh.Value.Branch);
                if (ghOk)
                    LastResolvedWebUrl = $"https://github.com/{gh.Value.Owner}/{gh.Value.Repo}/releases";
                return (ghOk, sw.ElapsedMilliseconds, ghErr);
            }

            var probeUrl = clean.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                ? clean
                : $"{clean}/api/v1/app/version";
            using var customReq = new HttpRequestMessage(HttpMethod.Get, probeUrl);
            customReq.Headers.Accept.ParseAdd("application/json");
            using var customResp = await _http.SendAsync(customReq);
            if (!customResp.IsSuccessStatusCode)
                return (false, sw.ElapsedMilliseconds, $"HTTP {(int)customResp.StatusCode}: {customResp.ReasonPhrase}");
            LastResolvedWebUrl = clean;
            return (true, sw.ElapsedMilliseconds, null);
        }
        catch (Exception ex)
        {
            return (false, 0, ex.Message);
        }
    }

    private async Task<(bool Ok, string? Error)> ProbeGitHubRepoAsync(string owner, string repo, string? preferredBranch = null)
    {
        var branches = string.IsNullOrWhiteSpace(preferredBranch)
            ? new[] { "main", "master" }
            : new[] { preferredBranch, "main", "master" }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var branch in branches)
        {
            try
            {
                using var rawResp = await _http.GetAsync($"https://raw.githubusercontent.com/{owner}/{repo}/{branch}/desktop-version.json");
                if (rawResp.IsSuccessStatusCode) return (true, null);
            }
            catch { }
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{owner}/{repo}");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var resp = await _http.SendAsync(req);
            return resp.IsSuccessStatusCode
                ? (true, null)
                : (false, $"HTTP {(int)resp.StatusCode}: {resp.ReasonPhrase}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<AppVersionInfo> FetchLatestVersionAsync(string baseUrl)
    {
        var clean = NormalizeUrl(baseUrl);
        if (DesktopReleaseDefaults.IsLegacyMobileRepoUrl(clean))
            throw new InvalidOperationException("检测到移动端仓库地址，电脑端仅使用独立桌面仓库与 desktop-version.json");

        var gitee = ParseGiteeRepo(clean);
        if (gitee != null)
        {
            // Strict Gitee-first policy: do NOT silently fall back to GitHub repo; surface link fallback on failure.
            var infoGitee = await FetchFromGiteeAsync(gitee.Value.Owner, gitee.Value.Repo, gitee.Value.Branch);
            LastResolvedWebUrl = $"https://gitee.com/{gitee.Value.Owner}/{gitee.Value.Repo}/releases";
            return infoGitee;
        }

        var gh = ParseGitHubRepo(clean);
        if (gh != null)
        {
            var infoGh = await FetchFromGitHubAsync(gh.Value.Owner, gh.Value.Repo, gh.Value.Branch);
            LastResolvedWebUrl = $"https://github.com/{gh.Value.Owner}/{gh.Value.Repo}/releases";
            return infoGh;
        }

        var url = clean.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? clean : $"{clean}/api/v1/app/version";
        var body = await _http.GetStringAsync(url);
        var info = JsonSerializer.Deserialize<AppVersionInfo>(body, StudioJson.Options)
                   ?? throw new InvalidDataException("服务器返回空版本信息");
        LastResolvedWebUrl = clean;
        return ValidateDesktopVersionInfo(info);
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(string baseUrl, int currentVersionCode)
    {
        try
        {
            var remote = await FetchLatestVersionAsync(baseUrl);
            var force = remote.ForceUpdate || currentVersionCode < remote.MinSupportedVersionCode;
            return remote.VersionCode > currentVersionCode
                ? new UpdateCheckResult.UpdateAvailable(remote, force)
                : new UpdateCheckResult.UpToDate();
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult.Failed(ex.Message);
        }
    }

    public async Task<IReadOnlyList<InAppNotice>> FetchNoticesAsync(string baseUrl) =>
        (await FetchRepoOrApiJsonAsync<NoticesEnvelope>(baseUrl, "notices.json", "/api/v1/notices"))?.Notices
        ?? Array.Empty<InAppNotice>();

    public async Task<IReadOnlyList<RemoteResourcePack>> FetchResourcePacksAsync(string baseUrl) =>
        (await FetchRepoOrApiJsonAsync<ResourcesEnvelope>(baseUrl, "resources.json", "/api/v1/resources"))?.Resources
        ?? Array.Empty<RemoteResourcePack>();

    public async Task<string> DownloadFileAsync(
        string url,
        string destFile,
        string expectedSha256 = "",
        Action<float>? onProgress = null)
    {
        using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        resp.EnsureSuccessStatusCode();
        var mediaType = resp.Content.Headers.ContentType?.MediaType ?? "";
        if (mediaType.Contains("text/html", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("需通过浏览器打开下载页面");

        var total = resp.Content.Headers.ContentLength ?? -1L;
        var parent = Path.GetDirectoryName(destFile);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

        await using (var src = await resp.Content.ReadAsStreamAsync())
        await using (var dst = new FileStream(destFile, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            var buf = new byte[16 * 1024];
            long downloaded = 0;
            while (true)
            {
                var read = await src.ReadAsync(buf);
                if (read <= 0) break;
                await dst.WriteAsync(buf.AsMemory(0, read));
                sha.AppendData(buf, 0, read);
                downloaded += read;
                if (total > 0)
                    onProgress?.Invoke(Math.Clamp((float)downloaded / total, 0f, 1f));
            }

            if (!string.IsNullOrWhiteSpace(expectedSha256))
            {
                var actual = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                if (!actual.Equals(expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    dst.Close();
                    File.Delete(destFile);
                    throw new InvalidDataException("下载文件 SHA-256 校验失败");
                }
            }
        }
        onProgress?.Invoke(1f);
        return destFile;
    }

    private async Task<AppVersionInfo> FetchFromGiteeAsync(string owner, string repo, string? preferredBranch = null)
    {
        var branches = string.IsNullOrWhiteSpace(preferredBranch)
            ? new[] { "main", "master" }
            : new[] { preferredBranch, "main", "master" }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var fileName in DesktopManifestFiles)
        foreach (var branch in branches)
        {
            var rawUrl = $"https://gitee.com/{owner}/{repo}/raw/{branch}/{fileName}";
            try
            {
                using var resp = await _http.GetAsync(rawUrl);
                if (resp.IsSuccessStatusCode)
                {
                    var body = await resp.Content.ReadAsStringAsync();
                    if (!string.IsNullOrWhiteSpace(body) && body.TrimStart().StartsWith('{'))
                    {
                        var parsed = JsonSerializer.Deserialize<AppVersionInfo>(body, StudioJson.Options);
                        if (parsed != null) return ValidateDesktopVersionInfo(parsed);
                    }
                }
            }
            catch
            {
                // Try next branch
            }
        }

        var apiUrl = $"https://gitee.com/api/v5/repos/{owner}/{repo}/releases/latest";
        using var apiResp = await _http.GetAsync(apiUrl);
        if (!apiResp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Gitee 仓库未就绪或暂未发布（HTTP {(int)apiResp.StatusCode}）");
        var relJson = await apiResp.Content.ReadAsStringAsync();
        var rel = JsonSerializer.Deserialize<GitHubReleaseDto>(relJson, StudioJson.Options)
                  ?? throw new InvalidDataException("Gitee Release 响应为空");
        return MapReleaseDto(rel, "Gitee");
    }

    private async Task<AppVersionInfo> FetchFromGitHubAsync(string owner, string repo, string? preferredBranch = null)
    {
        var branches = string.IsNullOrWhiteSpace(preferredBranch)
            ? new[] { "main", "master" }
            : new[] { preferredBranch, "main", "master" }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var branch in branches)
        foreach (var fileName in DesktopManifestFiles)
        {
            var rawUrl = $"https://raw.githubusercontent.com/{owner}/{repo}/{branch}/{fileName}";
            try
            {
                using var resp = await _http.GetAsync(rawUrl);
                if (resp.IsSuccessStatusCode)
                {
                    var body = await resp.Content.ReadAsStringAsync();
                    if (!string.IsNullOrWhiteSpace(body) && body.TrimStart().StartsWith('{'))
                    {
                        var parsed = JsonSerializer.Deserialize<AppVersionInfo>(body, StudioJson.Options);
                        if (parsed != null) return ValidateDesktopVersionInfo(parsed);
                    }
                }
            }
            catch
            {
                // Fallback to releases asset/API
            }
        }

        var releaseManifestUrl = string.Equals(preferredBranch, "dev", StringComparison.OrdinalIgnoreCase)
            ? $"https://github.com/{owner}/{repo}/releases/download/beta-latest/desktop-version.json"
            : $"https://github.com/{owner}/{repo}/releases/latest/download/desktop-version.json";
        try
        {
            using var relManifestResp = await _http.GetAsync(releaseManifestUrl);
            if (relManifestResp.IsSuccessStatusCode)
            {
                var body = await relManifestResp.Content.ReadAsStringAsync();
                if (!string.IsNullOrWhiteSpace(body) && body.TrimStart().StartsWith('{'))
                {
                    var parsed = JsonSerializer.Deserialize<AppVersionInfo>(body, StudioJson.Options);
                    if (parsed != null) return ValidateDesktopVersionInfo(parsed);
                }
            }
        }
        catch { }

        var releaseApiUrl = string.Equals(preferredBranch, "dev", StringComparison.OrdinalIgnoreCase)
            ? $"https://api.github.com/repos/{owner}/{repo}/releases/tags/beta-latest"
            : $"https://api.github.com/repos/{owner}/{repo}/releases/latest";
        using var req = new HttpRequestMessage(HttpMethod.Get, releaseApiUrl);
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var apiResp = await _http.SendAsync(req);
        apiResp.EnsureSuccessStatusCode();
        var apiBody = await apiResp.Content.ReadAsStringAsync();
        var rel = JsonSerializer.Deserialize<GitHubReleaseDto>(apiBody, StudioJson.Options)
                  ?? throw new InvalidDataException("GitHub Release 响应为空");
        return MapReleaseDto(rel, "GitHub");
    }

    private static AppVersionInfo ValidateDesktopVersionInfo(AppVersionInfo info)
    {
        if (!info.HasDesktopPackage())
            throw new InvalidOperationException("远端版本清单不包含桌面端安装包 (.exe / .msi / .dmg)，已忽略移动端包");
        return info;
    }

    private static AppVersionInfo MapReleaseDto(GitHubReleaseDto rel, string sourceLabel)
    {
        var assets = rel.Assets ?? Array.Empty<GitHubAssetDto>();
        var winAsset = assets.FirstOrDefault(a =>
                           a.Name.EndsWith("-Setup.exe", StringComparison.OrdinalIgnoreCase) ||
                           a.Name.EndsWith("Setup.exe", StringComparison.OrdinalIgnoreCase))
                       ?? assets.FirstOrDefault(a => a.Name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
                       ?? assets.FirstOrDefault(a => a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
        var macAsset = assets.FirstOrDefault(a => a.Name.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase));
        var primary = winAsset ?? macAsset
            ?? throw new InvalidOperationException($"{sourceLabel} Release 暂未挂载桌面安装包 (.exe / .msi / .dmg)");

        var verName = rel.TagName.Trim().TrimStart('v', 'V');
        if (string.IsNullOrWhiteSpace(verName)) verName = "1.0.0";
        var codeMatch = Regex.Match(rel.Body ?? "", @"versionCode\s*[:=]\s*(\d+)", RegexOptions.IgnoreCase);
        var shaMatch = Regex.Match(rel.Body ?? "", @"sha256\s*[:=]\s*([a-fA-F0-9]{64})", RegexOptions.IgnoreCase);

        return new AppVersionInfo(
            VersionCode: codeMatch.Success && int.TryParse(codeMatch.Groups[1].Value, out var vc) ? vc : InferVersionCode(verName),
            VersionName: verName,
            Changelog: string.IsNullOrWhiteSpace(rel.Body) ? rel.Name : rel.Body,
            ApkUrl: "",
            WindowsInstallerUrl: winAsset?.BrowserDownloadUrl ?? "",
            MacDmgUrl: macAsset?.BrowserDownloadUrl ?? "",
            Sha256: shaMatch.Success ? shaMatch.Groups[1].Value : "",
            FileSizeBytes: primary.Size,
            PublishedAt: string.IsNullOrWhiteSpace(rel.PublishedAt) ? rel.CreatedAt : rel.PublishedAt);
    }

    private static int InferVersionCode(string verName)
    {
        var parts = verName.Split('.').Select(p => int.TryParse(new string(p.Where(char.IsDigit).ToArray()), out var n) ? n : 0).ToArray();
        return (parts.Length > 0 ? parts[0] : 1) * 100 +
               (parts.Length > 1 ? parts[1] : 0) * 10 +
               (parts.Length > 2 ? parts[2] : 0);
    }

    private async Task<T?> FetchRepoOrApiJsonAsync<T>(string baseUrl, string fileName, string apiPath) where T : class
    {
        var clean = NormalizeUrl(baseUrl);
        var gitee = ParseGiteeRepo(clean);
        if (gitee != null)
        {
            var giteeBranches = string.IsNullOrWhiteSpace(gitee.Value.Branch)
                ? new[] { "main", "master" }
                : new[] { gitee.Value.Branch, "main", "master" }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (var branch in giteeBranches)
            {
                try
                {
                    using var r = await _http.GetAsync($"https://gitee.com/{gitee.Value.Owner}/{gitee.Value.Repo}/raw/{branch}/{fileName}");
                    if (r.IsSuccessStatusCode)
                    {
                        var body = await r.Content.ReadAsStringAsync();
                        if (body.TrimStart().StartsWith('{'))
                            return JsonSerializer.Deserialize<T>(body, StudioJson.Options);
                    }
                }
                catch { }
            }
            return null;
        }

        var ghRepo = ParseGitHubRepo(clean);
        if (ghRepo != null)
        {
            var ghBranches = string.IsNullOrWhiteSpace(ghRepo.Value.Branch)
                ? new[] { "main", "master" }
                : new[] { ghRepo.Value.Branch, "main", "master" }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (var branch in ghBranches)
            {
                try
                {
                    using var r = await _http.GetAsync($"https://raw.githubusercontent.com/{ghRepo.Value.Owner}/{ghRepo.Value.Repo}/{branch}/{fileName}");
                    if (r.IsSuccessStatusCode)
                        return JsonSerializer.Deserialize<T>(await r.Content.ReadAsStringAsync(), StudioJson.Options);
                }
                catch { }
            }
            return null;
        }

        using var apiR = await _http.GetAsync($"{clean}{apiPath}");
        apiR.EnsureSuccessStatusCode();
        return JsonSerializer.Deserialize<T>(await apiR.Content.ReadAsStringAsync(), StudioJson.Options);
    }

    private static string NormalizeUrl(string baseUrl)
    {
        var trimmed = (baseUrl ?? "").Trim().TrimEnd('/');
        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("服务器地址必须以 http:// 或 https:// 开头");
        return trimmed;
    }

    private static (string Owner, string Repo, string? Branch)? ParseGiteeRepo(string cleanUrl)
    {
        var m = Regex.Match(cleanUrl, @"^https?://gitee\.com/([^/]+)/([^/?#]+?)(?:\.git)?(?:/(?:tree|raw|blob)/([^/?#]+))?(?:/.*)?$", RegexOptions.IgnoreCase);
        return m.Success
            ? (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Success ? m.Groups[3].Value : null)
            : null;
    }

    private static (string Owner, string Repo, string? Branch)? ParseGitHubRepo(string cleanUrl)
    {
        var m = Regex.Match(cleanUrl, @"^https?://github\.com/([^/]+)/([^/?#]+?)(?:\.git)?(?:/(?:tree|raw|blob)/([^/?#]+))?(?:/.*)?$", RegexOptions.IgnoreCase);
        return m.Success
            ? (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Success ? m.Groups[3].Value : null)
            : null;
    }

    public void Dispose()
    {
        if (_ownsClient) _http.Dispose();
    }
}
