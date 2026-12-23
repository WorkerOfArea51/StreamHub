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
            AllowAutoRedirect = allowAutoRedirect,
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

        var authHandler = new BackendAuthHandler(socketsHandler, this);

        var client = new HttpClient(authHandler, disposeHandler: true)
        {
            Timeout = timeoutSeconds <= 0 ? Timeout.InfiniteTimeSpan : TimeSpan.FromSeconds(timeoutSeconds),
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };
        return client;
    }

    /// <summary>
    /// Attaches signed session/admin tokens and device identity strictly to StreamHub
    /// backend hosts without overwriting headers explicitly set by callers.
    /// </summary>
    private sealed class BackendAuthHandler : DelegatingHandler
    {
        private readonly HighThroughputHttpClient _owner;

        public BackendAuthHandler(HttpMessageHandler innerHandler, HighThroughputHttpClient owner)
            : base(innerHandler)
        {
            _owner = owner;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var isTrustedAuthTarget = request.RequestUri is { } uri &&
                string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                BackendConfig.IsAuthHost(uri.Host);

            if (!isTrustedAuthTarget)
            {
                request.Headers.Authorization = null;
                request.Headers.Remove("X-Sync-Token");
                request.Headers.Remove("X-Device-Id");
                return base.SendAsync(request, cancellationToken);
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
            return base.SendAsync(request, cancellationToken);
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
