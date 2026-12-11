# StreamHub Official Changelog & Release History 🚀

All notable architectural milestones, performance optimizations, and visual updates for the **StreamHub (Android & Windows PC)** ecosystem are documented in this file.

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