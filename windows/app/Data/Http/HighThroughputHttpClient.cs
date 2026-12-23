using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using StreamHub.Windows.Core.Config;

namespace StreamHub.Windows.Data.Http;

/// <summary>
/// Centralized HTTP factory tuned for Cloudflare Anycast Edge and high-throughput streaming.
/// Configures 2 MB TCP receive buffers and TCP_NODELAY matching Android's HighThroughputSocketFactory.
/// </summary>
public sealed class HighThroughputHttpClient : IDisposable
{
    private const int ReceiveWindowBytes = 2 * 1024 * 1024;
    private const int SendWindowBytes = 512 * 1024;

    private readonly object _streamingLock = new();
    private HttpClient _streamingClient;
    private HttpClient _upstreamProxyClient;

    public HttpClient EdgeClient { get; }
    public HttpClient ApiClient { get; }
    public HttpClient DownloadClient { get; }
    public HttpClient PrewarmClient { get; }

    public Func<string>? AdminTokenProvider { get; set; }
    public Func<string>? SyncTokenProvider { get; set; }
    public Func<string>? DeviceIdProvider { get; set; }

    public HttpClient StreamingClient
    {
        get
        {
            lock (_streamingLock) return _streamingClient;
        }
    }

    public HttpClient UpstreamProxyClient
    {
        get
        {
            lock (_streamingLock) return _upstreamProxyClient;
        }
    }

    public HighThroughputHttpClient()
    {
        EdgeClient = CreateTunedClient(timeoutSeconds: 60, maxConnectionsPerServer: 6, decompress: true);
        ApiClient = CreateTunedClient(timeoutSeconds: 30, maxConnectionsPerServer: 8, decompress: true);
        DownloadClient = CreateTunedClient(timeoutSeconds: 0, maxConnectionsPerServer: 2, decompress: false);
        PrewarmClient = CreateTunedClient(timeoutSeconds: 20, maxConnectionsPerServer: 3, decompress: false);
        _streamingClient = CreateTunedClient(timeoutSeconds: 0, maxConnectionsPerServer: 4, decompress: false);
        _upstreamProxyClient = CreateTunedClient(timeoutSeconds: 0, maxConnectionsPerServer: 4, allowAutoRedirect: false, decompress: false);
    }

