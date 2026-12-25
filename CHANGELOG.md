# StreamHub Official Changelog & Release History 🚀

All notable architectural milestones, performance optimizations, and visual updates for the **StreamHub (Android & Windows PC)** ecosystem are documented in this file.

---

### What's New in StreamHub v4.8.480 (Android + Windows PC) 🚀

- 💾 **Sync Restore Gate, Item-Level Union Merge & Rolling D1 Backups (`CloudSyncManager.kt`, `ProfileScreen.kt`, `cloudflare/worker.js`, `cloudflare/schema.sql`)**:
  - Added `initialPullCompleted` restore gate and `SyncState` (`IDLE`, `RESTORING`, `SYNCED`, `NEEDS_REAUTH`, `ERROR`); Profile displays a non-intrusive status banner with a 1-tap **Refresh** action that preserves local data.
  - Replaced category-level LWW overwrite in `PUT /api/sync/:syncId` with item-level union merge for `myListIds` and `watchHistory` (merging `completedEpisodeIndices` + monotonic max `userStats`) and stored the newest 5 pre-overwrite snapshots per `sync_id` in `user_sync_backups`.
- 🚫 **Fail-Fast `401`/`403` Playback Handling & Longer WakeLock (`StreamPlayerViewModel.kt`, `PlayerTrackAndErrorHelpers.kt`, `StreamMediaService.kt`)**:
  - `loadErrorHandlingPolicy` now returns `C.TIME_UNSET` on HTTP `401`/`403` with a clear non-retryable re-auth message; extended playback WakeLock timeout to 3 hours.
- 🛡️ **Redirect Allowlist, Resume Validation, Worker & CI Hardening (`HighThroughputHttpClient.cs`, `DownloadManagerService.cs`, `cloudflare/worker.js`, `worker.test.mjs`, `StreamHub.iss`, `ci.yml`, `release.yml`)**:
  - Restricted Windows redirect header forwarding to an explicit safe allowlist, blocked `https → http` downgrades, and refused auto-converting non-GET/HEAD writes across redirects.
  - Verified `ContentRange.From == existingBytes` and length consistency on Windows HTTP `206` download resumes before appending.
  - Unified `/api/tmdb/*` onto `verifyAnySessionAuth()`, added 60s-cached active-voucher re-validation, gated `/api/search/trending`, `/api/search/track` (with `readJsonWithLimit` + 90-day pruning), and `/api/broadcasts/latest` with D1 rate limits, and changed unknown Worker routes to return `404`.
  - Synced `MyNumericVersion` in `StreamHub.iss` (and verified it in `ci.yml`); added top-level `permissions: contents: read`, safe `env:`-bound `INPUT_TAG` regex validation, and tag ↔ Gradle version check in `release.yml`.

---

### What's New in StreamHub v4.8.479 (Android + Windows PC) 🚀

- 🔐 **Per-Hop Windows Redirect Stripping, Mandatory Device Binding & Refresh TTL Cap (`HighThroughputHttpClient.cs`, `cloudflare/worker.js`)**:
  - Disabled `SocketsHttpHandler.AllowAutoRedirect` in `HighThroughputHttpClient.cs` and handled up to 8 redirects manually inside `BackendAuthHandler`, re-applying exact-host HTTPS policy per hop and stripping `Authorization`, `X-Sync-Token`, and `X-Device-Id` on every non-auth redirect target.
  - Updated `verifyAnySessionAuth()` in `cloudflare/worker.js` to require `X-Device-Id === claims.did` whenever a token is bound to a device (closing omit-header bypass).
  - Capped refreshed voucher sync tokens (`refreshedSyncToken`) at `vObj.expiresAt` so refreshed tokens can never outlive voucher expiry.

---

### What's New in StreamHub v4.8.478 (Android + Windows PC) 🚀

- 🔐 **Exact-Host Auth Matching & Cross-Host Redirect Header Stripping (`StreamBackendConfig.kt`, `SharedHttpClient.kt`, `BackendConfig.cs`, `HighThroughputHttpClient.cs`)**:
  - Added `isAuthHost` / `IsAuthHost` performing strict exact-host matching against `DEFAULT_STREAMING_HOST` over `https://` (eliminating substring `contains("workers.dev")` token-leak risk).
  - Switched Android `SharedHttpClient` (`baseClient`, `streamingClient`, `downloadClient`, `edgeClient`) to `.addNetworkInterceptor(...)` and explicitly stripped `Authorization`, `X-Sync-Token`, and `X-Device-Id` on any non-exact host hop; mirrored the same strict host check + header strip in Windows `BackendAuthHandler`.
