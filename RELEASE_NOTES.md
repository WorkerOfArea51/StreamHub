# StreamHub Release Notes 🎬✨

Welcome to the official release notes for **StreamHub** — the high-performance **Android & Windows PC** media streaming ecosystem.

---

### What's New in StreamHub v4.8.475 (Android + Windows PC) 🚀

- 🖐️ **Cleaner Notification Shade Swipes & Smoother Playback (Android)**:
  - Pulling down the status bar or notification shade in portrait or fullscreen landscape no longer lowers volume, brightness, or subtitle height — accidental drags interrupted by the OS are cancelled and reverted automatically.
  - Notification shade animations now feel noticeably smoother during video playback by pausing non-essential ambient glow, wavy seekbar, and high-frequency UI updates while the shade is open.
- 💬 **Centered Subtitles & Live Customization Across Aspect Ratios (Android + PC)**:
  - Android subtitles now stay centered across the full device screen across every aspect ratio (`FIT`, `FILL`, `4:3`, `21:9`, etc.), respect window-relative scaling, match the selected yellow color swatch, and preview Left/Center/Right alignment live.
  - Windows PC now adds an **Override Styled Subs (ASS)** toggle and a **↺ Reset Defaults** button with consistent full-window margins so anime subtitles follow your custom style when enabled.
- 🛡️ **Landscape Cutout Polish & Security Hardening (Android + PC + Edge)**:
  - Added horizontal camera-cutout padding across Android player bars/OSDs, RTL-safe Back-gesture edge exclusion, cancel-safe seekbar scrubbing, and larger timer width for big font settings.
  - Hardened Windows updates with official GitHub HTTPS host checks and `SHA256SUMS.txt` checksum verification, re-enabled strict `libmpv` TLS verification behind the local proxy, and added `HSTS` + `Referrer-Policy` headers on Cloudflare Worker.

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