# 🏛️ StreamHub Master Architecture & System Blueprint

Welcome to the architectural blueprint of **StreamHub** — a high-performance, zero-cost **Android & Windows PC** media streaming ecosystem built with Kotlin + Jetpack Compose + Media3 (Android), C# .NET 8 + WinUI 3 + `libmpv` (Windows), and Cloudflare Edge Workers (D1 + KV).

---

## 🗺️ High-Level System Overview

```mermaid
flowchart TD
    subgraph Cloud["☁️ Cloudflare Edge & Upstream Storage"]
        CF_Worker["⚡ Cloudflare Anycast Worker\nstream-proxy"]
        CF_D1[("🗄️ Cloudflare D1 SQLite\nMaster Relational DB")]
        CF_KV[("📦 Cloudflare Auto-Sharded KV\n80% Capped Category Shards")]
        VPS["🖥️ Upstream Storage Server\nHigh-speed video file storage"]

        CF_Worker <-->|Master SQL queries| CF_D1
        CF_Worker <-->|Fast 15ms ETag reads| CF_KV
        CF_Worker <-->|Proxy Range requests| VPS
    end

    subgraph AndroidApp["📱 StreamHub Android (android/app/)"]
        A_Data["📚 data/\nCatalogRepository, OkHttp, VoucherManager"]
        A_Player["🎬 player/\nExoPlayer, SmartMatroskaExtractor, StreamCacheManager"]
        A_UI["🎨 ui/\nJetpack Compose Material 3 Screens"]

        A_Data --> A_UI
        A_UI --> A_Player
        A_Player <-->|HTTP Range Chunks| CF_Worker
    end

    subgraph WindowsApp["🖥️ StreamHub Windows PC (windows/app/)"]
        W_Core["🔐 Core/ & Data/\nDPAPI Vault, HighThroughputHttpClient, CatalogRepository"]
        W_Player["🎬 Player/ & NativeOS/\nDirect3D11 libmpv, HWND Host, SMTC, Gamepad"]
        W_UI["🎨 UI/\nWinUI 3 Pages, MiniPlayer, Dialogs"]

        W_Core --> W_UI
        W_UI --> W_Player
        W_Player <-->|HTTP Range Chunks| CF_Worker
    end

    CF_Worker -->|15ms ETag Catalog JSON + Dual-Slot Vouchers| A_Data
    CF_Worker -->|15ms ETag Catalog JSON + Dual-Slot Vouchers| W_Core
```

---

## 🧱 Android Architecture (`android/app/src/main/java/com/streamhub/app/`)

StreamHub enforces strict **Layer Separation** — `data/` never imports Jetpack Compose UI:

1. **`data/` — The Data Layer**:
   - Talks to the Cloudflare Edge Worker (`CatalogEdgeClient`) using HTTP 304 ETag validation (~15ms) and caches the catalog locally.
   - Manages Watch History, My List, Downloads (`DownloadManager` + `HttpRangeResumeEngine`), `StorageCacheManager`, and `VoucherManager` / `AdminManager`.
2. **`player/` — The Player Layer**:
   - Powers playback via AndroidX Media3 ExoPlayer, `SmartMatroskaExtractor` (head/tail MKV Cues resolution), `HighThroughputSocketFactory` (2 MB TCP receive window), and `StreamCacheManager`.
   - Binds play/pause intent strictly to `player.playWhenReady`.
3. **`ui/` — The Compose Presentation Layer**:
   - Decomposed into feature-isolated screens (`home`, `player`, `details`, `mylist`, `downloads`, `search`, `broadcast`, `storage`, `history`, `profile`, `settings`, `about`, `splash`) and `Creator Studio` / `Studio Tools` dialogs.

---

## 🖥️ Windows PC Architecture (`windows/app/`)

1. **`Core/` — Security & Config**:
   - Pure C# domain models, `BackendConfig`, `WindowsVaultStorage` (Windows DPAPI `DataProtectionScope.CurrentUser`), `WindowsDeviceIdentity`, `AccessGateService`, and build-time `GeneratedSecrets.g.cs`.
2. **`Data/` — Networking & Repositories**:
   - `HighThroughputHttpClient` (2 MB TCP receive buffers + stall eviction), `CloudflareCatalogClient`, `CatalogRepository`, `DownloadManagerService`, `WatchHistoryService`, and `MyListService`.
3. **`Player/` — Direct3D11 `libmpv` Engine**:
   - P/Invoke bindings to `libmpv-2.dll` (`vo=gpu-next`, `gpu-api=d3d11`, `hwdec=auto-safe`, `demuxer-max-bytes=256MB`), native `libass` anime subtitles, instant audio switching, and 200% volume boost.
4. **`Input/` & `NativeOS/` — Desktop & Hardware Integration**:
   - `KeyboardShortcutRouter`, `GamepadController` (`Windows.Gaming.Input`), `WindowBackdropHelper` (Mica/Acrylic + borderless fullscreen + Win32 child `HWND`), and `MediaTransportService` (Windows SMTC hardware keys).
5. **`UI/` — WinUI 3 Pages & Controls**:
   - Modular pages (`AccessGatePage`, `MainShellPage`, `HomePage`, `DetailsPage`, `PlayerPage`, `MiniPlayerWindow`, `DownloadsPage`, `MyListPage`, `HistoryPage`, `SettingsPage`, etc.) and safe `DialogHostHelper`.

---

## ⚡ Streaming & Dual-Slot Security Design

```mermaid
sequenceDiagram
    autonumber
    actor User as 👤 User
    participant UI as 🎨 Player UI (Android / Windows)
    participant Engine as 🎬 ExoPlayer / libmpv
    participant Worker as ⚡ Cloudflare Worker
    participant Storage as 🖥️ Upstream Storage

    User->>UI: Taps "Watch Now"
    UI->>Engine: Prepare stream URL with saved resume position
    Engine->>Worker: HTTP Range request (2 MB TCP window)
    Worker->>Storage: Proxies Range request
    Storage-->>Worker: Streams raw video bytes
    Worker-->>Engine: Returns bytes via Cloudflare Anycast
    Engine->>UI: Renders keyframe in < 1 second
```

### Security & Privacy Guarantees
1. **Zero Secrets in Source**: API keys are injected at build time (`local.properties` / `windows/secrets.props` / GitHub Secrets); Owner & VIP credentials live exclusively in Cloudflare Worker Secrets.
2. **Server-Issued Signed Tokens**: `/api/auth/owner` and `/api/vouchers/redeem` issue HMAC-signed Bearer `adminToken` and `syncToken` payloads.
3. **Dual-Slot Phone + PC VIP Vouchers**: Each `SH-XXXX-YYYY-ZZZZ` code supports 1 Android slot (`bound_device_id`) and 1 Windows PC slot (`bound_pc_device_id`) on a shared 30-day pass, rejecting additional unauthorized devices with `BOUND_TO_ANOTHER_DEVICE`.
4. **Release Hardening**: Android release builds use R8 minification and log stripping; Windows release builds strip debug symbols and strip `SecureLogger` calls via `[Conditional("DEBUG")]`.
