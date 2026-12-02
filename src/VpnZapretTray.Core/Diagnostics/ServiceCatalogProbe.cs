using System.Diagnostics;
using System.Net;
using VpnZapretTray.Core.Abstractions;

namespace VpnZapretTray.Core.Diagnostics;

public enum ServiceProbeVerdict
{
    DirectOk = 0,
    NeedsProxy = 1,
    Unavailable = 2
}

public sealed record ServiceCatalogEntry(
    string Id,
    string DisplayName,
    string ProbeUrl,
    IReadOnlyList<string> Domains);

public sealed record ServiceCatalogProbeResult(
    ServiceCatalogEntry Entry,
    bool DirectReachable,
    int DirectLatencyMs,
    bool? ProxyReachable,
    int? ProxyLatencyMs,
    ServiceProbeVerdict Verdict,
    string Summary);

/// <summary>
/// Checks real HTTPS reachability of popular services directly (or through active Zapret)
/// and optionally via the configured local SOCKS5/HTTP proxy to identify services that benefit
/// from ORBIT Hybrid routing.
/// </summary>
public sealed class ServiceCatalogProbe
{
    public static readonly IReadOnlyList<ServiceCatalogEntry> DefaultCatalog =
    [
        new("youtube", "YouTube", "https://www.youtube.com/generate_204", ["youtube.com", "googlevideo.com"]),
        new("discord", "Discord", "https://discord.com/api/v10/gateway", ["discord.com", "discord.media"]),
        new("telegram", "Telegram Web", "https://web.telegram.org", ["telegram.org", "t.me"]),
        new("chatgpt", "ChatGPT / OpenAI", "https://chatgpt.com", ["chatgpt.com", "openai.com", "oaistatic.com", "oaiusercontent.com"]),
        new("claude", "Claude AI", "https://claude.ai", ["claude.ai", "anthropic.com"]),
        new("gemini", "Gemini AI", "https://gemini.google.com", ["gemini.google.com", "aistudio.google.com"]),
        new("instagram", "Instagram", "https://www.instagram.com", ["instagram.com", "cdninstagram.com"]),
        new("spotify", "Spotify", "https://open.spotify.com", ["spotify.com", "scdn.co"]),
        new("twitch", "Twitch", "https://www.twitch.tv", ["twitch.tv"]),
        new("github", "GitHub", "https://github.com", ["github.com"])
    ];

    public async Task<IReadOnlyList<ServiceCatalogProbeResult>> ProbeAllAsync(
        ProxyEndpointInfo? localProxy,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        using HttpClient directHttp = CreateClient(proxy: null);
        using HttpClient? proxyHttp = localProxy is not null
            ? CreateClient(new WebProxy($"socks5://{localProxy.Host}:{localProxy.SocksPort}"))
            : null;

        Task<ServiceCatalogProbeResult>[] tasks = DefaultCatalog
            .Select(entry => ProbeServiceAsync(entry, directHttp, proxyHttp, timeout, cancellationToken))
            .ToArray();

        return await Task.WhenAll(tasks);
    }

    public static ServiceProbeVerdict ComputeVerdict(bool directOk, bool? proxyOk)
    {
        if (directOk)
        {
            return ServiceProbeVerdict.DirectOk;
        }

        return proxyOk == true ? ServiceProbeVerdict.NeedsProxy : ServiceProbeVerdict.Unavailable;
    }

    private static async Task<ServiceCatalogProbeResult> ProbeServiceAsync(
        ServiceCatalogEntry entry,
        HttpClient directHttp,
        HttpClient? proxyHttp,
        TimeSpan timeout,
        CancellationToken ct)
    {
        (bool directOk, int directMs, string? directErr) = await ProbeSingleAsync(directHttp, entry.ProbeUrl, timeout, ct);

        bool? proxyOk = null;
        int? proxyMs = null;

        if (!directOk && proxyHttp is not null)
        {
            (bool pOk, int pMs, _) = await ProbeSingleAsync(proxyHttp, entry.ProbeUrl, timeout, ct);
            proxyOk = pOk;
            proxyMs = pOk ? pMs : null;
        }

        ServiceProbeVerdict verdict = ComputeVerdict(directOk, proxyOk);
        string summary = verdict switch
        {
            ServiceProbeVerdict.DirectOk => $"Доступен напрямую / Zapret ({directMs} мс)",
            ServiceProbeVerdict.NeedsProxy => $"Блок напрямую — работает через Proxy ({proxyMs} мс)",
            _ => proxyHttp is null
                ? $"Недоступен ({directErr ?? "ошибка"})"
                : $"Недоступен напрямую и через Proxy ({directErr ?? "таймаут"})"
        };

        return new ServiceCatalogProbeResult(entry, directOk, directMs, proxyOk, proxyMs, verdict, summary);
    }

    private static async Task<(bool Ok, int LatencyMs, string? Error)> ProbeSingleAsync(
        HttpClient client,
        string url,
        TimeSpan timeout,
        CancellationToken ct)
    {
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout);

        Stopwatch sw = Stopwatch.StartNew();
        try
        {
            using HttpRequestMessage req = new(HttpMethod.Get, url);
            using HttpResponseMessage resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, linked.Token);
            sw.Stop();
            int code = (int)resp.StatusCode;
            bool ok = code is >= 200 and < 500;
            return (ok, (int)sw.ElapsedMilliseconds, ok ? null : $"HTTP {code}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (false, -1, "таймаут");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (false, -1, ex.Message);
        }
    }

    private static HttpClient CreateClient(IWebProxy? proxy)
    {
        HttpClientHandler handler = new()
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            UseProxy = proxy is not null,
            Proxy = proxy
        };
        HttpClient client = new(handler, disposeHandler: true);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ORBIT-ServiceDoctor/2.0");
        return client;
    }
}
