# StreamHub Release Notes 🎬✨

Welcome to the official release notes for **StreamHub** — the high-performance **Android & Windows PC** media streaming ecosystem.

---

### What's New in StreamHub v4.8.480 (Android + Windows PC) 🚀

- 💾 **Data-Safe Cloud Sync & Rollback Protection (Android + Edge)**:
  - Fresh installs and cleared-data logins now **wait for the first cloud pull to finish** before pushing anything — eliminating the race where a single early action could overwrite your old cloud history.
  - Cloudflare Worker now **union-merges** `My List` and `Watch History` item-by-item (keeping completed episodes and max watch hours) and automatically saves the **last 5 backup snapshots** per account in D1.
  - Added a clean **Cloud Sync Paused / Restoring…** banner on Profile with a 1-tap **Refresh** button (keeps all local watch history, hours, My List, downloads & settings intact!).
- 🚫 **No More Silent `BUFFERING 0s` on Expired Logins (Android)**:
  - Playback now immediately stops retrying HTTP `401`/`403` and shows a clear message asking you to refresh your access code.
- 🛡️ **Windows Redirect, Download Resume, WakeLock & Edge Hardening**:
  - Windows redirects now copy only safe headers (never leaking `X-Voucher-Code` / `X-Device-Name`), block `https → http` downgrades, and never convert non-GET writes to `GET`.
  - Windows download resume now verifies `Content-Range` start offset and total size before appending bytes.
  - Android playback WakeLock extended to 3 hours for long movies; Worker unified TMDB auth, added cached voucher re-validation, gated trending/broadcast routes, added rate limits & JSON body cap on search tracking, and returns `404` on unknown paths.
  - Synced `MyNumericVersion` in the Windows installer and hardened `release.yml` with top-level permissions, safe `tag_name` validation, and tag ↔ Gradle version enforcement.

---

### What's New in StreamHub v4.8.479 (Android + Windows PC) 🚀

- 🔐 **Final Security-Sprint Polish (Windows + Edge)**:
  - Windows HTTP client now follows redirects manually per hop so `Authorization`, `X-Sync-Token`, and `X-Device-Id` are strictly stripped before any cross-host redirect.
  - Media auth now requires `X-Device-Id` to match bound device tokens (closing the omit-header bypass).
  - Refreshed voucher sync tokens now stay capped at the voucher's real expiry date.

---

### What's New in StreamHub v4.8.478 (Android + Windows PC) 🚀

- 🔐 **Stricter Token Safety & Device Binding (Android + Windows + Edge)**:
  - Auth headers are now sent **only** over `https://` to your exact Cloudflare Worker hostname (no substring matching like `*.workers.dev`), and Android network interceptors explicitly strip `Authorization`, `X-Sync-Token`, and `X-Device-Id` on any redirect to another host.
  - Voucher login tokens now expire when the voucher itself expires (no longer outliving 30-day vouchers for 90 days), media auth checks enforce strict `X-Device-Id` matching, and `/api/catalog/manifest` + `/api/catalog/version` now require auth as well.
  - Trusted broadcast notification links now auto-expire after 7 days, and dead Gradle secret-loading code was removed.

---

### What's New in StreamHub v4.8.477 (Android + Windows PC) 🚀

- 🔐 **Full Backend Auth Lock (Catalog + Streams + Preloading + Downloads)**:
  - Android and Windows now automatically send your signed session token and device identity on **every** StreamHub backend request (catalog, streaming, MKV seek-index probes, preloading, and downloads — never sent to external hosts like YouTube, TMDB, or AniList).
  - *Required update:* Once the updated Cloudflare Worker deploys, older app versions (`v4.8.476` and earlier) will be blocked from loading the catalog or streaming until updated to `v4.8.477`.
- 🛡️ **Stronger Security Across Android, Windows & Edge**:
  - Windows auto-updater now **fails closed** — if `SHA256SUMS.txt` is missing, unreachable, or mismatched, the installer is deleted and blocked from running, and downloads use a fresh random temp folder.
  - Completely removed leftover `TMDB_API_KEY` build wiring across Android, Windows, and GitHub Actions (TMDB runs 100% through the authenticated Edge proxy).
  - Upgraded voucher-check, device pairing, and search tracking to global D1 rate limits, removed spoofable `X-Forwarded-For` IP fallback, added an admin-only token revocation endpoint (`revoked_jti:`), and locked down Android broadcast `LINK` intents to unlocked sessions with verified `https://` notification URLs.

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