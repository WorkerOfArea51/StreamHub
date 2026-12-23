# StreamHub Release Notes 🎬✨

Welcome to the official release notes for **StreamHub** — the high-performance **Android & Windows PC** media streaming ecosystem.

---

### What's New in StreamHub v4.8.476 (Android + Windows PC) 🚀

- 🔒 **Zero-Key TMDB Metadata Proxy (Android + Windows PC + Edge)**:
  - Cast photos, trailers, genre info, and recommendations now route securely through your authenticated Cloudflare Worker proxy (`/api/tmdb/*`) with edge caching — no TMDB API key is bundled in the APK or Windows installer anymore.
- 🛡️ **Stronger Security & Privacy Protections (Cloudflare Edge)**:
  - Added global D1-backed rate limiting on login, voucher redemption, and metadata requests (with automatic expired-row cleanup).
  - Added per-token revocation (`jti`) support while keeping Owner login sessions at 30 days, plus automatic 90-day IP/user-agent redaction for inactive non-banned devices.
- 🚦 **Safer Releases & Automated CI Checks**:
  - Release builds now publish **before** pruning old releases (keeping your last 5 releases intact as rollback backup without deleting tags), verify `libmpv-2.dll` checksums (with optional version pinning), and build against Android SDK 35.
  - Added automated PR/push CI checks verifying version consistency, Android builds/tests, Windows x64 compilation, and Cloudflare Worker smoke/security tests.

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