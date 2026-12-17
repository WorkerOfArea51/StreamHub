# StreamHub Release Notes 🎬✨

Welcome to the official release notes for **StreamHub** — the high-performance **Android & Windows PC** media streaming ecosystem.

---

### What's New in StreamHub v4.8.474 (Android + Windows PC) 🚀

- 🖥️ **Accurate Windows PC Version Tracking & Smooth Session Refresh**:
  - Fixed Windows PC showing `v4.8.458` in **Device & VIP Audit** — desktop builds now automatically send their live release version across all API & pairing requests.
  - Active 30-day Windows voucher users seamlessly refresh expired sync tokens without false session lockouts, while idle foreground polling is throttled (`90s`) to save Cloudflare quota.
- 🛡️ **Stronger Security Parity & Ban Protection (Android + Edge)**:
  - Android now re-checks bans and expirations when returning to the foreground (`120s` cooldown) and guards offline vouchers against clock-rollback tampering.
  - Removing a stale entry in **Device & VIP Audit** no longer lifts active device bans, and banned cards require **Unban** first before **Remove**.
- 📢 **Broadcast & Notification Cleanup Polish (Android + PC)**:
  - Clicking **Watch Now** on announcements now matches show titles as well as media IDs on both platforms.
  - Windows announcements now display clean tone badges (*New Release*, *Urgent Notice*, *Announcement*), open linked shows directly from Notifications, and auto-clear retired or superseded alerts just like Android.

---

### What's New in StreamHub v4.8.473 (Android + Windows PC) 🚀

- 🔔 **Reliable Notification Taps & Auto-Expiring Alerts (Android + PC)**:
  - Tapping a New Episode, Franchise, or Broadcast notification on Android now jumps directly to that show or link instead of only opening the Home screen.
  - Expired announcements now automatically disappear from both the **Bell icon badge** and the **Notifications** screen on Android and Windows right when they expire or get retired.
- 🎨 **Broadcast Studio & Storage UI Polish (Android)**:
  - Fixed clipped text on the **Broadcast Studio** tone selector buttons (*Content*, *Notice*, *Urgent*) and gave Quick Templates clean breathing room.
  - Polished the **Storage & Cache** screen so **`Inspect Cached Streams ›`** sits cleanly on its own pill below Video Stream Buffer instead of crowding the row.
  - Added 1-tap filtering on **`SH-...`** voucher pills in **Device & VIP Audit**, plus real phone model & app version tracking for 30-day voucher users.
- 🖥️ **Windows PC Phone-Matched Update UI & Smooth Upgrades**:
  - Upgraded the PC update popup to match the Android Material 3 dark card with formatted release notes and live inline download progress.
  - Fixed the Windows installer prompt (*"The following applications are using files..."*) so updates close the app cleanly, install smoothly, and relaunch automatically.
- 🔄 **Smarter Sync & Stability**:
  - Android now catches new episodes and fixed stream links within 5 minutes even when the total show count stays the same, and Phone ↔ PC cloud sync merges timestamps safely so older sessions never overwrite newer watch progress.

---

### What's New in StreamHub v4.8.472 (Android + Windows PC) 🚀

- 🛡️ **Live VIP Audit Tracking & Stale Device Cleanup**:
  - Active VIP, Voucher, and Owner devices now update in **Device & VIP Audit** automatically whenever users open the app, including device model and app version.
  - Added a **Remove** button on old/stale `OWNER` device entries (such as after flashing a custom ROM or resetting a phone) while keeping your active device protected.