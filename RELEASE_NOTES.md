# StreamHub Release Notes 🎬✨

Welcome to the official release notes for **StreamHub** — the high-performance **Android & Windows PC** media streaming ecosystem.

---

### What's New in StreamHub v4.8.462 (Android + Windows PC) 🚀

- ✨ **Reliable Creator Studio Publishing & Hero Auto-Trim**:
  - Fixed newly added shows briefly disappearing right after publishing when a background catalog sync runs concurrently.
  - Switched overflow Featured Hero cleanup to a single atomic batch update, reliably unmarking 6th+ oldest featured titles without overloading Cloudflare Worker limits.

---

### What's New in StreamHub v4.8.461 (Android + Windows PC) 🚀

- 🔄 **Reliable Windows Auto-Update Fallback**:
  - Added a rate-limit-free GitHub Web Redirect fallback to the Windows desktop updater (`AppUpdateService`), ensuring in-app update prompts and **About → Check for Updates** still work even when `api.github.com` returns `403` rate-limit errors.

---

### What's New in StreamHub v4.8.460 (Android + Windows PC) 🚀

- 🖱️ **PC Mouse Click & Continue Watching Fixes**:
  - Restored 100% responsive mouse clicks across top nav buttons, shelf Next/Prev arrows, and Hero Carousel controls while keeping `F11` and `Esc` shortcuts reliable via native keyboard accelerators.
  - Fixed in-progress / rewatched movies (e.g. `KILL`) so they appear in PC **Continue Watching** immediately when returning from Details/Player instead of waiting for a later cloud sync.
- 👤 **1:1 Cross-Platform My Profile, Avatars & Taste Profile Sync**:
  - Synced illustrated profile avatars (including Preset `0` and clearing old local image paths when switching to presets) plus shared **Watch Time**, **Daily Streak**, and **Taste Profile (`Movies % / Anime % / Series %`)** across Android and Windows.
  - Streamlined Windows Profile Hub by removing the redundant **Cloud sync & session** row (keeping **Devices**).
- ✨ **Auto-Trim Overflow Featured Heroes**:
  - Saving any show in a category (`Anime`, `Movies`, `Series`) now automatically keeps only the 5 newest featured heroes and unmarks any 6th+ oldest overflow titles in Cloudflare.

---

### What's New in StreamHub v4.8.459 (Android + Windows PC) 🚀

- 🖥️ **Steam-Style PC Splash & Smooth Login**:
  - Added a sleek dark Steam-style Splash Screen on Windows launch and after QR / Access Code login so the app never flashes the login gate or jumps while syncing.
- 🔄 **Faster Cross-Platform Sync & Instant Continue Watching**:
  - Clicking Play on Windows immediately saves and pushes your progress, and Home refreshes Continue Watching right away on return. Foreground sync across Phone and PC now runs every 3 seconds.
- 📱 **Unified Devices & Sign-Out Across Phone & PC**:
  - Added the Telegram-style **Devices** screen to Windows Profile Hub (`Profile → Devices`). Signing out from PC now removes the active session from Cloudflare and frees the PC slot immediately.
- 🎬 **PC Player Polish & Faster Startup**:
  - Fixed fullscreen bottom controls so the bar sits flush at the bottom edge of the screen, kept keyboard shortcuts (`Esc`, `F11`) responsive in windowed mode and after mouse fullscreen exit, eliminated the initial video stage startup glitch, and tuned `libmpv` + prewarm for faster startup without premature Origin Server failovers.
- ✨ **Featured Hero Carousel & Update Checker Parity**:
  - Fixed the Hero Carousel so only explicitly featured shows appear (up to 5 per category, auto-demoting the 6th oldest), and added Windows in-app update prompts (`StreamHub-Setup-x64.exe`) + moved Android's manual update check into **About StreamHub**.

---

### What's New in StreamHub v4.8.458 (Android + Windows PC) 🚀

- 🖥️ **Official StreamHub Windows PC Installer (`StreamHub-Setup-x64.exe`)**:
  - **Native WinUI 3 + Direct3D11 `libmpv` Engine**: Hardware-accelerated 120fps desktop playback (`vo=gpu-next`, `hwdec=auto-safe`), native `libass` anime subtitle styling, 200% audio boost, instant audio/subtitle switching, and borderless fullscreen with PotPlayer-style bottom bar auto-hide.
  - **Desktop Immersion**: Windows SMTC hardware media keys, Xbox/DualSense gamepad navigation, keyboard shortcuts (`Space`, `F`, `Esc`, arrow seek, frame-step), detachable Mini-Player window, and DPAPI-encrypted local credential vault.
  - **Dual-Slot Phone + PC VIP Vouchers**: One 30-day VIP access code now unlocks both 1 Android phone and 1 Windows PC simultaneously with synced Watch History & My List.
- 📥 **Cross-Platform Downloads, Navigation & Playback Polish**:
  - **Android & Windows Download Reliability**: Eliminated UI flicker during active downloads, fixed Cancel/Pause semantics, added disk-space pre-checks and stale `.part` cleanup, and hardened crash/stall recovery.
  - **Scroll State & Navigation Safety**: Returning from Details to Home preserves your exact scroll position; rapid multi-tap navigation guards prevent duplicate screens and back-stack crashes.
  - **Cloudflare Edge D1 Auto-Migration**: Automatic schema check on `/api/vouchers*` ensures seamless voucher creation and dual-slot Phone + PC redemption.