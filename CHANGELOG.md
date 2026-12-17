# StreamHub Official Changelog & Release History 🚀

All notable architectural milestones, performance optimizations, and visual updates for the **StreamHub (Android & Windows PC)** ecosystem are documented in this file.

---

### What's New in StreamHub v4.8.474 (Android + Windows PC) 🚀

- ☁️ **Cloudflare Worker Voucher Token Refresh & Ban-Safe Audit Cleanup (`cloudflare/worker.js`)**:
  - Extended `GET /api/pair/session-check` to validate and refresh expired `SH-*` voucher `syncToken`s against active D1/KV voucher records so long-running Windows voucher sessions do not falsely revoke after the 7-day token TTL.
  - Updated `DELETE /api/admin/audit/device/:id` to preserve `revoked_pc:` KV ban markers and evict stale `DEVICE_AUDIT_WRITE_MAP` throttle entries (leaving unbanning exclusively to `/api/admin/audit/unban`).
- 📱 **Android Foreground Revocation Parity, Clock Guard & Audit Safety (`android/app/`)**:
  - Added throttled foreground ban/expiry re-verification (`AccessGateManager.checkSessionOnForeground`, 120s cooldown) wired into `ProcessLifecycleOwner.onStart` (`StreamHubApplication.kt`), plus `KEY_LAST_SEEN_UTC_MS` anti-clock-rollback protection and voucher expiry/remaining-day updates.
  - Updated `DeviceAuditDialog.kt` to hide **Remove** on actively banned cards so bans cannot be orphaned in KV, replaced ad-hoc cache deletion scope in `StreamCacheManager.kt` with a supervised `cacheScope`, added title matching to `ACTION_WATCH` broadcasts in `HomeScreen.kt`, and pruned superseded broadcast notifications in `NotificationInboxManager.kt`.
- 🖥️ **Windows PC Dynamic Version Telemetry, Quota Relief & Broadcast Parity (`windows/app/`)**:
  - Passed `AppUpdateService.GetCurrentVersion()` directly into `CloudflareCatalogClient` and `PairingAndSyncClient` inside `AppServices.cs` (fixing the hardcoded `4.8.458` Device Audit bug) and aligned version fallbacks across `AppUpdateService.cs`, `AboutPage.xaml.cs`, `StreamHub.Windows.csproj`, and `StreamHub.iss`.
  - Wired rotated `syncToken` persistence inside `AccessGateService.VerifyActiveSessionAsync`, relaxed `MainWindow` session health polling (`15s` timer / `90s` idle / `30s` focus regain), replaced `ContinueWith`/`t.Result` in `DownloadsPage.xaml.cs` with `RefreshDriveStatsAsync`, and brought `HomePage.xaml.cs` & `NotificationInboxService.cs` broadcast badges, title lookup, and cleared/superseded cleanup into parity with Android.

---

### What's New in StreamHub v4.8.473 (Android + Windows PC) 🚀

- ☁️ **Cloudflare Worker Concurrency, Sync Merge & Voucher Audit Headers (`cloudflare/worker.js`)**:
  - Added oldest-key overflow eviction to `RATE_LIMIT_MAP` when >5,000 keys accumulate inside one window.
  - Updated `GET /api/vouchers/check/:deviceId` to forward live `X-Device-Name` and `X-App-Version` headers into `recordDeviceAudit`, updating 30-day voucher entries from generic `ANDROID` to real device models and versions.
  - Added per-section LWW timestamp conflict protection (`profileUpdatedAt`, `myListUpdatedAt`, `watchHistoryUpdatedAt`, `recentSearchesUpdatedAt`, clear watermarks, deletion tombstones, and max watch stats) inside `PUT /api/sync/:syncId` so stale devices cannot overwrite newer Phone or PC progress.
- 📱 **Android Deep-Links, Notifications, Audit UX, Broadcast Studio & Modularization (`android/app/`)**:
  - Fixed Episode, Franchise, and Admin Broadcast system notification taps via `streamhub://media/<id>` `ACTION_VIEW` intents + fallback extras (`mediaId`, `broadcast_action_type`/`broadcast_action_target`) in `NotificationAlertManager.kt` and `MainActivity.kt`.
  - Updated `CatalogRepository` 5-minute background poll to detect `updatedAt` changes via `CatalogEdgeClient` `ETag` parsing (catching episode/link/poster updates when total show count is unchanged) and attached `X-Device-Name`/`X-App-Version`/`X-Platform` headers to voucher checks.
  - Added exact-timestamp scheduled auto-expiry pruning + retired broadcast cleanup across `NotificationInboxManager.kt`, `BroadcastManager.kt`, and `NotificationsInboxScreen.kt` so expired alerts automatically clear from the Bell badge, Inbox list, and notification shade.
  - Added tap-to-filter `SH-...` voucher badges & filter bar inside `DeviceAuditDialog.kt`; relocated `Inspect Cached Streams` cleanly into its own sub-pill in `StorageCacheBreakdown.kt`; fixed clipped `ANNOUNCEMENT TONE` & Quick Template cards in `BroadcastFormInputs.kt` / `BroadcastQuickTemplates.kt`; bounded metadata caches; added stable `HistoryHeader.kt` keys; and modularized `StreamPlayerViewModel.kt` & `MetadataFetchManager.kt` (`PlayerModels.kt`, `PlayerTrackAndErrorHelpers.kt`, `MetadataModels.kt`, `MetadataParsersAndMaps.kt`).
- 🖥️ **Windows PC Seamless Auto-Updater, Phone-Matched Update UI & Stability (`windows/app/`, `windows/installer/`)**:
  - Replaced plain native update prompts with Android-matched Material 3 Expressive `AppUpdateDialog.cs` featuring version/size badges, parsed Markdown `WHAT'S NEW` notes, inline download progress, and retry controls.
  - Wired `/SP- /SILENT /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS /RELAUNCH=1` in `AppUpdateService.cs` + `CloseRunningStreamHub()` in `StreamHub.iss` so in-app and manual installer upgrades close cleanly without prompting *"Automatically close the applications"* and automatically relaunch after install.
  - Added exact-timestamp expiry pruning and retired-broadcast cleanup in `NotificationInboxService.cs`, seekbar scrub-state reset on unload in `MpvSeekbarControl.xaml.cs`, clean `CancellationTokenSource` disposal in `DownloadManagerService.DeleteSeriesPermanently`, and 200-entry bounds on `DetailsMetadataService` caches.

---

### What's New in StreamHub v4.8.472 (Android + Windows PC) 🚀

- 🛡️ **Device & VIP Audit Active Tracking & Stale Owner Cleanup (`cloudflare/worker.js`, `AccessGateManager.kt`, `DeviceAuditDialog.kt`)**:
  - Added 10-minute throttled `recordDeviceAudit` updates inside `GET /api/pair/session-check` and `GET /api/vouchers/check/:deviceId` so already-unlocked VIP, Voucher, and Owner devices report live activity and device/version details on every app launch.
  - Updated `AccessGateManager.checkPermanentSessionRevoked` to send `X-Device-Name` and `X-App-Version` headers on `session-check`.
  - Enabled the **Remove** action on non-active `OWNER` device cards in `DeviceAuditDialog.kt` so stale entries left after a custom ROM flash or OS reinstall can be deleted cleanly while keeping Ban controls hidden on Owner devices.