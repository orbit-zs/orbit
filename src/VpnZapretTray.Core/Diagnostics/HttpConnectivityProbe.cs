using System.Diagnostics;
using System.Net;
using VpnZapretTray.Core.Abstractions;
using VpnZapretTray.Core.Domain;

namespace VpnZapretTray.Core.Diagnostics;

/// <summary>
/// Performs real end-to-end DNS + TCP + TLS/HTTP connectivity checks across target endpoints
/// (e.g. YouTube, Discord, Cloudflare) rather than relying solely on raw TCP connect.
/// </summary>
public sealed class HttpConnectivityProbe : IConnectivityProbe, IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsClient;
    private readonly IClock _clock;

    public HttpConnectivityProbe(HttpMessageHandler? handler = null, IClock? clock = null)
    {
        _clock = clock ?? SystemClock.Instance;
        if (handler is not null)
        {
            _http = new HttpClient(handler, disposeHandler: false);
            _ownsClient = false;
        }
        else
        {
            HttpClientHandler h = new()
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.None
            };
            _http = new HttpClient(h, disposeHandler: true);
            _ownsClient = true;
        }

        _http.DefaultRequestHeaders.UserAgent.ParseAdd("VpnZapretTray-HealthProbe/2.0");
    }

    public async Task<ConnectivityCheckResult> CheckAsync(
        IReadOnlyList<string> endpoints,
        TimeSpan perEndpointTimeout,
        CancellationToken cancellationToken = default)
    {
        if (endpoints.Count == 0)
        {
            return new ConnectivityCheckResult(_clock.UtcNow, Array.Empty<EndpointProbeResult>());
        }

        Task<EndpointProbeResult>[] tasks = endpoints
            .Select(ep => ProbeSingleAsync(ep, perEndpointTimeout, cancellationToken))
            .ToArray();

        EndpointProbeResult[] results = await Task.WhenAll(tasks);
        return new ConnectivityCheckResult(_clock.UtcNow, results);
    }

    private async Task<EndpointProbeResult> ProbeSingleAsync(
        string endpoint,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? uri) ||
            (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
             !uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)))
        {
            return new EndpointProbeResult(endpoint, false, -1, null, "Invalid HTTP/HTTPS URI");
        }

        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);

        Stopwatch sw = Stopwatch.StartNew();
        try
        {
            using HttpRequestMessage req = new(HttpMethod.Get, uri);
            using HttpResponseMessage resp = await _http.SendAsync(
                req,
                HttpCompletionOption.ResponseHeadersRead,
                linked.Token);
            sw.Stop();

            int status = (int)resp.StatusCode;
            // Any non-5xx HTTP response proves DNS, TCP, TLS handshake, and HTTP server response succeeded
            bool reachable = status is >= 200 and < 500;
            return new EndpointProbeResult(
                endpoint,
                reachable,
                (int)sw.ElapsedMilliseconds,
                status,
                reachable ? null : $"HTTP {status}");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            return new EndpointProbeResult(endpoint, false, -1, null, $"Timeout ({(int)timeout.TotalMilliseconds} ms)");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            sw.Stop();
            return new EndpointProbeResult(endpoint, false, -1, null, ex.Message);
        }
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _http.Dispose();
        }
    }
}
