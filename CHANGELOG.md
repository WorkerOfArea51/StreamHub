# StreamHub Official Changelog & Release History 🚀

All notable architectural milestones, performance optimizations, and visual updates for the **StreamHub (Android & Windows PC)** ecosystem are documented in this file.

---

### What's New in StreamHub v4.8.470 (Android + Windows PC) 🚀

- 🛡️ **Device & VIP Audit v2 Enrichment & Global Ban Enforcement (`cloudflare/worker.js`, `DeviceAuditManager.kt`, `DeviceAuditDialog.kt`, `CloudSyncManager.kt`, `CloudflareCatalogClient.cs`, `PairingAndSyncClient.cs`)**:
  - Enriched `device_audit` with `device_name`, `app_version`, profile `holderName` (`user_sync`), and `voucherNote`/`expiresAt` (`vouchers`), plus `DELETE /api/admin/audit/device/:deviceId` for removing stale entries.
  - Added KV-cached (`cacheTtl: 60`) `isIpBanned` and `isDeviceRevoked` enforcement on `/api/catalog` and streaming/proxy routes.
  - Upgraded `DeviceAuditDialog.kt` with clickable 3×2 summary filter tiles, `- | input | + | Save` VIP device limit stepper, live search, copyable full Device ID & IP, confirmation dialogs for **Ban Device** / **Ban IP**, and M3E card polish across `AdminToolsTab.kt` / `AdminToolsDialog.kt`.
- 🎨 **Windows DetailsPage & Minimize Stability Fixes (`DetailsPage.xaml`, `DetailsPage.xaml.cs`, `DetailsModels.cs`, `MainWindow.xaml.cs`, `HeroCarouselControl.xaml.cs`)**:
  - Switched Franchise relation badges to a wrapping `ItemsControl` + `ItemsWrapGrid` so multi-tag labels never truncate, and fixed **More Like This** card padding & `LineHeight` so release years never clip.
  - Paused/guarded `MainWindow`, `HeroCarouselControl`, and `DetailsPage` timers and focus/bounds handlers while minimized to prevent idle background auto-close.

---

### What's New in StreamHub v4.8.469 (Android + Windows PC) 🚀

- 🛠️ **R8/ProGuard Fix for Device & VIP Audit (`DeviceAuditManager.kt`, `proguard-rules.pro`)**:
  - Annotated `AuditDeviceEntry`, `AuditBannedIpEntry`, `AuditSummary`, and `DeviceAuditSnapshot` with `@Keep` + `@SerializedName` and added ProGuard keep rules so Gson deserializes `/api/admin/audit/devices` cleanly in minified Release APKs.

---

### What's New in StreamHub v4.8.468 (Android + Windows PC) 🚀

- ✨ **Device & VIP Audit UI Polish (`DeviceAuditDialog.kt`, `DeviceAuditManager.kt`)**:
  - Replaced `IconButton` controls with `CompactCircleAction` `Surface` buttons to eliminate 48dp touch-box overlap, upgraded the summary strip to a 3×2 grid, added direct numeric `BasicTextField` input (`0`–`500`) for Permanent VIP Limit, and added a `!parsed.ok` guard in `DeviceAuditManager`.

---

### What's New in StreamHub v4.8.467 (Android + Windows PC) 🚀

- 🛡️ **Cloudflare D1 Device & VIP Audit + Dynamic Ban/Unban (`cloudflare/worker.js`, `DeviceAuditManager.kt`, `DeviceAuditDialog.kt`, `AdminToolsTab.kt`, `AdminToolsDialog.kt`, `AdminEditorState.kt`)**:
  - Added `device_audit`, `banned_ips`, and `vip_max_devices` (`system_meta`) in D1 with 10-minute isolate-throttled tracking across `/api/auth/owner`, `/api/auth/unlock`, `/api/vouchers/redeem`, `/api/pair/approve`, and `/api/sync/*`.
  - Added Admin APIs (`/api/admin/audit/devices`, `/api/admin/audit/vip-limit`, `/api/admin/audit/ban`, `/api/admin/audit/unban`) and the **Device & VIP Audit** dialog in Android Studio Tools.

---

### What's New in StreamHub v4.8.466 (Android + Windows PC) 🚀

- 🎨 **Windows Franchise Timeline & More Like This Parity (`DetailsPage.xaml`, `DetailsPage.xaml.cs`, `DetailsModels.cs`)**:
  - Rebuilt Windows **Franchise Universe Timeline** cards as `288px` horizontal split cards matching Android's `DetailsFranchiseSection`: `96×142` poster with corner order badge, completion checkmark, center gold play indicator on `CURRENT`, progress bar, full untruncated color-coded relation pills, and `FranchiseService.GetSeasonCardSubtitle` metadata.
  - Updated Windows **More Like This** recommendation cards (`BindRecommendations` + XAML template) to strip `tmdb_rec_`/`anilist_rec_`/`mal_rec_` prefixes when matching catalog items, remove `"DISCOVER"` / `"Catalog Discovery"` clutter, and render clean bottom-left rating pills.