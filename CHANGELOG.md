# StreamHub Official Changelog & Release History 🚀

All notable architectural milestones, performance optimizations, and visual updates for the **StreamHub (Android & Windows PC)** ecosystem are documented in this file.

---

### What's New in StreamHub v4.8.475 (Android + Windows PC) 🚀

- 📱 **Android Player Gestures, Focus Performance, Subtitles & Cutout UI (`android/app/`)**:
  - Added top status-bar/cutout exclusion (`maxOf(inset + 24.dp, 64.dp portrait / 48.dp landscape)`), RTL-safe left/right `systemGestures` edge exclusion, vertical dead zone (`maxOf(touchSlop, 18.dp)`), and OS-cancel / focus-loss revert handling across `PlayerGesturesHandler.kt` and `MpvSeekbar.kt` (`changedToUpIgnoreConsumed()`).
  - Wired `LocalWindowInfo.current.isWindowFocused` into `StreamPlayerViewModel.setWindowFocused(...)`, pausing Ambient `rememberInfiniteTransition`, wavy seekbar `withFrameMillis`, and 200ms `_playbackProgress` UI ticks while unfocused, and scoped progress collection into dedicated composable hosts in `PlayerScreen.kt`.
  - Moved `DedicatedSubtitleView` to the outer full-screen `Box` in `PlayerScreen.kt`, fixed `scaleByWindow` fractional sizing and center anchor handling in `PlayerSubtitlesEngine.kt`, aligned the yellow swatch (`0xFFFFE066L`) and live preview alignment in `MpvSubtitleSheets.kt`, added horizontal cutout padding to player bars/OSDs/unlock slider, switched seekbar timers to `widthIn(min = 62.dp)`, and added accessibility labels in `PlayerBottomBarControls.kt`.
- 🖥️ **Windows PC Subtitles, TLS & Updater Hardening (`windows/app/`, `.github/workflows/release.yml`)**:
  - Re-enabled `tls-verify=yes` in `MpvPlayerEngine.cs` (all HTTP/HTTPS streams route via `LocalStreamCacheServer` loopback proxy) and added `sub-use-margins=yes`, `sub-align-y=bottom`, and `sub-ass-override` (`"force"` / `"scale"`).
  - Added persisted `SubtitleForceCleanStyle` (with backwards-compatible optional `bool? forceCleanStyle = null` in `StorageAndPrefsService.cs`), wired `PlayerSessionController.cs`, and added **Override Styled Subs (ASS)** + **↺ Reset Defaults** pills in `SubtitlesSheetBuilder.cs`.
  - Hardened `AppUpdateService.cs` with official GitHub HTTPS host verification (initial + final redirect) and `SHA256SUMS.txt` verification via `CryptographicOperations.FixedTimeEquals`; updated `.github/workflows/release.yml` to generate and upload `SHA256SUMS.txt`.
- ☁️ **Cloudflare Worker Security Headers (`cloudflare/worker.js`)**:
  - Added `Referrer-Policy: no-referrer` and `Strict-Transport-Security: max-age=31536000; includeSubDomains` to `jsonRes(...)` headers and bumped `/`-health version to `4.8.475`.

---

### What's New in StreamHub v4.8.474 (Android + Windows PC) 🚀

- ☁️ **Cloudflare Worker Voucher Token Refresh & Ban-Safe Audit Cleanup (`cloudflare/worker.js`)**:
  - Extended `GET /api/pair/session-check` to validate and refresh expired `SH-*` voucher `syncToken`s against active D1/KV voucher records so long-running Windows voucher sessions do not falsely revoke after the 90-day token TTL (`SYNC_TOKEN_TTL_MS`).
  - Updated `DELETE /api/admin/audit/device/:id` to preserve `revoked_pc:` KV ban markers and evict stale `DEVICE_AUDIT_WRITE_MAP` throttle entries (leaving unbanning exclusively to `/api/admin/audit/unban`).
- 📱 **Android Foreground Revocation Parity, Clock Guard & Audit Safety (`android/app/`)**:
  - Added throttled foreground ban/expiry re-verification (`AccessGateManager.checkSessionOnForeground`, 120s cooldown) wired into `ProcessLifecycleOwner.onStart` (`StreamHubApplication.kt`), plus `KEY_LAST_SEEN_UTC_MS` anti-clock-rollback protection and voucher expiry/remaining-day updates.
  - Updated `DeviceAuditDialog.kt` to hide **Remove** on actively banned cards so bans cannot be orphaned in KV, replaced ad-hoc cache deletion scope in `StreamCacheManager.kt` with a supervised `cacheScope`, added title matching to `ACTION_WATCH` broadcasts in `HomeScreen.kt`, and pruned superseded broadcast notifications in `NotificationInboxManager.kt`.
- 🖥️ **Windows PC Dynamic Version Telemetry, Quota Relief & Broadcast Parity (`windows/app/`)**:
  - Passed `AppUpdateService.GetCurrentVersion()` directly into `CloudflareCatalogClient` and `PairingAndSyncClient` inside `AppServices.cs` (fixing the hardcoded `4.8.458` Device Audit bug) and aligned version fallbacks across `AppUpdateService.cs`, `AboutPage.xaml.cs`, `StreamHub.Windows.csproj`, and `StreamHub.iss`.
  - Wired rotated `syncToken` persistence inside `AccessGateService.VerifyActiveSessionAsync`, relaxed `MainWindow` session health polling (`15s` timer / `90s` idle / `30s` focus regain), replaced `ContinueWith`/`t.Result` in `DownloadsPage.xaml.cs` with `RefreshDriveStatsAsync`, and brought `HomePage.xaml.cs` & `NotificationInboxService.cs` broadcast badges, title lookup, and cleared/superseded cleanup into parity with Android.