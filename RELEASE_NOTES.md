# StreamHub Release Notes 🎬✨

Welcome to the official release notes for **StreamHub** — the high-performance **Android & Windows PC** media streaming ecosystem.

---

### What's New in StreamHub v4.8.471 (Android + Windows PC) 🚀

- 🛡️ **Reliability, Sync & Security Upgrade (Android + PC + Cloudflare)**:
  - Permanent Owner & VIP accounts now renew seamlessly past 90 days instead of getting locked out, with tighter ban/revocation checks and instant catalog version updates.
  - Fixed Android ↔ Windows Watch History episode syncing (stopping Episode 1 / Episode 2 mismatches), oversized profile sync failures, and broken cached profile pictures.
- 🎬 **Android Playback, Downloads & Controls**:
  - Added working **External Audio** track support, smoother audio/subtitle sync delays, fewer background download drops/stalls, and rock-solid player gestures, seekbar scrubbing, trailer fullscreen switching, QR scanner cleanup, and offline notification links.
- 🖥️ **Windows PC App Stability & Polish**:
  - Eliminated shutdown freezes and dialog close crashes, fixed minimized window/fullscreen/Always-on-Top restoration, kept mini-player controls synced, eliminated stuck hover cards, and made switching back to Downloads, Profile, Storage, and Home tabs refresh reliably.

---

### What's New in StreamHub v4.8.470 (Android + Windows PC) 🚀

- 🛡️ **Upgraded Device & VIP Audit + Global Ban Enforcement**:
  - Audit cards now display real device model/PC names, app versions, profile names, voucher holder notes, and expiry dates, with one-tap full Device ID / IP copy, confirmation dialogs for **Ban Device** / **Ban IP**, and stale-device removal.
  - Banned devices and IPs are now blocked across catalog and streaming proxy routes in addition to auth/sync.
  - Added clickable 3×2 summary filter tiles and a cleaner `- | number | + | Save` Permanent VIP Device Limit control.
- 🎨 **Windows Details Screen & Taskbar Minimize Fix**:
  - Fixed truncated Franchise relation tags (e.g. `SPECIAL`) and clipped release-year digits in **More Like This** on Windows.
  - Fixed an issue where minimizing the Windows app to the taskbar and leaving it idle could cause the app to close unexpectedly.

---

### What's New in StreamHub v4.8.469 (Android + Windows PC) 🚀

- 🛠️ **Device & VIP Audit Release Build Fix**:
  - Added `@Keep`, `@SerializedName`, and ProGuard/R8 keep rules for the Device & VIP Audit DTOs (`DeviceAuditSnapshot`, `AuditSummary`, `AuditDeviceEntry`, `AuditBannedIpEntry`) so Release APKs parse the live Cloudflare Worker response properly.

---

### What's New in StreamHub v4.8.468 (Android + Windows PC) 🚀

- ✨ **Upgraded Device & VIP Audit UI**:
  - Replaced overlapping header and stepper buttons with clean non-overlapping circular controls and a 3×2 summary grid (`Active 15m`, `VIP Users`, `Vouchers`, `Phones`, `PCs`, `Banned`).
  - Added direct numeric keyboard input (`0` / `∞` to `500`) alongside `-` / `+` for setting the Permanent VIP Device Limit.
  - Added a clear Worker deployment check if `/api/admin/audit/devices` is not yet live.

---

### What's New in StreamHub v4.8.467 (Android + Windows PC) 🚀

- 🛡️ **D1 Device & VIP Audit, Optional VIP Limit & Dynamic Ban/Unban**:
  - Added a new **Device & VIP Audit** suite in Android **Studio Tools** powered by Cloudflare D1 (`device_audit` & `banned_ips` with 10-minute throttled tracking and 0 KV writes).
  - Track active users, Android phones vs Windows PCs, and **Permanent VIP** vs **30-day Voucher** usage in real time.
  - Added an optional **Permanent VIP Device Limit** (`∞` unlimited or `1–500` devices) and one-tap **Kick / Ban Device**, **Ban IP**, and **Unban** controls.

---

### What's New in StreamHub v4.8.466 (Android + Windows PC) 🚀

- 🎨 **1:1 Android-Matched Windows Franchise Timeline & More Like This UI**:
  - Redesigned the Windows **Franchise Universe Timeline** into horizontal split cards (`96×142` poster + full untruncated color-coded relation pills like `CURRENT`, `SEQUEL`, `PREQUEL`, `OVA`, plus gold highlight on the active entry, completion checkmarks, and progress bars).
  - Cleaned up Windows **More Like This** recommendation cards to remove noisy `"DISCOVER"` / `"Catalog Discovery"` labels, match Android's catalog resolver, and display clean bottom-left rating pills.