using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using VpnZapretTray.Core.Abstractions;
using VpnZapretTray.Core.Configuration;
using VpnZapretTray.Core.Versioning;

namespace VpnZapretTray.Core.Updates;

public sealed record ReleaseCheckResult(
    string ComponentKey,
    string LatestVersion,
    bool FromCache,
    bool UsedRateLimitFallback,
    string? ReleasePageUrl,
    string? AssetDownloadUrl,
    string? AssetFileName,
    string? ChecksumsUrl,
    string? ETag,
    string? Error,
    string? AssetDigest = null);

/// <summary>
/// Checks latest GitHub releases while respecting GitHub API rate limits:
/// 1. Uses ETag / If-None-Match conditional requests (304 Not Modified does not consume rate quota).
/// 2. Automatically falls back to the unauthenticated web redirect on
///    https://github.com/{owner}/{repo}/releases/latest (which never consumes API rate limits)
///    when GitHub API returns 403/429 or fails.
/// </summary>
public sealed partial class GitHubUpdateService : IDisposable
{
    public const string ZapretRawVersionUrl =
        "https://raw.githubusercontent.com/Flowseal/zapret-discord-youtube/main/.service/version.txt";

    private readonly HttpClient _apiClient;
    private readonly HttpClient _noRedirectClient;
    private readonly bool _ownsClients;
    private readonly IClock _clock;
    private readonly IAppLogger? _logger;

