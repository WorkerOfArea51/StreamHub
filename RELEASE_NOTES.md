# StreamHub Release Notes 🎬✨

Welcome to the official release notes for **StreamHub** — the high-performance **Android & Windows PC** media streaming ecosystem.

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

---

### What's New in StreamHub v4.8.457 🚀

- 📸 **Pristine Video Screenshot Camera (Zero UI Controls, Pure Video)**:
  - Completely overhauled the in-player screenshot camera to capture clean, pure video frames directly from the hardware decoder surface.
  - Eliminated the black/blank screenshot issue and removed all UI controls, buttons, and seekbars from saved photos.
  - Added a tactile haptic pulse and a 150ms camera shutter flash animation on capture.
  - Snapshots now immediately appear in your phone's Gallery / Photos app under `StreamHub_Screenshots`.
- 🎯 **Standalone Camera Button**:
  - Replaced the cluttered expanding capsule (`<<`, `📷`, `>>`, `✕`) with a sleek, standalone camera button in the player bottom bar. One tap instantly captures your snapshot.

---

### What's New in StreamHub v4.8.456 🚀

- 🎮 **Brand New Cyber Capsule Buffering Display**:
  - Upgraded the buffering indicator to a sleek glassmorphic capsule anchored at the top of the screen, leaving the center of your video completely clear and unobstructed.
  - Features a smooth radar spinner, live buffer runway indicator, and real-time streaming speed.
- ⏱️ **Restored Video Scrubbing Preview**:
  - Horizontal swipe scrubbing now displays a dedicated center preview card with frame thumbnail, target time, and quick jump delta (e.g. `[+00:15]`).

---

### What's New in StreamHub v4.8.455 🚀

- 🖐️ **Silky Smooth Screen Gestures for Brightness & Volume**:
  - Screen swipe gestures now stay in 100% real-time sync with hardware buttons and settings.
  - Eliminated initial jumps when starting a swipe — dragging now glides effortlessly from where the buttons left off.
  - Indicator sliders remain comfortably visible while your finger is on the screen and only fade out after you release.
  - Smoothed volume step transitions for perfectly natural sound level control.

---

### What's New in StreamHub v4.8.454 🚀

- 🎮 **Video Player HUD & Content Warning Restored**:
  - Restored Player Status HUD in screen corners (live clock, battery gauge, and remaining countdown).
  - Restored Content Advisory banner on playback start.
  - Restored network reconnecting countdown HUD and auto-dismissing resume prompts.
- 🎬 **Episode Runtime Badges & Watched Toggle Restored**:
  - Episode thumbnails now display their duration runtime badge and watch progress badge.
  - Long-pressing any episode card marks it as Watched / Unwatched.

---

### What's New in StreamHub v4.8.453 🚀

- 🎮 **Instant Player Controls Dismissal**:
  - Tapping anywhere on open video screen space now instantly dismisses the player controls and overlay, restoring seamless 1-tap show / 1-tap hide parity without waiting for the auto-hide timer.
  - Restored cinematic background dimming behind controls for clearer button readability.

---

### What's New in StreamHub v4.8.452 🚀

- ☁️ **High-Performance Hybrid Cloud Database**:
  - Upgraded cloud infrastructure to a blazing-fast hybrid SQLite database and global edge caching system.
  - Enjoy instant catalog loading with near-zero latency worldwide and enhanced data reliability.
- 🏛️ **Modular Architecture & Enhanced Performance**:
  - **Fluid App Navigation**: The entire interface has been re-architected with lightweight, feature-isolated modular packages, delivering faster screen transitions, lower memory usage, and zero lag.
  - **Instant Screen Loading**: Optimized screen startup times across Home, Player, Details, and Downloads with streamlined lifecycle management.

- 💎 **System Stability & Polishing**:
  - Enhanced background memory cleanup and battery efficiency during continuous video streaming.

---

### What's New in StreamHub v4.8.451 🚀

- ⚡ **Instant Video Resume & Zero-Delay Playback**:
  - **No More False Loading Wheels**: When you back out of a movie or episode and return to continue watching, playback now resumes instantly without flashing an unnecessary loading spinner when your video is already buffered.
  - **Faster Seeking & Scrubbing**: Jumping forward, rewinding, or resuming saved watch positions is now faster and smoother with zero frozen frames.

- ✨ **Design & Performance Refinements**:
  - Polished touch responsiveness, smoother transitions, and overall system stability improvements.