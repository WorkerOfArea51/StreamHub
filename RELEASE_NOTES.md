# StreamHub Release Notes 🎬✨

Welcome to the official release notes for **StreamHub** — the high-performance **Android & Windows PC** media streaming ecosystem.

---

### What's New in StreamHub v4.8.481 (Android + Windows PC) 🚀

- 💾 **Safer Backups, Sync & Account Switching (Android + Windows)**:
  - Restoring a backup on Android or Windows now blocks **all** background sync pushes (including periodic polls) until the entire restore succeeds — never pushing half-restored snapshots. Failed restores no longer push partial data.
  - Switching between account tiers (`Owner` / `VIP` / `Voucher`) no longer auto-pushes the previous account's local library into the new account, and backup imports enforce a streaming `5 MB` cap with honest preview counts and bounds validation (`DownloadTtlDays`, cache limits, and safe paths).
  - Windows sync fixes the dirty-flag push race, commits sync metadata monotonically only after applies succeed, and backs up corrupt vault/prefs files to `.corrupt.bak` while redacting secrets in crash logs.
- 📥 **More Reliable Downloads (Android + Windows)**:
  - Both platforms now send `If-Range` validators on HTTP Range resume so server-side file changes cleanly restart instead of splicing corrupt hybrids.
  - Android guards completed downloads from being renamed to `.part` on pause, waits for cancellation flush before delete, rejects overshoot files, and clamps `"Unlimited"` stream cache to `25%` of free disk (`1–20 GB`).
- 🎬 **Smoother Playback & Mini-Player Upgrades (Android + Windows)**:
  - Android keeps audio/subtitle track selection and external audio working after background player adoption, improves SAF `content://` subtitle MIME detection, adds `streamhub://player` deep-link support, and isolates ambient glow recomposition so the player screen stays smooth.
  - Windows coalesces rapid `libmpv` telemetry updates (eliminating UI-queue jank), guards against double event subscriptions, and adds sleep timer, 10s progress saving, and Gamepad controls to Mini-Player.
- 🛡️ **Cloudflare Edge & Release Hardening**:
  - Streaming body-size caps across all JSON endpoints (with `144 KB` limit on QR pairing approval), in-memory stream rate limiting (zero D1 write burn during playback), global D1 limits for catalog/sync, escalating failed-login lockout (cleared on valid login), single-flight dirty-loop shard rebuilds, audit-poisoning removal, and optional `ANDROID_CERT_SHA256` signing pin in `release.yml`.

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