    [GeneratedRegex(@"/releases/tag/(?<tag>[^/?#]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReleaseTagRedirectRegex();

    public GitHubUpdateService(
        string appVersion,
        HttpMessageHandler? apiHandler = null,
        HttpMessageHandler? noRedirectHandler = null,
        IClock? clock = null,
        IAppLogger? logger = null)
    {
        _clock = clock ?? SystemClock.Instance;
        _logger = logger;

        string userAgent = $"VpnZapretTray/{(string.IsNullOrWhiteSpace(appVersion) ? "2.0.0" : appVersion)}";

        if (apiHandler is not null)
        {
            _apiClient = new HttpClient(apiHandler, disposeHandler: false);
            _noRedirectClient = new HttpClient(noRedirectHandler ?? apiHandler, disposeHandler: false);
            _ownsClients = false;
        }
        else
        {
            HttpClientHandler stdHandler = new()
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            HttpClientHandler redirectOffHandler = new()
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            _apiClient = new HttpClient(stdHandler, disposeHandler: true);
            _noRedirectClient = new HttpClient(redirectOffHandler, disposeHandler: true);
            _ownsClients = true;
        }

        _apiClient.Timeout = TimeSpan.FromSeconds(12);
        _apiClient.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        _apiClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        _noRedirectClient.Timeout = TimeSpan.FromSeconds(12);
        _noRedirectClient.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
    }

    public async Task<ReleaseCheckResult> CheckZapretAsync(
        UpdateCacheEntry? cached = null,
        CancellationToken cancellationToken = default)
    {
        // Prefer raw version.txt first (no GitHub API rate limit)
        try
        {
            using HttpRequestMessage req = new(HttpMethod.Get, ZapretRawVersionUrl);
            if (!string.IsNullOrWhiteSpace(cached?.ETag))
            {
                req.Headers.IfNoneMatch.TryParseAdd(cached.ETag);
            }

            using HttpResponseMessage resp = await _apiClient.SendAsync(req, cancellationToken);
            if (resp.StatusCode == HttpStatusCode.NotModified && !string.IsNullOrWhiteSpace(cached?.LatestVersion))
            {
                return new ReleaseCheckResult(
                    "zapret",
                    cached.LatestVersion,
                    FromCache: true,
                    UsedRateLimitFallback: false,
                    "https://github.com/Flowseal/zapret-discord-youtube/releases/latest",
                    null,
                    null,
                    null,
                    cached.ETag,
                    null);
            }

            if (resp.IsSuccessStatusCode)
            {
                string raw = (await resp.Content.ReadAsStringAsync(cancellationToken)).Trim();
                string normalized = SemanticVersion.Normalize(raw);
                if (!string.IsNullOrEmpty(normalized))
                {
                    return new ReleaseCheckResult(
                        "zapret",
                        normalized,
                        FromCache: false,
                        UsedRateLimitFallback: false,
                        "https://github.com/Flowseal/zapret-discord-youtube/releases/latest",
                        null,
                        null,
                        null,
                        resp.Headers.ETag?.Tag,
                        null);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.Warn("Updates", $"Raw version.txt check for zapret failed, falling back to GitHub release: {ex.Message}");
        }

        return await CheckGitHubReleaseAsync(
            "zapret",
            "Flowseal",
            "zapret-discord-youtube",
            assetSuffixFilter: ".zip",
            cached,
            cancellationToken);
    }

    public Task<ReleaseCheckResult> CheckHappAsync(
        UpdateCacheEntry? cached = null,
        CancellationToken cancellationToken = default) =>
        CheckGitHubReleaseAsync(
            "happ",
            "Happ-proxy",
            "happ-desktop",
            assetSuffixFilter: ".exe",
            cached,
            cancellationToken);

    public Task<ReleaseCheckResult> CheckV2rayNAsync(
        UpdateCacheEntry? cached = null,
        CancellationToken cancellationToken = default) =>
        CheckGitHubReleaseAsync(
            "v2rayn",
            "2dust",
            "v2rayN",
            assetSuffixFilter: ".zip",
            cached,
            cancellationToken);

    public async Task<ReleaseCheckResult> CheckAppSelfUpdateAsync(
        string owner, string repo, UpdateCacheEntry? cached = null,
        bool includePrereleases = false, CancellationToken cancellationToken = default)
    {
        string key = includePrereleases ? "app-preview" : "app-stable";
        string page = $"https://github.com/{owner}/{repo}/releases";
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, $"https://api.github.com/repos/{owner}/{repo}/releases?per_page=100");
            if (cached?.ETag is not null) { request.Headers.IfNoneMatch.TryParseAdd(cached.ETag); }
            using HttpResponseMessage response = await _apiClient.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotModified && cached?.DownloadUrl is not null)
            {
                return new(key, cached.LatestVersion, true, false, page, cached.DownloadUrl,
                    Path.GetFileName(new Uri(cached.DownloadUrl).AbsolutePath), cached.ChecksumsUrl, cached.ETag, null, cached.AssetDigest);
            }

            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                _logger?.Warn("Updates", $"GitHub API returned {(int)response.StatusCode} for {owner}/{repo} self-update; using releases.atom fallback.");
                return await FallbackAppUpdateViaAtomFeedAsync(key, owner, repo, page, includePrereleases, cancellationToken);
            }

            response.EnsureSuccessStatusCode();
            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            JsonElement? selected = null;
            SemanticVersion best = default;
            foreach (JsonElement release in document.RootElement.EnumerateArray())
            {
                if (release.TryGetProperty("draft", out var draft) && draft.GetBoolean()) { continue; }
                string tag = release.GetProperty("tag_name").GetString() ?? "";
                if (!SemanticVersion.TryParse(tag, out var version)) { continue; }
                if (!includePrereleases && (version.IsPreRelease || (release.TryGetProperty("prerelease", out var pre) && pre.GetBoolean()))) { continue; }
                if (selected is null || version > best) { selected = release; best = version; }
            }
            if (selected is null)
            {
                _logger?.Warn("Updates", $"GitHub API returned no matching releases for {owner}/{repo} (preview={includePrereleases}); trying releases.atom fallback.");
                ReleaseCheckResult atomFallback = await FallbackAppUpdateViaAtomFeedAsync(key, owner, repo, page, includePrereleases, cancellationToken);
                if (atomFallback.Error is null || !string.IsNullOrEmpty(atomFallback.LatestVersion))
                {
                    return atomFallback;
                }

                return new(key, "", false, false, page, null, null, null, null, "В выбранном канале нет опубликованных версий.");
            }
            string expected = $"VpnZapretTray-Setup-{best.ToNormalizedString()}-win-x64.exe";
            ReleaseCheckResult parsed = ParseApiReleaseJson(key, selected.Value.GetRawText(), page, ".exe", response.Headers.ETag?.Tag);
            foreach (JsonElement asset in selected.Value.GetProperty("assets").EnumerateArray())
            {
                if (asset.GetProperty("name").GetString() != expected) { continue; }
                return parsed with
                {
                    AssetFileName = expected,
                    AssetDownloadUrl = asset.GetProperty("browser_download_url").GetString(),
                    AssetDigest = asset.TryGetProperty("digest", out var digest) ? digest.GetString() : null
                };
            }
            return parsed with { AssetDownloadUrl = null, AssetFileName = null, Error = "В релизе нет установщика Windows x64." };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.Warn("Updates", $"GitHub API self-update check failed for {owner}/{repo}: {ex.Message}; trying releases.atom fallback.");
            ReleaseCheckResult fallback = await FallbackAppUpdateViaAtomFeedAsync(key, owner, repo, page, includePrereleases, cancellationToken);
            if (fallback.Error is null || !string.IsNullOrEmpty(fallback.LatestVersion))
            {
                return fallback;
            }

            return new(key, "", false, false, page, null, null, null, null, "Не удалось проверить обновления: " + ex.Message);
        }
    }