- 🛡️ **Voucher Expiry Capping, Device Binding & Cleanup (`cloudflare/worker.js`, `worker.test.mjs`, `NotificationAlertManager.kt`, `build.gradle.kts`)**:
  - Enforced strict `X-Device-Id` match against bound `claims.did` inside `verifyAnySessionAuth()` (`403 DEVICE_MISMATCH`), capped voucher sync token `exp` at `voucher.expiresAt` across redeem/check/pair-approve flows, and gated `GET /api/catalog/manifest` and `GET /api/catalog/version` (`private, no-store` when locked) with smoke tests.
  - Added 7-day TTL auto-expiry to `trusted_broadcast_link` and removed the unused `localProps` / `secret()` helper from `android/app/build.gradle.kts`.

---

### What's New in StreamHub v4.8.477 (Android + Windows PC) 🚀

- 🔐 **Authenticated Catalog & Stream Enforcement (`cloudflare/worker.js`, `SharedHttpClient.kt`, `HighThroughputHttpClient.cs`, `AppServices.cs`)**:
  - Added `verifyAnySessionAuth()` and strict-by-default `REQUIRE_AUTH_FOR_MEDIA` gate (env override `"false"` for emergency rollback) protecting `GET /api/catalog` (`private, no-store` when locked) and `/dl/*`, `/stream/*`, `/api/batch/*`, `/api/file/*`, `/api/movies`.
  - Wired `backendAuthInterceptor` across Android `SharedHttpClient` (`baseClient`, `streamingClient`, `downloadClient`, `edgeClient` — covering ExoPlayer, `SmartMatroskaExtractor` tail-Cues probes, `StreamPreloadManager`, downloads, and catalog reads) and `BackendAuthHandler` across Windows `HighThroughputHttpClient` (strictly scoped to StreamHub backend hosts).
- 🛡️ **Fail-Closed Windows Updater, Dead TMDB Removal & Edge Hardening**:
  - Hardened `AppUpdateService.cs` (`VerifyInstallerSha256Async`) to fail closed on missing/failed/invalid `SHA256SUMS.txt` and download into a fresh randomized `%TEMP%` subdirectory with sanitized tag names.
  - Removed all leftover `TMDB_API_KEY` / `GeneratedSecrets` / `STREAMHUB_TMDB_API_KEY` wiring from `.github/workflows/release.yml`, `build.gradle.kts`, `Secrets.kt`, `TmdbClient.kt`, `MetadataFetchManager.kt`, `StreamHub.Windows.csproj`, and `DetailsMetadataService.cs`.
  - Upgraded `voucher_check`, `pair_create`, `pair_resolve`, `pair_approve`, `pair_poll`, and `search_track` to D1 `isRateLimitedGlobal(...)`; dropped spoofable `X-Forwarded-For` fallback in `getClientIp()`; added `POST /api/admin/auth/revoke-token` writer for `revoked_jti:`; expanded `worker.test.mjs`.
  - Gated Android `broadcast_action_type = "LINK"` in `MainActivity.kt` + `NotificationAlertManager.kt` on unlocked session, `https://` scheme, and trusted URL match.

---

### What's New in StreamHub v4.8.476 (Android + Windows PC) 🚀

- 🔒 **Authenticated Edge TMDB Metadata Proxy (`cloudflare/worker.js`, `TmdbClient.kt`, `MetadataFetchManager.kt`, `BackendConfig.cs`, `DetailsMetadataService.cs`, `AppServices.cs`)**:
  - Added read-only `GET /api/tmdb/*` proxy with strict path allowlist (`search/*`, `genre/*/list`, `movie|tv/{id}`, credits/videos/recommendations/similar, `tv/{id}/season/{s}`, `find/tt{id}`), `admin`/`sync` token auth, session + `jti` revocation checks, D1 global rate limiting (`60/min/IP`), `3600s` edge cache, and `503` fail-closed behavior.
  - Wired Android and Windows clients to send `Authorization`, `X-Sync-Token`, and `X-Device-Id` to the proxy first, removed embedded-key early-return guards so releases build with zero embedded TMDB key, and kept a 5-minute direct fallback if an older Worker is unmounted/unconfigured.
