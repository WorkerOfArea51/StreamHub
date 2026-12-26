# StreamHub Official Changelog & Release History 🚀

All notable architectural milestones, performance optimizations, and visual updates for the **StreamHub (Android & Windows PC)** ecosystem are documented in this file.

---

### What's New in StreamHub v4.8.481 (Android + Windows PC) 🚀

- **Cloudflare Edge (`cloudflare/worker.js`)**:
  - Replaced all 14 remaining raw `request.json()` calls with streaming `readJsonWithLimit()` (`getReader()` cancel on overflow); raised `POST /api/pair/approve` cap to `MAX_SYNC_BYTES + 16_384` (`144 KB`) returning `413` on overflow.
  - Used in-memory `isRateLimited("stream_proxy", ...)` for playback chunks (zero D1 write burn); added global D1 rate limits for `catalog_get` (`120/min/IP`) and `sync` (`60/min/IP`).
  - Added dirty-flag re-run loop `_shardRebuildDirty` + `allowEmpty` flag in `rebuildAndSaveKVShards` (`DELETE /api/catalog/item/:id` passes `allowEmpty=true`).
  - Added escalating D1 failed-login lockout (`15` fails / `15m` → `429 AUTH_LOCKED_TRY_LATER`, type-checked inputs, cleared on successful Owner/VIP login), `180d` refresh grace cap, `5`-attempt `pair:code` collision retry, `60s` `approvedSession` TTL, stripped proxy response headers (`server`, `x-powered-by`, `via`, `location`), removed unauthenticated `device_audit` write branch, set `Cache-Control: private, max-age=60` on both `/api/search/trending` branches, and added `/api/sync/` PUT payload validation + timestamp clamping.
- **Android (`CloudSyncManager.kt`, `SettingsBackupManager.kt`, `DownloadManager.kt`, `HttpRangeResumeEngine.kt`, `StreamCacheManager.kt`, `AndroidManifest.xml`, `PlayerHolder.kt`, `StreamPlayerViewModel.kt`, `PlayerScreen.kt`)**:
  - Added `metaLock`-guarded `batchRestoreDepth` refcount checked in both `scheduleDebouncedPush()` and `pushSnapshotLocked()`, moved `initialPullCompleted = true` after `applyIncomingDto(dto)`, and added account-tier switch guard (`last_account_prefix_v1`).
  - Stream-capped backup reads at `5 MB`, computed honest preview counts from parsed arrays, and committed batch restore push only when `restoreSucceeded == true`.
  - Added completed-item guard in `pauseDownload()`, awaited `cancelJob` before file deletion, added `.validator` `If-Range` sidecar with overshoot rejection and post-promotion cleanup, and clamped `"Unlimited"` cache to `25%` free space (`1–20 GB`).
  - Restored `currentTrackSelector` + `mediaSourceFactory` across background player adoption, improved SAF subtitle MIME detection, registered `streamhub://player` host, and extracted `AmbientCinemaGlow`.
- **Windows (`ProfileAndSyncService.cs`, `StorageAndPrefsService.cs`, `WindowsVaultStorage.cs`, `DownloadManagerService.cs`, `PlayerPage.xaml.cs`, `MiniPlayerWindow.xaml.cs`, `App.xaml.cs`)**:
  - Added `_mutationSeq` dirty-flag race fix, refcounted `_applyRemoteDepth`, `_lockEpoch` guard + monotonic `Math.Max` meta merge, `5 MB` backup limit, and disallowed arbitrary local/UNC paths from remote/backup profiles.
  - Added `.corrupt.bak` preservation for vault/prefs, validated/clamped imported backup prefs (rejecting `DownloadTtlDays == 1`/invalid → `30`), and redacted tokens/codes/query strings in `last_error.log`.
  - Added `.validator` `If-Range` resume sidecar in `DownloadManagerService.cs`.
  - Coalesced telemetry updates via `Interlocked.Exchange` with `TryEnqueue` false-reset, added `-=` guards before `+=` in `PlayerPage`, and added sleep timer, 10s progress save, and Gamepad bindings to `MiniPlayerWindow`.
- **CI (`.github/workflows/release.yml`)**:
  - Added optional `ANDROID_CERT_SHA256` signing-cert verification after `apksigner verify` and removed `|| true` from `gh release create`/`edit`.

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