    private async Task<ReleaseCheckResult> FallbackAppUpdateViaAtomFeedAsync(
        string key,
        string owner,
        string repo,
        string releasesPageUrl,
        bool includePrereleases,
        CancellationToken cancellationToken)
    {
        string atomUrl = $"https://github.com/{owner}/{repo}/releases.atom";
        try
        {
            using HttpRequestMessage atomReq = new(HttpMethod.Get, atomUrl);
            atomReq.Headers.Accept.Clear();
            atomReq.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/atom+xml"));
            atomReq.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));

            using HttpResponseMessage atomResp = await _apiClient.SendAsync(atomReq, cancellationToken);
            atomResp.EnsureSuccessStatusCode();

            string atomXml = await atomResp.Content.ReadAsStringAsync(cancellationToken);
            XmlReaderSettings readerSettings = new() { DtdProcessing = DtdProcessing.Prohibit };
            using StringReader sr = new(atomXml);
            using XmlReader reader = XmlReader.Create(sr, readerSettings);
            XDocument doc = XDocument.Load(reader);

            XNamespace atomNs = "http://www.w3.org/2005/Atom";
            string? bestTag = null;
            SemanticVersion bestVersion = default;

            foreach (XElement entry in doc.Root?.Elements(atomNs + "entry") ?? [])
            {
                string? rawTag = ExtractReleaseTagFromAtomEntry(entry, atomNs);
                if (string.IsNullOrWhiteSpace(rawTag) || !SemanticVersion.TryParse(rawTag, out SemanticVersion version))
                {
                    continue;
                }

                if (!includePrereleases && version.IsPreRelease)
                {
                    continue;
                }

                if (bestTag is null || version > bestVersion)
                {
                    bestTag = rawTag;
                    bestVersion = version;
                }
            }

            if (bestTag is null)
            {
                return new(key, "", false, true, releasesPageUrl, null, null, null, null, "В выбранном канале нет опубликованных версий.");
            }

            string normalized = bestVersion.ToNormalizedString();
            string expectedAsset = $"VpnZapretTray-Setup-{normalized}-win-x64.exe";
            string encodedTag = Uri.EscapeDataString(bestTag);
            string downloadPrefix = $"https://github.com/{owner}/{repo}/releases/download/{encodedTag}/";

