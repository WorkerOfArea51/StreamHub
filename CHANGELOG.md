# StreamHub Official Changelog & Release History 🚀

All notable architectural milestones, performance optimizations, and visual updates for the **StreamHub (Android & Windows PC)** ecosystem are documented in this file.

---

### What's New in StreamHub v4.8.466 (Android + Windows PC) 🚀

- 🎨 **Windows Franchise Timeline & More Like This Parity (`DetailsPage.xaml`, `DetailsPage.xaml.cs`, `DetailsModels.cs`)**:
  - Rebuilt Windows **Franchise Universe Timeline** cards as `288px` horizontal split cards matching Android's `DetailsFranchiseSection`: `96×142` poster with corner order badge, completion checkmark, center gold play indicator on `CURRENT`, progress bar, full untruncated color-coded relation pills, and `FranchiseService.GetSeasonCardSubtitle` metadata.
  - Updated Windows **More Like This** recommendation cards (`BindRecommendations` + XAML template) to strip `tmdb_rec_`/`anilist_rec_`/`mal_rec_` prefixes when matching catalog items, remove `"DISCOVER"` / `"Catalog Discovery"` clutter, and render clean bottom-left rating pills.

---

### What's New in StreamHub v4.8.465 (Android + Windows PC) 🚀

- 📥 **Android Background Download Foreground Service (`DownloadForegroundService.kt`, `DownloadManager.kt`, `DownloadNotificationHelper.kt`, `AndroidManifest.xml`)**:
  - Added `DownloadForegroundService` (`FOREGROUND_SERVICE_TYPE_DATA_SYNC`) with `PARTIAL_WAKE_LOCK` and `WifiLock` and wired `syncForegroundService()` into `DownloadManager`, preventing Android 14+/HyperOS from cutting off background DNS & sockets while switching apps.

---

### What's New in StreamHub v4.8.464 (Android + Windows PC) 🚀

- 👤 **Bidirectional Custom Avatar Sync (`CloudSyncManager.kt`, `UserProfileManager.kt`, `ProfileAndSyncService.cs`, `ProfilePage.xaml.cs`, `EditProfilePage.xaml.cs`)**:
  - Added `avatarUri` to Android's `SyncedProfileDto` / `buildSyncPayload()` / `restoreProfile()`, encoding local gallery avatars as `160×160` JPEG `data:image/jpeg;base64,...` URIs and decoding them on both Android and Windows PC (`%LOCALAPPDATA%\StreamHub\avatar_cache\`).
- 🔔 **Notification Inbox, Fast PC Sync & KV Read Reduction (`BroadcastManager.kt`, `NotificationInboxManager.kt`, `MainWindow.xaml.cs`, `HomePage.xaml.cs`, `cloudflare/worker.js`)**:
  - Recorded admin-sent broadcasts directly into `NotificationInboxManager` and normalized `bcast_` IDs so the Android Bell inbox & badge update immediately.
  - Lowered Windows broadcast sync interval from 180s to **5s** and catalog ETag sync to **15s**, moved `VerifyAndSyncSessionAsync` to **30s**, and added `cacheTtl: 60` on `revoked_pc:` and `catalog_version` in `cloudflare/worker.js`.
  - Hid `RootLayout.KeyboardAcceleratorPlacementMode` in `MainWindow.xaml.cs` to eliminate the stuck `F11` tooltip popup.
- 🎬 **Android Hero Carousel & Home Tab Stability (`HeroCarousel.kt`, `HomeScreen.kt`)**:
  - Switched `HeroCarousel` (`n >= 2`) to virtual-slot rendering (`slotOffset in -1..2`) so 2-show carousels wrap cleanly into the upcoming pill without a black gap, and reset `HeroCarousel` index only when `featuredItems` changes.
  - Reset `homeVerticalListState` directly on category tab switches to eliminate the 1-frame scroll jump.