    /// <summary>
    /// Swaps the streaming HttpClient to evict throttled sockets without aborting concurrent
    /// background downloads or active transfers (deferred disposal lets in-flight reads drain).
    /// </summary>
    public void EvictStreamingPool()
    {
        HttpClient oldStream;
        HttpClient oldProxy;
        lock (_streamingLock)
        {
            oldStream = _streamingClient;
            oldProxy = _upstreamProxyClient;
            _streamingClient = CreateTunedClient(timeoutSeconds: 0, maxConnectionsPerServer: 4, decompress: false);
            _upstreamProxyClient = CreateTunedClient(timeoutSeconds: 0, maxConnectionsPerServer: 4, allowAutoRedirect: false, decompress: false);
        }
        _ = System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(120)).ContinueWith(_ =>
        {
            try { oldStream.Dispose(); } catch { }
            try { oldProxy.Dispose(); } catch { }
        });
    }

    private HttpClient CreateTunedClient(int timeoutSeconds, int maxConnectionsPerServer, bool allowAutoRedirect = true, bool decompress = true)
    {
        var socketsHandler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = decompress ? DecompressionMethods.All : DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(3),
            ConnectTimeout = TimeSpan.FromSeconds(15),
            MaxConnectionsPerServer = maxConnectionsPerServer,
            EnableMultipleHttp2Connections = true,
            ConnectCallback = async (context, cancellationToken) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp)
                {
                    NoDelay = true,
                    ReceiveBufferSize = ReceiveWindowBytes,
                    SendBufferSize = SendWindowBytes
                };
                try
                {
                    socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                    await socket.ConnectAsync(context.DnsEndPoint, cancellationToken).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        };

        var authHandler = new BackendAuthHandler(socketsHandler, this, allowAutoRedirect);

        var client = new HttpClient(authHandler, disposeHandler: true)
        {
            Timeout = timeoutSeconds <= 0 ? Timeout.InfiniteTimeSpan : TimeSpan.FromSeconds(timeoutSeconds),
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };
        return client;
    }

    /// <summary>
    /// Attaches signed session/admin tokens and device identity strictly to the exact
    /// HTTPS StreamHub Worker host, and handles redirects manually per hop so custom
    /// auth headers (X-Sync-Token, X-Device-Id, Authorization) never leak across hosts.
    /// </summary>
    private sealed class BackendAuthHandler : DelegatingHandler
    {
        private const int MaxRedirects = 8;
        private readonly HighThroughputHttpClient _owner;
        private readonly bool _followRedirects;

        public BackendAuthHandler(HttpMessageHandler innerHandler, HighThroughputHttpClient owner, bool followRedirects)
            : base(innerHandler)
        {
            _owner = owner;
            _followRedirects = followRedirects;
        }

        private void ApplyAuthPolicy(HttpRequestMessage request)
        {
            var isTrustedAuthTarget = request.RequestUri is { } uri &&
                string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                BackendConfig.IsAuthHost(uri.Host);

            if (!isTrustedAuthTarget)
            {
                request.Headers.Authorization = null;
                request.Headers.Remove("X-Sync-Token");
                request.Headers.Remove("X-Device-Id");
                return;
            }

            if (request.Headers.Authorization is null)
            {
                var adminToken = _owner.AdminTokenProvider?.Invoke();
                if (!string.IsNullOrWhiteSpace(adminToken))
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
            }
            if (!request.Headers.Contains("X-Sync-Token"))
            {
                var syncToken = _owner.SyncTokenProvider?.Invoke();
                if (!string.IsNullOrWhiteSpace(syncToken))
                    request.Headers.TryAddWithoutValidation("X-Sync-Token", syncToken);
            }
            if (!request.Headers.Contains("X-Device-Id"))
            {
                var deviceId = _owner.DeviceIdProvider?.Invoke();
                if (!string.IsNullOrWhiteSpace(deviceId))
                    request.Headers.TryAddWithoutValidation("X-Device-Id", deviceId);
            }
        }

        private static bool IsRedirectStatus(HttpStatusCode code) =>
            code is HttpStatusCode.MovedPermanently
                or HttpStatusCode.Found
                or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect
                or HttpStatusCode.PermanentRedirect;

        private static HttpRequestMessage CreateRedirectRequest(HttpRequestMessage original, Uri nextUri, HttpStatusCode status)
        {
            var method = original.Method;
            var dropBody = false;
            if (status == HttpStatusCode.SeeOther ||
                ((status == HttpStatusCode.MovedPermanently || status == HttpStatusCode.Found) && method != HttpMethod.Get && method != HttpMethod.Head))
            {
                method = HttpMethod.Get;
                dropBody = true;
            }

            var next = new HttpRequestMessage(method, nextUri)
            {
                Version = original.Version,
                VersionPolicy = original.VersionPolicy
            };

            if (!dropBody && original.Content is not null)
                next.Content = original.Content;

            foreach (var header in original.Headers)
            {
                if (header.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase) ||
                    header.Key.Equals("X-Sync-Token", StringComparison.OrdinalIgnoreCase) ||
                    header.Key.Equals("X-Device-Id", StringComparison.OrdinalIgnoreCase) ||
                    header.Key.Equals("Host", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                next.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
            return next;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var current = request;
            for (int hop = 0; ; hop++)
            {
                ApplyAuthPolicy(current);
                var response = await base.SendAsync(current, cancellationToken).ConfigureAwait(false);
                if (!_followRedirects || !IsRedirectStatus(response.StatusCode) || hop >= MaxRedirects)
                    return response;

                var location = response.Headers.Location;
                if (location is null || current.RequestUri is null)
                    return response;

                var nextUri = location.IsAbsoluteUri ? location : new Uri(current.RequestUri, location);
                if (nextUri.Scheme != Uri.UriSchemeHttp && nextUri.Scheme != Uri.UriSchemeHttps)
                    return response;

                var next = CreateRedirectRequest(current, nextUri, response.StatusCode);
                response.Dispose();
                if (!ReferenceEquals(current, request))
                {
                    if (ReferenceEquals(current.Content, next.Content))
                        current.Content = null;
                    current.Dispose();
                }
                current = next;
            }
        }
    }

    public void Dispose()
    {
        EdgeClient.Dispose();
        ApiClient.Dispose();
        DownloadClient.Dispose();
        PrewarmClient.Dispose();
        lock (_streamingLock)
        {
            _streamingClient.Dispose();
            _upstreamProxyClient.Dispose();
        }
    }
}