            return new ReleaseCheckResult(
                key,
                normalized,
                FromCache: false,
                UsedRateLimitFallback: true,
                $"https://github.com/{owner}/{repo}/releases/tag/{encodedTag}",
                downloadPrefix + expectedAsset,
                expectedAsset,
                downloadPrefix + "SHA256SUMS.txt",
                ETag: null,
                Error: null,
                AssetDigest: null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new(key, "", false, true, releasesPageUrl, null, null, null, null, "Не удалось проверить обновления: " + ex.Message);
        }
    }

    private static string? ExtractReleaseTagFromAtomEntry(XElement entry, XNamespace atomNs)
    {
        string? linkHref = entry.Elements(atomNs + "link")
            .FirstOrDefault(l => string.Equals((string?)l.Attribute("rel"), "alternate", StringComparison.OrdinalIgnoreCase)
                                 || l.Attribute("rel") is null)
            ?.Attribute("href")?.Value;

        if (!string.IsNullOrWhiteSpace(linkHref))
        {
            Match match = ReleaseTagRedirectRegex().Match(linkHref);
            if (match.Success)
            {
                return Uri.UnescapeDataString(match.Groups["tag"].Value);
            }
        }

        string? idVal = (string?)entry.Element(atomNs + "id");
        if (!string.IsNullOrWhiteSpace(idVal))
        {
            int slash = idVal.LastIndexOf('/');
            if (slash >= 0 && slash + 1 < idVal.Length)
            {
                return Uri.UnescapeDataString(idVal[(slash + 1)..]);
            }
        }

        return null;
    }

    public async Task<ReleaseCheckResult> CheckGitHubReleaseAsync(
        string componentKey,
        string owner,
        string repo,
        string? assetSuffixFilter,
        UpdateCacheEntry? cached = null,
        CancellationToken cancellationToken = default)
    {
        string apiUrl = $"https://api.github.com/repos/{owner}/{repo}/releases/latest";
        string webLatestUrl = $"https://github.com/{owner}/{repo}/releases/latest";

        try
        {
            using HttpRequestMessage req = new(HttpMethod.Get, apiUrl);
            if (!string.IsNullOrWhiteSpace(cached?.ETag))
            {
                req.Headers.IfNoneMatch.TryParseAdd(cached.ETag);
            }

            using HttpResponseMessage resp = await _apiClient.SendAsync(req, cancellationToken);

            if (resp.StatusCode == HttpStatusCode.NotModified && !string.IsNullOrWhiteSpace(cached?.LatestVersion))
            {
                return new ReleaseCheckResult(
                    componentKey,
                    cached.LatestVersion,
                    FromCache: true,
                    UsedRateLimitFallback: false,
                    webLatestUrl,
                    cached.DownloadUrl,
                    cached.DownloadUrl is not null ? Path.GetFileName(new Uri(cached.DownloadUrl).AbsolutePath) : null,
                    cached.ChecksumsUrl,
                    cached.ETag,
                    null);
            }

            if (resp.IsSuccessStatusCode)
            {
                string json = await resp.Content.ReadAsStringAsync(cancellationToken);
                return ParseApiReleaseJson(componentKey, json, webLatestUrl, assetSuffixFilter, resp.Headers.ETag?.Tag);
            }

            // Rate limited (403/429) or API error -> fallback to zero-quota HTML redirect
            if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                _logger?.Warn("Updates", $"GitHub API returned {(int)resp.StatusCode} for {owner}/{repo}; using web redirect fallback.");
                return await FallbackViaWebRedirectAsync(componentKey, owner, repo, webLatestUrl, assetSuffixFilter, cancellationToken);
            }

            return new ReleaseCheckResult(
                componentKey,
                cached?.LatestVersion ?? string.Empty,
                FromCache: cached is not null,
                UsedRateLimitFallback: false,
                webLatestUrl,
                cached?.DownloadUrl,
                null,
                cached?.ChecksumsUrl,
                cached?.ETag,
                $"GitHub API returned HTTP {(int)resp.StatusCode}.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.Warn("Updates", $"GitHub API check failed for {owner}/{repo}: {ex.Message}; attempting web redirect fallback.");
            ReleaseCheckResult fallback = await FallbackViaWebRedirectAsync(componentKey, owner, repo, webLatestUrl, assetSuffixFilter, cancellationToken);
            if (!string.IsNullOrEmpty(fallback.LatestVersion))
            {
                return fallback;
            }

            return new ReleaseCheckResult(
                componentKey,
                cached?.LatestVersion ?? string.Empty,
                FromCache: cached is not null,
                UsedRateLimitFallback: false,
                webLatestUrl,
                cached?.DownloadUrl,
                null,
                cached?.ChecksumsUrl,
                cached?.ETag,
                ex.Message);
        }
    }

    public UpdateCacheEntry ToCacheEntry(ReleaseCheckResult result) =>
        new()
        {
            ETag = result.ETag,
            AssetDigest = result.AssetDigest,
            LatestVersion = result.LatestVersion,
            DownloadUrl = result.AssetDownloadUrl,
            ChecksumsUrl = result.ChecksumsUrl,
            CheckedAtUtc = _clock.UtcNow
        };

    private static ReleaseCheckResult ParseApiReleaseJson(
        string componentKey,
        string json,
        string fallbackPageUrl,
        string? assetSuffixFilter,
        string? etag)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        string tag = root.TryGetProperty("tag_name", out JsonElement tagEl) ? tagEl.GetString() ?? string.Empty : string.Empty;
        string pageUrl = root.TryGetProperty("html_url", out JsonElement htmlEl) ? htmlEl.GetString() ?? fallbackPageUrl : fallbackPageUrl;
        string normalized = SemanticVersion.Normalize(tag);

        string? assetUrl = null;
        string? assetName = null;
        string? checksumsUrl = null;

        if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in assetsEl.EnumerateArray())
            {
                string name = asset.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? string.Empty : string.Empty;
                string url = asset.TryGetProperty("browser_download_url", out JsonElement u) ? u.GetString() ?? string.Empty : string.Empty;

                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(url))
                {
                    continue;
                }

                if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
                {
                    checksumsUrl = url;
                }
                else if (assetUrl is null &&
                         (string.IsNullOrEmpty(assetSuffixFilter) ||
                          name.EndsWith(assetSuffixFilter, StringComparison.OrdinalIgnoreCase)))
                {
                    assetUrl = url;
                    assetName = name;
                }
            }
        }

        return new ReleaseCheckResult(
            componentKey,
            normalized,
            FromCache: false,
            UsedRateLimitFallback: false,
            pageUrl,
            assetUrl,
            assetName,
            checksumsUrl,
            etag,
            string.IsNullOrEmpty(normalized) ? "Release tag missing in GitHub API response." : null);
    }

    private async Task<ReleaseCheckResult> FallbackViaWebRedirectAsync(
        string componentKey,
        string owner,
        string repo,
        string webLatestUrl,
        string? assetSuffixFilter,
        CancellationToken cancellationToken)
    {
        try
        {
            using HttpRequestMessage req = new(HttpMethod.Head, webLatestUrl);
            using HttpResponseMessage resp = await _noRedirectClient.SendAsync(req, cancellationToken);

            string? location = resp.Headers.Location?.ToString() ?? resp.RequestMessage?.RequestUri?.ToString();
            if (!string.IsNullOrWhiteSpace(location))
            {
                Match match = ReleaseTagRedirectRegex().Match(location);
                if (match.Success)
                {
                    string rawTag = Uri.UnescapeDataString(match.Groups["tag"].Value);
                    string normalized = SemanticVersion.Normalize(rawTag);
                    if (!string.IsNullOrEmpty(normalized))
                    {
                        string? constructedAssetUrl = null;
                        string? constructedAssetName = null;
                        string? checksumsUrl = null;

                        if (componentKey.Equals("app", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(assetSuffixFilter, ".zip", StringComparison.OrdinalIgnoreCase))
                        {
                            constructedAssetName = $"VpnZapretTray-{normalized}-win-x64-portable.zip";
                            constructedAssetUrl = $"https://github.com/{owner}/{repo}/releases/download/{rawTag}/{constructedAssetName}";
                            checksumsUrl = $"https://github.com/{owner}/{repo}/releases/download/{rawTag}/SHA256SUMS.txt";
                        }

                        return new ReleaseCheckResult(
                            componentKey,
                            normalized,
                            FromCache: false,
                            UsedRateLimitFallback: true,
                            $"https://github.com/{owner}/{repo}/releases/tag/{rawTag}",
                            constructedAssetUrl,
                            constructedAssetName,
                            checksumsUrl,
                            null,
                            null);
                    }
                }
            }

            return new ReleaseCheckResult(
                componentKey,
                string.Empty,
                FromCache: false,
                UsedRateLimitFallback: true,
                webLatestUrl,
                null,
                null,
                null,
                null,
                $"Fallback redirect did not contain a release tag (HTTP {(int)resp.StatusCode}).");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ReleaseCheckResult(
                componentKey,
                string.Empty,
                FromCache: false,
                UsedRateLimitFallback: true,
                webLatestUrl,
                null,
                null,
                null,
                null,
                ex.Message);
        }
    }

    public void Dispose()
    {
        if (_ownsClients)
        {
            _apiClient.Dispose();
            _noRedirectClient.Dispose();
        }
    }
}
