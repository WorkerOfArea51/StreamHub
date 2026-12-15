# StreamHub Official Changelog & Release History 🚀

All notable architectural milestones, performance optimizations, and visual updates for the **StreamHub (Android & Windows PC)** ecosystem are documented in this file.

---

### What's New in StreamHub v4.8.472 (Android + Windows PC) 🚀

- 🛡️ **Device & VIP Audit Active Tracking & Stale Owner Cleanup (`cloudflare/worker.js`, `AccessGateManager.kt`, `DeviceAuditDialog.kt`)**:
  - Added 10-minute throttled `recordDeviceAudit` updates inside `GET /api/pair/session-check` and `GET /api/vouchers/check/:deviceId` so already-unlocked VIP, Voucher, and Owner devices report live activity and device/version details on every app launch.
  - Updated `AccessGateManager.checkPermanentSessionRevoked` to send `X-Device-Name` and `X-App-Version` headers on `session-check`.
  - Enabled the **Remove** action on non-active `OWNER` device cards in `DeviceAuditDialog.kt` so stale entries left after a custom ROM flash or OS reinstall can be deleted cleanly while keeping Ban controls hidden on Owner devices.

---

### What's New in StreamHub v4.8.471 (Android + Windows PC) 🚀

- 🔒 **Cloudflare Worker Auth, Ban & Sync Hardening (`cloudflare/worker.js`, `AccessGateManager.kt`, `AccessGateService.cs`, `CloudSyncManager.kt`, `ProfileAndSyncService.cs`, `PcPairingManager.kt`, `ImageDiskCacheService.cs`)**:
  - Auto-renews unrevoked permanent (`owner_` / `vip_perm_`) sync tokens past 90-day expiry via `GET /api/pair/session-check` instead of false-locking devices.
  - Enforced `isSessionTokenRevoked` on `/api/catalog`, admin routes, and voucher QR pairing, blocked IDOR session termination on `DELETE /api/pair/sessions/:pcDeviceId`, cleaned up `linked_pcs` on voucher delete, and removed `cacheTtl: 60` lag on `catalog_version`.
  - Fixed Android ↔ Windows cross-device episode number reconciliation on `WatchHistory` sync, added `userStats` pushback when local stats are newer/higher, enforced <128 KB payload trimming with compressed avatars, evicted corrupted cached `data:image/` avatars on Windows, and capped idle QR auto-refreshes.
- 📱 **Android Player, Downloads, Gestures & UI Stability (`StreamPlayerViewModel.kt`, `AudioDelayAudioProcessor.kt`, `SmartMatroskaExtractor.kt`, `DownloadManager.kt`, `HttpRangeResumeEngine.kt`, `PlayerGesturesHandler.kt`, `MpvSeekbar.kt`, `PlayerSubtitlesEngine.kt`, `MainActivity.kt`, `TrailerPlayerDialog.kt`, `LinkPcDeviceDialog.kt`)**:
  - Wired external audio track loading (`MergingMediaSource`), fixed `AudioDelayAudioProcessor` memory allocation + negative delay sync, prevented duplicate `LoudnessEnhancer` attachment, and isolated `StreamPreloadManager` HTTP calls onto its own dispatcher.
  - Hardened background download resume/Wi-Fi-only checks, `DownloadActionReceiver` initialization, `HttpRangeResumeEngine` WakeLock/job handoff, and `SmartMatroskaExtractor` seeks & scheme normalization.
  - Fixed stale gesture callbacks, seekbar cancel/dispose scrubbing locks, subtitle drag relayout & delayed cue drops, deep-link gating (`offline:` support + Splash/AccessGate wait), CameraX teardown/stride decoding, and trailer WebView fullscreen reuse.
- 🖥️ **Windows PC Engine, Cache, Window & Shell Stability (`LocalStreamCacheServer.cs`, `DownloadManagerService.cs`, `MpvPlayerEngine.cs`, `MainWindow.xaml.cs`, `WindowBackdropHelper.cs`, `PlayerPage.xaml.cs`, `MiniPlayerWindow.xaml.cs`, `TrailerPlayerDialog.cs`, `MediaShelfRow.xaml.cs`, `ClickableSurface.cs`, `MainShellPage.xaml.cs`)**:
  - Eliminated UI-thread shutdown hangs in cache server/download disposal and fast-dismiss `TrailerPlayerDialog` `ObjectDisposedException`.
  - Synchronized `ColdOpenFromZeroAsync` metadata writes, guarded minimized `-32000` bounds & fullscreen Always-On-Top restore, prevented overlay/pill collisions, synced `SetMute` & mini-player pause SMTC state, cleared virtualized hover states, and refreshed all cached shell tabs cleanly on navigation return.