- 🛡️ **Edge Security, Schema & Privacy Hardening (`cloudflare/worker.js`, `cloudflare/schema.sql`, `cloudflare/wrangler.toml.example`, `cloudflare/worker.test.mjs`)**:
  - Kept `ADMIN_TOKEN_TTL_MS` at 30 days while adding `jti` UUIDs and `revoked_jti:` KV revocation checks inside `requireAdminAuth()`.
  - Added global D1-backed `isRateLimitedGlobal(...)` using `auth_rate_limits` (with opportunistic background cleanup via `ctx.waitUntil(...)`) on `/api/auth/owner`, `/api/auth/unlock`, `/api/vouchers/redeem`, and `/api/tmdb/*`.
  - Added 90-day privacy redaction of `last_ip` and `user_agent` for inactive non-banned `device_audit` rows, synced `schema.sql` with production tables, added sanitized `wrangler.toml.example`, and added 6 zero-dependency `node:test` smoke/security tests.
- 🚦 **Release Safety, CI & Docs (`.github/workflows/release.yml`, `.github/workflows/ci.yml`, `README.md`, `proguard-rules.pro`, `network_security_config.xml`)**:
  - Hardened `release.yml` with Android SDK 35, `GH_TOKEN` + SHA-256 digest check + optional `LIBMPV_PIN_TAG`/`LIBMPV_PIN_SHA256` pinning for `libmpv-2.dll`, and post-publish pruning keeping the newest 5 releases without deleting tags.
  - Added `ci.yml` for version sync, Android compile/unit tests, Windows x64 compile check, and Worker syntax/tests; updated `README.md`, removed stale Firebase comments, and purged historical `app/release-key.jks` from git history while keeping local signing key intact.

---

### What's New in StreamHub v4.8.475 (Android + Windows PC) 🚀

- 📱 **Android Player Gestures, Focus Performance, Subtitles & Cutout UI (`android/app/`)**:
  - Added top status-bar/cutout exclusion (`maxOf(inset + 24.dp, 64.dp portrait / 48.dp landscape)`), RTL-safe left/right `systemGestures` edge exclusion, vertical dead zone (`maxOf(touchSlop, 18.dp)`), and OS-cancel / focus-loss revert handling across `PlayerGesturesHandler.kt` and `MpvSeekbar.kt` (`changedToUpIgnoreConsumed()`).
  - Wired `LocalWindowInfo.current.isWindowFocused` into `StreamPlayerViewModel.setWindowFocused(...)`, pausing Ambient `rememberInfiniteTransition`, wavy seekbar `withFrameMillis`, and 200ms `_playbackProgress` UI ticks while unfocused, and scoped progress collection into dedicated composable hosts in `PlayerScreen.kt`.
  - Moved `DedicatedSubtitleView` to the outer full-screen `Box` in `PlayerScreen.kt`, fixed `scaleByWindow` fractional sizing and center anchor handling in `PlayerSubtitlesEngine.kt`, aligned the yellow swatch (`0xFFFFE066L`) and live preview alignment in `MpvSubtitleSheets.kt`, added horizontal cutout padding to player bars/OSDs/unlock slider, switched seekbar timers to `widthIn(min = 62.dp)`, and added accessibility labels in `PlayerBottomBarControls.kt`.
- 🖥️ **Windows PC Subtitles, TLS & Updater Hardening (`windows/app/`, `.github/workflows/release.yml`)**:
  - Re-enabled `tls-verify=yes` in `MpvPlayerEngine.cs` (all HTTP/HTTPS streams route via `LocalStreamCacheServer` loopback proxy) and added `sub-use-margins=yes`, `sub-align-y=bottom`, and `sub-ass-override` (`"force"` / `"scale"`).
  - Added persisted `SubtitleForceCleanStyle` (with backwards-compatible optional `bool? forceCleanStyle = null` in `StorageAndPrefsService.cs`), wired `PlayerSessionController.cs`, and added **Override Styled Subs (ASS)** + **↺ Reset Defaults** pills in `SubtitlesSheetBuilder.cs`.
  - Hardened `AppUpdateService.cs` with official GitHub HTTPS host verification (initial + final redirect) and `SHA256SUMS.txt` verification via `CryptographicOperations.FixedTimeEquals`; updated `.github/workflows/release.yml` to generate and upload `SHA256SUMS.txt`.
- ☁️ **Cloudflare Worker Security Headers (`cloudflare/worker.js`)**:
  - Added `Referrer-Policy: no-referrer` and `Strict-Transport-Security: max-age=31536000; includeSubDomains` to `jsonRes(...)` headers and bumped `/`-health version to `4.8.475`.