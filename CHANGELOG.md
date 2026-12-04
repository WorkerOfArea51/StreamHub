# StreamHub Official Changelog & Release History 🚀

All notable architectural milestones, performance optimizations, and visual updates for the **StreamHub (Android & Windows PC)** ecosystem are documented in this file.

---

### What's New in StreamHub v4.8.462 (Android + Windows PC) 🚀

- 🛡️ **Catalog Publish Retention & Atomic Hero Overflow Trim (`CatalogRepository.kt`)**:
  - Added a 30-second `recentlySavedItems` grace map in `loadEdgeCatalog()` so newly published shows are preserved during concurrent KV shard rebuilds.
  - Replaced the sequential `saveMediaItem(demoted)` loop with a single `CatalogEdgeClient.saveMediaItemsBatch(demotedOverflow)` call to avoid Cloudflare Worker CPU limit errors (`1102`).

---

### What's New in StreamHub v4.8.461 (Android + Windows PC) 🚀

- 🔄 **Windows Updater Rate-Limit Resilience (`AppUpdateService.cs`)**:
  - Added GitHub web redirect fallback (`https://github.com/WorkerOfArea51/StreamHub/releases/latest` → `/releases/tag/{tag}` → `StreamHub-Setup-x64.exe`) when `api.github.com` returns HTTP `403`.

---

### What's New in StreamHub v4.8.460 (Android + Windows PC) 🚀

- 🖱️ **Windows Input, Continue Watching & Profile Hub Polish**:
  - Replaced `OnRootPointerPressed` focus stealing in `MainWindow` with `RootLayout.KeyboardAccelerators` (`F11`, `Escape`), restoring reliable button/carousel/arrow clicks.
  - Fixed `WatchHistoryService.SaveProgress` so active movie rewatches clear stale `CompletedEpisodeIndices` / `IsCompleted`, ensuring immediate PC **Continue Watching** visibility.
  - Removed the redundant **Cloud sync & session** row from `ProfilePage.xaml(.cs)` while retaining **Devices**.
- 🔄 **Cross-Platform Avatar & `UserStats` Sync (`CloudSyncManager.kt`, `UserStatsManager.kt`, `ProfileAndSyncService.cs`, `MyProfilePage.xaml.cs`)**:
  - Synced `AvatarPresetIndex` (including `0`) and blank `AvatarUri` clearing on preset selection, and added `userStats` (`totalWatchMs`, `animeWatchMs`, `movieWatchMs`, `seriesWatchMs`, `streakDays`, `lastWatchDate`) to `CloudSyncPayload` with `item.Category` classification on Windows.
- ✨ **5-Per-Category Featured Hero Auto-Trim (`CatalogRepository.kt`)**:
  - `saveMediaItemSuspending` now trims overflow `isFeatured` titles in the saved item's category down to the 5 newest regardless of whether the newly saved item is featured.

---

### What's New in StreamHub v4.8.459 (Android + Windows PC) 🚀

- 🖥️ **Steam-Style Windows Splash, Devices, Updater & Player Polish**:
  - Added `SplashPage` for boot and post-login sync transitions (`MainWindow`, `AccessGatePage`), `LinkedDevicesPage` + `AccessGateService.SignOutAsync` (`DELETE /api/pair/sessions/:id`), and `AppUpdateService` (`StreamHub-Setup-x64.exe` startup prompt + `AboutPage` check).
  - Fixed fullscreen transport bar bottom alignment (`PlayerFullscreenBarWindow`), Win32/XAML keyboard focus retention (`WindowBackdropHelper`, `MainWindow`), hidden-until-laid-out `VideoHostSurface` stage, faster `libmpv` + `512 KB` prewarm thresholds, and `15s` cold-open stall grace window.
- 🔄 **Hero Carousel Cap, Instant Continue Watching & 3s Cross-Platform Sync**:
  - Fixed `HomeShelvesCalculator` (`Android` + `Windows`) so non-featured titles never hijack the Hero Carousel when featured titles exist, and enforced a 5-per-category Featured Hero cap in `CatalogRepository.saveMediaItemSuspending`.
  - Lowered push debounce to `50ms` and foreground poll interval to `3s` (`CloudSyncManager`, `ProfileAndSyncService`, `MainWindow`), and recorded initial `WatchHistory` immediately on Play (`PlayerSessionController`).
- 📱 **Android About Screen Update Parity**:
  - Moved `AppUpdatePreferenceItem` from `AdvancedPreferencesScreen` into `AboutScreen`.

---

### What's New in StreamHub v4.8.458 (Android + Windows PC) 🚀

- 🖥️ **Windows PC Native Client (`windows/app/`) & Dual-Platform CI**:
  - Added full native C# (.NET 8) + WinUI 3 desktop client with `StreamHub.ico` branding, Direct3D11 `libmpv-2.dll` (`vo=gpu-next`, `hwdec=auto-safe`), Win32 child `HWND` host (`WindowBackdropHelper`), detachable `MiniPlayerWindow`, SMTC media transport keys, and XInput/Gamepad navigation.
  - Hardened all dialog hosts (`DialogHostHelper.TryShowAsync`), `async void` event handlers, and `DownloadManagerService` (45s per-read timeout, `DriveInfo` pre-check, HTTP 416 handling, DOS-safe filenames, debounced registry saves).
  - Updated [`.github/workflows/release.yml`](.github/workflows/release.yml) to build and publish **both** signed Android APKs (`StreamHub-arm64-release.apk`, `StreamHub-arm32-release.apk`) and `StreamHub-Setup-x64.exe` (bundled with `libmpv-2.dll`).
- 📱 **Android Stabilization & Lifecycle Hardening (`android/app/`)**:
  - Re-homed Android Gradle module cleanly to `android/app/` alongside `windows/app/`.
  - Hardened `DownloadManager`, `HttpRangeResumeEngine`, `StorageCacheManager`, lifecycle-guarded navigation (`safeNavigate`/`safePopBack` on `Lifecycle.State.RESUMED`), home scroll preservation, and `PlayerScreen` / `PlayerSubtitlesEngine` stability.
- ☁️ **Cloudflare Worker Dual-Slot Vouchers & D1 Auto-Migration (`cloudflare/worker.js`, `cloudflare/schema.sql`)**:
  - Added dual-slot Phone + PC hardware binding (`bound_pc_device_id`, `pc_device_model`) and `ensureVoucherDualSlotSchema(env.DB)` auto-migration on `/api/vouchers*` endpoints.