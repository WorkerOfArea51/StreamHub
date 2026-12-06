# StreamHub Release Notes 🎬✨

Welcome to the official release notes for **StreamHub** — the high-performance **Android & Windows PC** media streaming ecosystem.

---

### What's New in StreamHub v4.8.466 (Android + Windows PC) 🚀

- 🎨 **1:1 Android-Matched Windows Franchise Timeline & More Like This UI**:
  - Redesigned the Windows **Franchise Universe Timeline** into horizontal split cards (`96×142` poster + full untruncated color-coded relation pills like `CURRENT`, `SEQUEL`, `PREQUEL`, `OVA`, plus gold highlight on the active entry, completion checkmarks, and progress bars).
  - Cleaned up Windows **More Like This** recommendation cards to remove noisy `"DISCOVER"` / `"Catalog Discovery"` labels, match Android's catalog resolver, and display clean bottom-left rating pills.

---

### What's New in StreamHub v4.8.465 (Android + Windows PC) 🚀

- 📥 **Reliable Android Background Downloads (`DownloadForegroundService`)**:
  - Added a dedicated `dataSync` Foreground Service with CPU + Wi-Fi wake locks so offline downloads continue smoothly in the background when switching apps (e.g., Messenger) or locking your screen without OS DNS/network cutoffs (`Unable to resolve host`).

---

### What's New in StreamHub v4.8.464 (Android + Windows PC) 🚀

- 👤 **1:1 Custom Profile Picture Sync Across Android & Windows PC**:
  - Custom gallery profile pictures picked on Android or Windows PC now automatically sync 1:1 across devices (`160×160` JPEG `data:image/jpeg;base64,...`).
- 🔔 **Instant Notifications, Fast PC Sync & Clean Desktop UI**:
  - Fixed Android admin broadcasts so sent announcements appear immediately in the in-app **Notification Bell** inbox & badge as well as the Home banner and status bar.
  - Sped up Windows PC broadcast/notification polling to **5s** (and catalog ETag checks to **15s**) while keeping **3s** cross-device profile/history sync and cutting Cloudflare KV reads via `cacheTtl: 60` + 30s session checks.
  - Removed the stuck floating **`F11`** tooltip popup on Windows desktop.
- 🎬 **Android Hero Carousel & Home Tab Polish**:
  - Fixed the 2-show Hero Carousel wrap-around so the upcoming next-show pill renders smoothly without a black gap, while keeping 1-show spotlights centered and static.
  - Eliminated the 1-frame jump/flicker when switching Home category tabs (`All` / `Anime` / `Movies` / `Series`) while preserving vertical scroll position when returning from other screens.