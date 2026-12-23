using System;
using StreamHub.Windows.Core.Security;
using StreamHub.Windows.Data.Api;
using StreamHub.Windows.Data.Catalog;
using StreamHub.Windows.Data.Http;
using StreamHub.Windows.Data.User;
using StreamHub.Windows.NativeOS;
using StreamHub.Windows.Player.Cache;
using StreamHub.Windows.Player.Engine;
using StreamHub.Windows.UI.Theme;

namespace StreamHub.Windows.Core;

/// <summary>
/// Lightweight application dependency container owning core singletons for Windows.
/// Strictly decoupled from XAML UI classes.
/// </summary>
public sealed class AppServices : IDisposable
{
    public static AppServices Current { get; private set; } = null!;

    public WindowsVaultStorage Vault { get; }
    public AdminSecurityGate AdminGate { get; }
    public HighThroughputHttpClient Http { get; }
    public CloudflareCatalogClient CloudflareClient { get; }
    public PairingAndSyncClient PairingClient { get; }
    public AccessGateService AccessGate { get; }
    public CatalogRepository Catalog { get; }
    public MyListService MyList { get; }
    public WatchHistoryService WatchHistory { get; }
    public StorageAndPrefsService StorageAndPrefs { get; }
    public DownloadManagerService Downloads { get; }
    public ProfileAndSyncService ProfileSync { get; }
    public NotificationInboxService Notifications { get; }
    public DetailsMetadataService DetailsMetadata { get; }
    public OnlineSubtitleService OnlineSubtitles { get; }
    public SpeedTestService SpeedTest { get; }
    public ThemeService Theme { get; }
    public MpvPlayerEngine PlayerEngine { get; }
    public LocalStreamCacheServer StreamCache { get; }
    public StreamPrewarmService StreamPrewarm { get; }
    public MediaTransportService MediaTransport { get; }

    private AppServices()
    {
        Vault = new WindowsVaultStorage();
        AdminGate = new AdminSecurityGate(Vault);
        Http = new HighThroughputHttpClient();
        var appVer = Data.Api.AppUpdateService.GetCurrentVersion();
        var appVerString = $"{appVer.Major}.{appVer.Minor}.{Math.Max(0, appVer.Build)}";
        CloudflareClient = new CloudflareCatalogClient(Http, appVerString)
        {
            AdminTokenProvider = () => AdminGate.GetValidAdminToken()
        };
        PairingClient = new PairingAndSyncClient(Http, appVerString);
        SpeedTest = new SpeedTestService(Http);
        DetailsMetadata = new DetailsMetadataService(Http)
        {
            AdminTokenProvider = () => AdminGate.GetValidAdminToken(),
            DeviceIdProvider = () => WindowsDeviceIdentity.GetHashedDeviceId()
        };
        OnlineSubtitles = new OnlineSubtitleService(Http);
        AccessGate = new AccessGateService(Vault, AdminGate, CloudflareClient);
        DetailsMetadata.SyncTokenProvider = () => AccessGate.SyncToken;
        Http.AdminTokenProvider = () => AdminGate.GetValidAdminToken();
        Http.SyncTokenProvider = () => AccessGate.SyncToken;
        Http.DeviceIdProvider = () => WindowsDeviceIdentity.GetHashedDeviceId();
        Catalog = new CatalogRepository(CloudflareClient);
        MyList = new MyListService();
        WatchHistory = new WatchHistoryService();
        StorageAndPrefs = new StorageAndPrefsService();
        Downloads = new DownloadManagerService(Http, StorageAndPrefs);
        StorageAndPrefs.AppDownloadsBytesProvider = () => Downloads.GetTotalDownloadedBytes();
        ProfileSync = new ProfileAndSyncService(PairingClient, AccessGate, MyList, WatchHistory, StorageAndPrefs);
        Notifications = new NotificationInboxService(Catalog, MyList, StorageAndPrefs);
        Theme = new ThemeService();
        PlayerEngine = new MpvPlayerEngine();
        StreamCache = new LocalStreamCacheServer(Http)
        {
            MaxCacheGbProvider = () => StorageAndPrefs.CacheLimitGb,
            CacheTtlHoursProvider = () => StorageAndPrefs.CacheTtlHours
        };
        StreamPrewarm = new StreamPrewarmService(Http, StreamCache)
        {
            SmartPrewarmEnabledProvider = () => StorageAndPrefs.SmartPrewarmEnabled,
            BingePrecacheEnabledProvider = () => StorageAndPrefs.BingePrecacheEnabled
        };
        MediaTransport = new MediaTransportService();
    }

    public static void Initialize()
    {
        Current ??= new AppServices();
    }

    public void Dispose()
    {
        StreamPrewarm.Dispose();
        Downloads.Dispose();
        ProfileSync.Dispose();
        StreamCache.Dispose();
        PlayerEngine.Dispose();
        MediaTransport.Dispose();
        WatchHistory.Dispose();
        StorageAndPrefs.Dispose();
        Http.Dispose();
    }
}
