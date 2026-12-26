/**
 * StreamHub Cloudflare Edge Worker (100% Free Tier)
 * Hybrid D1 Relational SQLite (5 GB) + Auto-Sharded KV Edge Cache (1 GB)
 *
 * Responsibilities:
 * 1. High-Throughput Video Streaming Proxy (/dl/*, /stream/*):
 *    Preserves HTTP Range headers, passes through upstream chunks, adds CORS headers.
 * 2. Auto-Sharded Category Edge Cache (/api/catalog):
 *    Shards by category (catalog_animes_1, catalog_movies_1, catalog_series_1)
 *    Enforces an 80% capacity ceiling (20 MB) per shard with 5 MB safety runway.
 *    Auto-rolls over to _2, _3, etc. without truncating any show.
 *    Serves in parallel with ETag & 304 Not Modified support (0 D1 reads for regular users).
 * 3. Master Relational SQLite Storage in D1 (shows, vouchers, broadcasts, system_meta):
 *    Full ACID relational persistence with 5 GB free capacity.
 * 4. VIP Vouchers & Device Hardware Binding (/api/vouchers):
 *    Indexed SQL lookup + instant edge caching.
 * 5. Global Announcements (/api/broadcasts):
 *    Self-expiring push alerts.
 */

// Upstream VPS host for video file streaming
const UPSTREAM_STREAMING_HOST = "midnighthawk.serv00.net";

// 80% of 25 MiB KV limit = 20 MiB safe threshold (5 MiB runway to prevent truncation)
const MAX_SHARD_BYTES = 20 * 1024 * 1024;
const MAX_REFRESH_GRACE_MS = 180 * 24 * 60 * 60 * 1000;
const ADMIN_TOKEN_TTL_MS = 30 * 24 * 60 * 60 * 1000;
const SYNC_TOKEN_TTL_MS = 90 * 24 * 60 * 60 * 1000;
const TEXT_ENCODER = new TextEncoder();
const RATE_LIMIT_MAP = new Map();
const VOUCHER_VALID_CACHE = new Map();

async function readJsonWithLimit(request, maxBytes = 65_536) {
  const cl = Number(request.headers.get("Content-Length") || 0);
  if (cl > maxBytes) {
    throw Object.assign(new Error("PAYLOAD_TOO_LARGE"), { status: 413 });
  }
  if (!request.body) return {};
  const reader = request.body.getReader();
  const chunks = [];
  let total = 0;
  try {
    while (true) {
      const { done, value } = await reader.read();
      if (done) break;
      total += value.byteLength;
      if (total > maxBytes) {
        try { await reader.cancel(); } catch (_) {}
        throw Object.assign(new Error("PAYLOAD_TOO_LARGE"), { status: 413 });
      }
      chunks.push(value);
    }
  } finally {
    try { reader.releaseLock(); } catch (_) {}
  }
  if (total === 0) return {};
  const merged = new Uint8Array(total);
  let offset = 0;
  for (const c of chunks) {
    merged.set(c, offset);
    offset += c.byteLength;
  }
  const text = new TextDecoder().decode(merged);
  return text.trim() ? JSON.parse(text) : {};
}
let _voucherSchemaEnsured = false;
let _syncSchemaEnsured = false;
let _searchSchemaEnsured = false;

async function ensureVoucherDualSlotSchema(db) {
  if (!db || _voucherSchemaEnsured) return;
  try {
    const { results } = await db.prepare("PRAGMA table_info(vouchers)").all();
    const cols = new Set((results || []).map((r) => String(r.name || "").toLowerCase()));
    if (!cols.has("bound_pc_device_id")) {
      await db.prepare("ALTER TABLE vouchers ADD COLUMN bound_pc_device_id TEXT DEFAULT ''").run();
    }
    if (!cols.has("pc_device_model")) {
      await db.prepare("ALTER TABLE vouchers ADD COLUMN pc_device_model TEXT DEFAULT ''").run();
    }
    await db.prepare("CREATE INDEX IF NOT EXISTS idx_vouchers_pc_device ON vouchers(bound_pc_device_id)").run();
    _voucherSchemaEnsured = true;
  } catch (e) {
    console.warn("[StreamHub Worker] ensureVoucherDualSlotSchema warning:", e);
  }
}

function sanitizeError(err) {
  console.error("[StreamHub Worker]", err);
  return "Internal server error";
}

function getClientIp(request) {
  return (request.headers.get("CF-Connecting-IP") || "unknown").split(",")[0].trim();
}

const DEVICE_AUDIT_WRITE_MAP = new Map();
let AUDIT_SCHEMA_READY = false;

function detectDevicePlatform(request, explicitPlatform = "") {
  const hint = (explicitPlatform || request.headers.get("X-Platform") || "").trim().toUpperCase();
  if (hint === "ANDROID" || hint === "WINDOWS") return hint;
  const ua = (request.headers.get("User-Agent") || "").toLowerCase();
  if (ua.includes("android") || ua.includes("dalvik") || ua.includes("okhttp")) return "ANDROID";
  if (ua.includes("windows") || ua.includes("winui") || ua.includes("dotnet")) return "WINDOWS";
  return "UNKNOWN";
}

function isRateLimited(bucket, ip, maxRequests, windowMs) {
  const now = Date.now();
  if (RATE_LIMIT_MAP.size > 5000) {
    for (const [k, v] of RATE_LIMIT_MAP) {
      if (now >= v.resetAt) RATE_LIMIT_MAP.delete(k);
    }
    if (RATE_LIMIT_MAP.size > 5000) {
      let overflow = RATE_LIMIT_MAP.size - 4500;
      for (const k of RATE_LIMIT_MAP.keys()) {
        if (overflow <= 0) break;
        RATE_LIMIT_MAP.delete(k);
        overflow -= 1;
      }
    }
  }
  const key = `${bucket}:${ip}`;
  const entry = RATE_LIMIT_MAP.get(key);
  if (!entry || now >= entry.resetAt) {
    RATE_LIMIT_MAP.set(key, { count: 1, resetAt: now + windowMs });
    return false;
  }
  entry.count += 1;
  return entry.count > maxRequests;
}

function safeJsonParse(raw, fallback = null) {
  if (!raw || typeof raw !== "string") return fallback;
  try {
    return JSON.parse(raw);
  } catch (_) {
    return fallback;
  }
}

function toBase64Url(bytes) {
  let binary = "";
  const arr = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
  for (let i = 0; i < arr.length; i++) binary += String.fromCharCode(arr[i]);
  return btoa(binary).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

function fromBase64UrlToString(str) {
  const padded = str.replace(/-/g, "+").replace(/_/g, "/") + "===".slice((str.length + 3) % 4);
  const binary = atob(padded);
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
  return new TextDecoder().decode(bytes);
}

async function sha256HexGlobal(str) {
  const buf = await crypto.subtle.digest("SHA-256", TEXT_ENCODER.encode(str));
  return Array.from(new Uint8Array(buf)).map((b) => b.toString(16).padStart(2, "0")).join("");
}

async function timingSafeEqualStr(a, b) {
  if (typeof a !== "string" || typeof b !== "string") return false;
  const hashA = new Uint8Array(await crypto.subtle.digest("SHA-256", TEXT_ENCODER.encode(a)));
  const hashB = new Uint8Array(await crypto.subtle.digest("SHA-256", TEXT_ENCODER.encode(b)));
  let diff = a.length ^ b.length;
  for (let i = 0; i < 32; i++) diff |= hashA[i] ^ hashB[i];
  return diff === 0;
}

async function verifyPbkdf2Hash(input, encodedHash) {
  const parts = encodedHash.split("$");
  if (parts.length !== 4 || parts[0] !== "pbkdf2_sha256") return false;
  const iterations = parseInt(parts[1], 10);
  const saltHex = parts[2];
  const expectedHex = parts[3].toLowerCase();
  if (!iterations || iterations < 10000 || !saltHex || !expectedHex) return false;
  const saltBytes = new Uint8Array(saltHex.match(/.{1,2}/g).map((h) => parseInt(h, 16)));
  const keyMaterial = await crypto.subtle.importKey("raw", TEXT_ENCODER.encode(input), "PBKDF2", false, ["deriveBits"]);
  const bits = await crypto.subtle.deriveBits(
    { name: "PBKDF2", salt: saltBytes, iterations, hash: "SHA-256" },
    keyMaterial,
    256
  );
  const actualHex = Array.from(new Uint8Array(bits)).map((b) => b.toString(16).padStart(2, "0")).join("");
  return timingSafeEqualStr(actualHex, expectedHex);
}

async function verifyConfiguredSecret(input, { plain, sha256HexVal, pbkdf2Val }) {
  const configured = Boolean((pbkdf2Val && pbkdf2Val.trim()) || (sha256HexVal && sha256HexVal.trim()) || (plain && plain.trim()));
  if (!configured) return { configured: false, valid: false };
  const clean = (input || "").trim();
  if (!clean) return { configured: true, valid: false };
  if (pbkdf2Val && pbkdf2Val.trim()) {
    return { configured: true, valid: await verifyPbkdf2Hash(clean, pbkdf2Val.trim()) };
  }
  if (sha256HexVal && sha256HexVal.trim()) {
    const inputDigest = await sha256HexGlobal(clean);
    return { configured: true, valid: await timingSafeEqualStr(inputDigest, sha256HexVal.trim().toLowerCase()) };
  }
  return { configured: true, valid: await timingSafeEqualStr(clean, plain.trim()) };
}

async function hmacSignString(message, secret) {
  const key = await crypto.subtle.importKey(
    "raw",
    TEXT_ENCODER.encode(secret),
    { name: "HMAC", hash: "SHA-256" },
    false,
    ["sign"]
  );
  const sig = await crypto.subtle.sign("HMAC", key, TEXT_ENCODER.encode(message));
  return toBase64Url(new Uint8Array(sig));
}

async function issueSignedToken(payloadObj, secret) {
  const bodyB64 = toBase64Url(TEXT_ENCODER.encode(JSON.stringify(payloadObj)));
  const sigB64 = await hmacSignString(`sh1.${bodyB64}`, secret);
  return `sh1.${bodyB64}.${sigB64}`;
}

async function verifySignedToken(token, secret, expectedType) {
  const res = await verifySignedTokenAllowExpired(token, secret, expectedType);
  if (!res || res.expired) return null;
  return res.payload;
}

async function verifySignedTokenAllowExpired(token, secret, expectedType) {
  if (!token || !secret || typeof token !== "string") return null;
  const parts = token.trim().split(".");
  if (parts.length !== 3 || parts[0] !== "sh1") return null;
  const expectedSig = await hmacSignString(`sh1.${parts[1]}`, secret);
  if (!(await timingSafeEqualStr(parts[2], expectedSig))) return null;
  const payload = safeJsonParse(fromBase64UrlToString(parts[1]), null);
  if (!payload || payload.typ !== expectedType) return null;
  const expired = typeof payload.exp !== "number" || Date.now() >= payload.exp;
  return { payload, expired };
}

function getBearerToken(request) {
  const auth = request.headers.get("Authorization") || "";
  if (auth.toLowerCase().startsWith("bearer ")) return auth.slice(7).trim();
  return "";
}

function escapeSqlLike(str) {
  return str.replace(/\\/g, "\\\\").replace(/%/g, "\\%").replace(/_/g, "\\_");
}

/**
 * Shards an array of media items by category with an 80% (20 MB) ceiling per shard.
 * Never truncates or fragments any individual show.
 */
function shardCatalogItems(items) {
  const buckets = {
    animes: [],
    movies: [],
    series: [],
  };

  for (const item of items) {
    const cat = (item.category || item.type || "").toLowerCase();
    if (cat.includes("anime")) {
      buckets.animes.push(item);
    } else if (cat.includes("movie") || item.isMovie) {
      buckets.movies.push(item);
    } else {
      buckets.series.push(item);
    }
  }

  const shards = {}; // shardKey -> JSON string
  const shardKeys = [];
  const shardStats = [];

  for (const [catName, catItems] of Object.entries(buckets)) {
    let shardIndex = 1;
    let currentItems = [];
    let currentBytes = 25; // Base wrapper bytes {"items":[]}

    for (const show of catItems) {
      const showJson = JSON.stringify(show);
      const showBytes = new TextEncoder().encode(showJson).length + 1; // + comma

      if (currentItems.length > 0 && (currentBytes + showBytes) > MAX_SHARD_BYTES) {
        // 80% ceiling reached — cleanly seal current shard and roll over to next index
        const shardKey = `catalog_${catName}_${shardIndex}`;
        shards[shardKey] = JSON.stringify({ items: currentItems });
        shardKeys.push(shardKey);
        shardStats.push({
          key: shardKey,
          category: catName,
          count: currentItems.length,
          sizeBytes: currentBytes,
          fillPercent: ((currentBytes / MAX_SHARD_BYTES) * 100).toFixed(1) + "%",
        });

        shardIndex++;
        currentItems = [show];
        currentBytes = 25 + showBytes;
      } else {
        currentItems.push(show);
        currentBytes += showBytes;
      }
    }

    if (currentItems.length > 0) {
      const shardKey = `catalog_${catName}_${shardIndex}`;
      shards[shardKey] = JSON.stringify({ items: currentItems });
      shardKeys.push(shardKey);
      shardStats.push({
        key: shardKey,
        category: catName,
        count: currentItems.length,
        sizeBytes: currentBytes,
        fillPercent: ((currentBytes / MAX_SHARD_BYTES) * 100).toFixed(1) + "%",
      });
    }
  }

  return { shards, shardKeys, shardStats };
}

/**
 * Rebuilds all KV category shards from D1 SQLite and updates catalog_manifest.
 */
let _activeShardRebuildPromise = null;
let _shardRebuildDirty = false;
let _shardRebuildAllowEmpty = false;

async function rebuildAndSaveKVShards(env, now = Date.now(), allowEmpty = false) {
  if (allowEmpty) _shardRebuildAllowEmpty = true;
  if (_activeShardRebuildPromise) {
    _shardRebuildDirty = true;
    return _activeShardRebuildPromise;
  }
  _activeShardRebuildPromise = (async () => {
    let lastResult = null;
    do {
      _shardRebuildDirty = false;
      const runAllowEmpty = _shardRebuildAllowEmpty;
      _shardRebuildAllowEmpty = false;
      lastResult = await rebuildAndSaveKVShardsCore(env, Date.now(), runAllowEmpty);
    } while (_shardRebuildDirty);
    return lastResult;
  })().finally(() => {
    _activeShardRebuildPromise = null;
    _shardRebuildDirty = false;
    _shardRebuildAllowEmpty = false;
  });
  return _activeShardRebuildPromise;
}

async function rebuildAndSaveKVShardsCore(env, now = Date.now(), allowEmpty = false) {
  if (!env.DB) return { ok: false, error: "No DB bound" };

  const { results } = await env.DB.prepare(
    "SELECT data_json FROM shows ORDER BY updated_at DESC"
  ).all();
  const allItems = (results || []).map((r) => safeJsonParse(r.data_json, null)).filter(Boolean);

  if (!env.CATALOG_KV) {
    return { ok: true, total: allItems.length, shards: [] };
  }

  // Get previous manifest to protect against accidental empty-DB shard wipe and clean up obsolete shards
  const prevManifest = await env.CATALOG_KV.get("catalog_manifest", "json");
  if (!allowEmpty && allItems.length === 0 && prevManifest && Number(prevManifest.totalShows || 0) > 0) {
    return { ok: false, error: "Refusing to wipe non-empty catalog shards with 0 D1 rows" };
  }
  const prevShards = (prevManifest && prevManifest.shards) ? prevManifest.shards : [];

  const { shards, shardKeys, shardStats } = shardCatalogItems(allItems);

  // 1. Write new/updated shards to KV in parallel
  const putPromises = Object.entries(shards).map(([key, jsonStr]) =>
    env.CATALOG_KV.put(key, jsonStr)
  );
  await Promise.all(putPromises);

  // 2. Delete obsolete shards if any
  const obsoleteShards = prevShards.filter((k) => !shardKeys.includes(k));
  if (obsoleteShards.length > 0) {
    await Promise.all(obsoleteShards.map((k) => env.CATALOG_KV.delete(k)));
  }

  // 3. Save catalog_manifest
  const manifest = {
    shards: shardKeys,
    totalShows: allItems.length,
    version: `${now}`,
    updatedAt: now,
    stats: shardStats,
  };
  await env.CATALOG_KV.put("catalog_manifest", JSON.stringify(manifest));

  // 4. Save catalog_version
  const versionPayload = {
    version: `${now}`,
    count: allItems.length,
    updatedAt: now,
  };
  await env.CATALOG_KV.put("catalog_version", JSON.stringify(versionPayload));

  // 5. Delete old legacy monolithic catalog_full if it exists
  try {
    await env.CATALOG_KV.delete("catalog_full");
  } catch (_) {}

  return { ok: true, total: allItems.length, items: allItems, manifest };
}

export default {
  async fetch(request, env, ctx) {
    const url = new URL(request.url);
    const { pathname } = url;

    const isPublicReadOrStream =
      (request.method === "GET" || request.method === "HEAD" || request.method === "OPTIONS") &&
      (pathname === "/api/catalog" ||
        pathname === "/api/catalog/version" ||
        pathname === "/api/broadcasts/latest" ||
        pathname === "/api/search/trending" ||
        pathname.startsWith("/dl/") ||
        pathname.startsWith("/stream/") ||
        pathname.startsWith("/api/batch/") ||
        pathname.startsWith("/api/file/") ||
        pathname.startsWith("/api/movies"));

    const allowedWebOrigin = env.ALLOWED_WEB_ORIGIN || "";
    const corsHeaders = {
      "Access-Control-Allow-Methods": "GET, HEAD, POST, PUT, DELETE, OPTIONS",
      "Access-Control-Allow-Headers": "Content-Type, Range, Authorization, User-Agent, X-Device-Id, X-Sync-Token, X-Voucher-Code, X-Device-Name, X-App-Version, X-Platform",
      "Access-Control-Expose-Headers": "Content-Range, Content-Length, Accept-Ranges, ETag",
      ...(isPublicReadOrStream
        ? { "Access-Control-Allow-Origin": "*" }
        : allowedWebOrigin
          ? { "Access-Control-Allow-Origin": allowedWebOrigin, Vary: "Origin" }
          : {}),
    };

    const jsonRes = (obj, status = 200, extraHeaders = {}) =>
      new Response(JSON.stringify(obj), {
        status,
        headers: {
          ...corsHeaders,
          "Content-Type": "application/json",
          "X-Content-Type-Options": "nosniff",
          "Referrer-Policy": "no-referrer",
          "Strict-Transport-Security": "max-age=31536000; includeSubDomains",
          ...extraHeaders,
        },
      });

    const isValidDeviceId = (id) => typeof id === "string" && /^[a-zA-Z0-9_-]{16,128}$/.test(id);

    async function ensureAuditSchema() {
      if (!env.DB || AUDIT_SCHEMA_READY) return;
      try {
        await env.DB.prepare(
          "CREATE TABLE IF NOT EXISTS device_audit (device_id TEXT PRIMARY KEY, platform TEXT NOT NULL, account_type TEXT NOT NULL, account_ref TEXT NOT NULL, last_ip TEXT NOT NULL DEFAULT '', user_agent TEXT NOT NULL DEFAULT '', device_name TEXT NOT NULL DEFAULT '', app_version TEXT NOT NULL DEFAULT '', first_seen INTEGER NOT NULL, last_seen INTEGER NOT NULL, is_banned INTEGER NOT NULL DEFAULT 0)"
        ).run();
        try { await env.DB.prepare("ALTER TABLE device_audit ADD COLUMN device_name TEXT NOT NULL DEFAULT ''").run(); } catch (_) {}
        try { await env.DB.prepare("ALTER TABLE device_audit ADD COLUMN app_version TEXT NOT NULL DEFAULT ''").run(); } catch (_) {}
        await env.DB.prepare(
          "CREATE TABLE IF NOT EXISTS banned_ips (ip TEXT PRIMARY KEY, reason TEXT NOT NULL DEFAULT '', banned_at INTEGER NOT NULL)"
        ).run();
        await env.DB.prepare(
          "CREATE TABLE IF NOT EXISTS system_meta (key TEXT PRIMARY KEY, value TEXT NOT NULL)"
        ).run();
        await env.DB.prepare(
          "CREATE TABLE IF NOT EXISTS auth_rate_limits (bucket_key TEXT PRIMARY KEY, count INTEGER NOT NULL, reset_at INTEGER NOT NULL)"
        ).run();
        AUDIT_SCHEMA_READY = true;
      } catch (e) {
        console.warn("[StreamHub Worker] ensureAuditSchema warning:", e);
      }
    }

    async function isIpBanned(ip, checkDbFallback = false) {
      if (!ip || ip === "unknown") return false;
      try {
        if (env.CATALOG_KV) {
          const kvHit = await env.CATALOG_KV.get("banned_ip:" + ip, { cacheTtl: 60 });
          if (kvHit) return true;
        }
        if ((checkDbFallback || !env.CATALOG_KV) && env.DB) {
          await ensureAuditSchema();
          const row = await env.DB.prepare("SELECT ip FROM banned_ips WHERE ip = ?").bind(ip).first();
          if (row) {
            if (env.CATALOG_KV) {
              try { await env.CATALOG_KV.put("banned_ip:" + ip, JSON.stringify({ bannedAt: Date.now() })); } catch (_) {}
            }
            return true;
          }
        }
      } catch (_) {}
      return false;
    }

    async function isSessionTokenRevoked(deviceId, tokenIat) {
      if (!deviceId || deviceId === "*" || !env.CATALOG_KV) return false;
      try {
        const raw = await env.CATALOG_KV.get("session_revoked_before:" + deviceId, { cacheTtl: 15 });
        if (!raw) return false;
        const cutoff = Number(raw);
        if (!Number.isFinite(cutoff) || cutoff <= 0) return false;
        return typeof tokenIat !== "number" || tokenIat <= cutoff;
      } catch (_) {
        return false;
      }
    }

    async function isDeviceRevoked(deviceId, checkDbFallback = false) {
      if (!deviceId || deviceId === "*") return false;
      try {
        if (env.CATALOG_KV) {
          const kvHit = await env.CATALOG_KV.get("revoked_pc:" + deviceId, { cacheTtl: 60 });
          if (kvHit) return true;
        }
        if ((checkDbFallback || !env.CATALOG_KV) && env.DB) {
          await ensureAuditSchema();
          const row = await env.DB.prepare("SELECT is_banned FROM device_audit WHERE device_id = ?").bind(deviceId).first();
          if (row && row.is_banned === 1) {
            if (env.CATALOG_KV) {
              try { await env.CATALOG_KV.put("revoked_pc:" + deviceId, "1"); } catch (_) {}
            }
            return true;
          }
        }
      } catch (_) {}
      return false;
    }

    async function getVipMaxDevices() {
      if (!env.DB) return 0;
      try {
        await ensureAuditSchema();
        const row = await env.DB.prepare("SELECT value FROM system_meta WHERE key = 'vip_max_devices'").first();
        const parsed = parseInt(row?.value ?? "0", 10);
        return Number.isFinite(parsed) && parsed > 0 ? parsed : 0;
      } catch (_) {
        return 0;
      }
    }

    async function checkVipDeviceCap(deviceId) {
      const maxDevices = await getVipMaxDevices();
      if (maxDevices <= 0 || !env.DB || !deviceId || deviceId === "*") return { allowed: true, maxDevices };
      try {
        await ensureAuditSchema();
        const existing = await env.DB.prepare(
          "SELECT device_id, is_banned FROM device_audit WHERE device_id = ? AND account_type = 'VIP'"
        ).bind(deviceId).first();
        if (existing) {
          return { allowed: existing.is_banned !== 1, maxDevices };
        }
        const countRow = await env.DB.prepare(
          "SELECT COUNT(*) AS cnt FROM device_audit WHERE account_type = 'VIP' AND is_banned = 0"
        ).first();
        const activeCount = Number(countRow?.cnt || 0);
        return { allowed: activeCount < maxDevices, maxDevices, activeCount };
      } catch (_) {
        return { allowed: true, maxDevices };
      }
    }

    async function recordDeviceAudit({ deviceId, platform, accountType, accountRef, deviceName = "", appVersion = "", force = false }) {
      if (!env.DB || !deviceId || deviceId === "*") return;
      const now = Date.now();
      const prevWrite = DEVICE_AUDIT_WRITE_MAP.get(deviceId) || 0;
      if (!force && now - prevWrite < 600_000) return; // 10-minute D1 write throttle
      if (DEVICE_AUDIT_WRITE_MAP.size > 5000) DEVICE_AUDIT_WRITE_MAP.clear();
      DEVICE_AUDIT_WRITE_MAP.set(deviceId, now);
      try {
        await ensureAuditSchema();
        const ip = getClientIp(request);
        const ua = (request.headers.get("User-Agent") || "").slice(0, 120);
        const dName = (deviceName || request.headers.get("X-Device-Name") || "").trim().slice(0, 80);
        const aVer = (appVersion || request.headers.get("X-App-Version") || "").trim().slice(0, 24);
        await env.DB.prepare(`
          INSERT INTO device_audit (device_id, platform, account_type, account_ref, last_ip, user_agent, device_name, app_version, first_seen, last_seen, is_banned)
          VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, 0)
          ON CONFLICT(device_id) DO UPDATE SET
            platform = CASE WHEN excluded.platform != 'UNKNOWN' THEN excluded.platform ELSE device_audit.platform END,
            account_type = CASE WHEN excluded.account_ref = 'vip_legacy' AND device_audit.account_type != '' THEN device_audit.account_type ELSE excluded.account_type END,
            account_ref = CASE WHEN excluded.account_ref = 'vip_legacy' AND device_audit.account_ref != '' THEN device_audit.account_ref ELSE excluded.account_ref END,
            last_ip = excluded.last_ip,
            user_agent = CASE WHEN excluded.user_agent != '' THEN excluded.user_agent ELSE device_audit.user_agent END,
            device_name = CASE WHEN excluded.device_name != '' THEN excluded.device_name ELSE device_audit.device_name END,
            app_version = CASE WHEN excluded.app_version != '' THEN excluded.app_version ELSE device_audit.app_version END,
            last_seen = excluded.last_seen
        `).bind(deviceId, platform || "UNKNOWN", accountType, accountRef || "", ip, ua, dName, aVer, now, now).run();
      } catch (e) {
        console.warn("[StreamHub Worker] recordDeviceAudit warning:", e);
      }
    }

    async function isRateLimitedGlobal(scope, ip, maxRequests, windowMs) {
      if (isRateLimited(scope, ip, maxRequests, windowMs)) return true;
      if (!env.DB || !ip || ip === "unknown") return false;
      try {
        await ensureAuditSchema();
        const now = Date.now();
        const key = `${scope}:${ip}`;
        const resetAt = now + windowMs;
        const row = await env.DB.prepare(`
          INSERT INTO auth_rate_limits (bucket_key, count, reset_at)
          VALUES (?, 1, ?)
          ON CONFLICT(bucket_key) DO UPDATE SET
            count = CASE WHEN auth_rate_limits.reset_at <= ? THEN 1 ELSE auth_rate_limits.count + 1 END,
            reset_at = CASE WHEN auth_rate_limits.reset_at <= ? THEN ? ELSE auth_rate_limits.reset_at END
          RETURNING count
        `).bind(key, resetAt, now, now, resetAt).first();
        if (Math.random() < 0.05 && ctx && typeof ctx.waitUntil === "function") {
          ctx.waitUntil(
            env.DB.prepare("DELETE FROM auth_rate_limits WHERE reset_at < ?").bind(now).run().catch(() => {})
          );
        }
        return Number(row?.count || 0) > maxRequests;
      } catch (_) {
        return false; // Fail open if D1 is briefly unavailable; isolate limiter still protects bursts.
      }
    }

    async function requireAdminAuth() {
      if (!env.AUTH_SIGNING_SECRET) {
        return { ok: false, response: jsonRes({ error: "Server authentication not configured" }, 503) };
      }
      const bearer = getBearerToken(request);
      const claims = await verifySignedToken(bearer, env.AUTH_SIGNING_SECRET, "admin");
      if (!claims) {
        return { ok: false, response: jsonRes({ error: "Unauthorized: Valid admin token required" }, 401) };
      }
      if (typeof claims.jti === "string" && claims.jti && env.CATALOG_KV) {
        try {
          if (await env.CATALOG_KV.get("revoked_jti:" + claims.jti, { cacheTtl: 15 })) {
            return { ok: false, response: jsonRes({ error: "SESSION_REVOKED" }, 403) };
          }
        } catch (_) {}
      }
      const reqDevId = (request.headers.get("X-Device-Id") || "").trim();
      const targetDev = (typeof claims.did === "string" && claims.did !== "*") ? claims.did : reqDevId;
      if (targetDev && (await isDeviceRevoked(targetDev, true) || await isSessionTokenRevoked(targetDev, claims.iat))) {
        return { ok: false, response: jsonRes({ error: "SESSION_REVOKED" }, 403) };
      }
      return { ok: true, claims };
    }

    // Strict by default: catalog & streaming routes require a valid signed session token.
    // Set env.REQUIRE_AUTH_FOR_MEDIA="false" in Cloudflare only as an emergency rollback toggle.
    const requireAuthForMedia = String(env.REQUIRE_AUTH_FOR_MEDIA || "true").toLowerCase() !== "false";

    async function verifyAnySessionAuth() {
      if (!env.AUTH_SIGNING_SECRET) {
        return { ok: false, status: 503, error: "SERVER_AUTH_NOT_CONFIGURED", isOwner: false };
      }
      const bearer = getBearerToken(request);
      const syncHdr = (request.headers.get("X-Sync-Token") || "").trim();
      const devHdr = (request.headers.get("X-Device-Id") || "").trim();
      const adminClaims = bearer ? await verifySignedToken(bearer, env.AUTH_SIGNING_SECRET, "admin") : null;
      const syncClaims = !adminClaims && syncHdr ? await verifySignedToken(syncHdr, env.AUTH_SIGNING_SECRET, "sync") : null;
      const claims = adminClaims || syncClaims;
      if (!claims) {
        return { ok: false, status: 401, error: "UNAUTHORIZED", isOwner: false };
      }
      if (typeof claims.did === "string" && claims.did !== "*" && devHdr !== claims.did) {
        return { ok: false, status: 403, error: "DEVICE_MISMATCH", isOwner: false };
      }
      const checkDev = (typeof claims.did === "string" && claims.did !== "*") ? claims.did : devHdr;
      if (checkDev && (await isDeviceRevoked(checkDev, true) || await isSessionTokenRevoked(checkDev, claims.iat))) {
        return { ok: false, status: 403, error: "SESSION_REVOKED", isOwner: false };
      }
      if (adminClaims && typeof adminClaims.jti === "string" && adminClaims.jti && env.CATALOG_KV) {
        try {
          if (await env.CATALOG_KV.get("revoked_jti:" + adminClaims.jti, { cacheTtl: 15 })) {
            return { ok: false, status: 403, error: "SESSION_REVOKED", isOwner: false };
          }
        } catch (_) {}
      }
      // Re-validate active voucher status (60s isolate cache keeps chunk streaming fast).
      if (syncClaims && typeof syncClaims.sid === "string" && syncClaims.sid.toUpperCase().startsWith("SH-")) {
        const sidUpper = syncClaims.sid.toUpperCase();
        const nowCheck = Date.now();
        const cacheKey = `${sidUpper}:${checkDev}`;
        const cached = VOUCHER_VALID_CACHE.get(cacheKey);
        if (!cached || nowCheck >= cached.exp) {
          let active = true;
          try {
            if (env.DB) {
              await ensureVoucherDualSlotSchema(env.DB);
              const vRow = await env.DB.prepare(
                "SELECT status, expires_at, bound_device_id, bound_pc_device_id FROM vouchers WHERE code = ?"
              ).bind(sidUpper).first();
              if (!vRow) {
                active = false;
              } else {
                const expMs = Number(vRow.expires_at || 0);
                const boundOk = !checkDev || vRow.bound_device_id === checkDev || vRow.bound_pc_device_id === checkDev;
                active = vRow.status === "ACTIVE" && (!expMs || nowCheck < expMs) && boundOk;
              }
            }
          } catch (_) {
            active = true; // Fail open on transient D1 hiccup.
          }
          if (VOUCHER_VALID_CACHE.size > 1000) VOUCHER_VALID_CACHE.clear();
          VOUCHER_VALID_CACHE.set(cacheKey, { active, exp: nowCheck + 60_000 });
          if (!active) {
            return { ok: false, status: 403, error: "VOUCHER_EXPIRED_OR_REVOKED", isOwner: false };
          }
        } else if (!cached.active) {
          return { ok: false, status: 403, error: "VOUCHER_EXPIRED_OR_REVOKED", isOwner: false };
        }
      }
      const isOwner = Boolean(adminClaims || (syncClaims && typeof syncClaims.sid === "string" && syncClaims.sid.startsWith("owner_")));
      return { ok: true, isOwner, deviceId: checkDev, claims };
    }

    if (pathname === "/api/admin/auth/revoke-token" && request.method === "POST") {
      const auth = await requireAdminAuth();
      if (!auth.ok) return auth.response;
      if (!env.CATALOG_KV) {
        return jsonRes({ ok: false, error: "KV_NOT_CONFIGURED" }, 503);
      }
      try {
        const body = await readJsonWithLimit(request, 16_384).catch(() => ({}));
        const jti = String(body.jti || auth.claims?.jti || "").trim();
        if (!jti || jti.length > 128 || !/^[A-Za-z0-9._-]+$/.test(jti)) {
          return jsonRes({ ok: false, error: "INVALID_JTI" }, 400);
        }
        await env.CATALOG_KV.put("revoked_jti:" + jti, String(Date.now()), {
          expirationTtl: Math.ceil(ADMIN_TOKEN_TTL_MS / 1000),
        });
        return jsonRes({ ok: true, revokedJti: jti });
      } catch (err) {
        return jsonRes({ ok: false, error: sanitizeError(err) }, 500);
      }
    }

    if (request.method === "OPTIONS") {
      return new Response(null, { headers: corsHeaders });
    }

    // ─────────────────────────────────────────────────────────────
    // 0. SERVER-SIDE AUTHENTICATION & SIGNED TOKEN ISSUANCE
    // ─────────────────────────────────────────────────────────────
    if ((pathname === "/api/auth/owner" || pathname === "/api/auth/unlock") && request.method === "POST") {
      const ip = getClientIp(request);
      if (await isRateLimitedGlobal("auth", ip, 10, 60_000)) {
        return jsonRes({ ok: false, error: "RATE_LIMITED" }, 429);
      }
      // Check escalating lockout bucket (only incremented on failed attempts below)
      if (env.DB && ip && ip !== "unknown") {
        try {
          await ensureAuditSchema();
          const nowLock = Date.now();
          const failKey = `auth_fail:${ip}`;
          const row = await env.DB.prepare("SELECT count, reset_at FROM auth_rate_limits WHERE bucket_key = ?").bind(failKey).first();
          if (row && Number(row.reset_at || 0) > nowLock && Number(row.count || 0) >= 15) {
            return jsonRes({ ok: false, error: "AUTH_LOCKED_TRY_LATER" }, 429);
          }
        } catch (_) {}
      }
      if (!env.AUTH_SIGNING_SECRET) {
        return jsonRes({ ok: false, error: "SERVER_AUTH_NOT_CONFIGURED" }, 503);
      }
      try {
        const body = await readJsonWithLimit(request, 16_384);
        const rawInput = body && typeof body === "object" ? (body.password ?? body.code) : "";
        const input = typeof rawInput === "string" ? rawInput.trim() : "";
        const rawDeviceId = body && typeof body === "object" && typeof body.deviceId === "string"
          ? body.deviceId.trim()
          : (request.headers.get("X-Device-Id") || "").trim();
        const platform = detectDevicePlatform(request, body && typeof body === "object" && typeof body.platform === "string" ? body.platform : "");
        if (!input) {
          await isRateLimitedGlobal("auth_fail", ip, 15, 15 * 60_000);
          return jsonRes({ ok: false, error: "INVALID_CODE" }, 401);
        }
        if (!isValidDeviceId(rawDeviceId)) {
          return jsonRes({ ok: false, error: "INVALID_DEVICE_ID" }, 400);
        }
        const deviceId = rawDeviceId;

        const ownerCheck = await verifyConfiguredSecret(input, {
          plain: env.OWNER_PASSWORD,
          sha256HexVal: env.OWNER_PASSWORD_SHA256,
          pbkdf2Val: env.OWNER_PASSWORD_HASH,
        });

        if (ownerCheck.valid) {
          if (await isDeviceRevoked(deviceId, true)) {
            return jsonRes({ ok: false, error: "DEVICE_BANNED" }, 403);
          }
          const now = Date.now();
          const adminExp = now + ADMIN_TOKEN_TTL_MS;
          const syncExp = now + SYNC_TOKEN_TTL_MS;
          const syncId = "owner_" + (await sha256HexGlobal(`${env.AUTH_SIGNING_SECRET}:owner_sync`)).slice(0, 20);
          const adminJti = crypto.randomUUID();
          const adminToken = await issueSignedToken({ typ: "admin", role: "OWNER", did: deviceId, jti: adminJti, iat: now, exp: adminExp }, env.AUTH_SIGNING_SECRET);
          const syncToken = await issueSignedToken({ typ: "sync", sid: syncId, did: deviceId, iat: now, exp: syncExp }, env.AUTH_SIGNING_SECRET);
          await recordDeviceAudit({ deviceId, platform, accountType: "OWNER", accountRef: "owner", force: true });
          if (env.DB && ip && ip !== "unknown") {
            try { await env.DB.prepare("DELETE FROM auth_rate_limits WHERE bucket_key = ?").bind(`auth_fail:${ip}`).run(); } catch (_) {}
          }
          return jsonRes({
            ok: true,
            role: "OWNER",
            unlockType: "PERMANENT",
            isAdmin: true,
            adminToken,
            expiresAt: adminExp,
            syncId,
            syncToken,
          }, 200, { "Cache-Control": "no-store" });
        }

        if (pathname === "/api/auth/unlock") {
          if (await isIpBanned(ip, true)) {
            return jsonRes({ ok: false, error: "IP_BANNED" }, 403);
          }
          if (await isDeviceRevoked(deviceId, true)) {
            return jsonRes({ ok: false, error: "DEVICE_BANNED" }, 403);
          }
          const vipCheck = await verifyConfiguredSecret(input, {
            plain: env.VIP_ACCESS_CODE,
            sha256HexVal: env.VIP_ACCESS_CODE_SHA256,
            pbkdf2Val: env.VIP_ACCESS_CODE_HASH,
          });
          if (vipCheck.valid) {
            const capCheck = await checkVipDeviceCap(deviceId);
            if (!capCheck.allowed) {
              return jsonRes({ ok: false, error: `VIP_DEVICE_LIMIT_REACHED (max ${capCheck.maxDevices})` }, 403);
            }
            const now = Date.now();
            const syncExp = now + SYNC_TOKEN_TTL_MS;
            const syncId = "vip_perm_" + (await sha256HexGlobal(`${env.AUTH_SIGNING_SECRET}:vip_sync`)).slice(0, 20);
            const syncToken = await issueSignedToken({ typ: "sync", sid: syncId, did: deviceId, iat: now, exp: syncExp }, env.AUTH_SIGNING_SECRET);
            await recordDeviceAudit({ deviceId, platform, accountType: "VIP", accountRef: "vip_perm", force: true });
            if (env.DB && ip && ip !== "unknown") {
              try { await env.DB.prepare("DELETE FROM auth_rate_limits WHERE bucket_key = ?").bind(`auth_fail:${ip}`).run(); } catch (_) {}
            }
            return jsonRes({
              ok: true,
              role: "VIP_PERMANENT",
              unlockType: "PERMANENT",
              isAdmin: false,
              syncId,
              syncToken,
            }, 200, { "Cache-Control": "no-store" });
          }
          if (!ownerCheck.configured && !vipCheck.configured) {
            return jsonRes({ ok: false, error: "SERVER_AUTH_NOT_CONFIGURED" }, 503);
          }
        } else if (!ownerCheck.configured) {
          return jsonRes({ ok: false, error: "SERVER_AUTH_NOT_CONFIGURED" }, 503);
        }

        await isRateLimitedGlobal("auth_fail", ip, 15, 15 * 60_000);
        return jsonRes({ ok: false, error: "INVALID_CODE" }, 401);
      } catch (err) {
        return jsonRes({ ok: false, error: sanitizeError(err) }, 400);
      }
    }

    // ─────────────────────────────────────────────────────────────
    // 1. VIDEO STREAMING & F2L API PROXY (/dl/*, /stream/*, /api/batch/*, /api/file/*, /api/movies)
    // ─────────────────────────────────────────────────────────────
    if (
      pathname.startsWith("/dl/") ||
      pathname.startsWith("/stream/") ||
      pathname.startsWith("/api/batch/") ||
      pathname.startsWith("/api/file/") ||
      pathname.startsWith("/api/movies")
    ) {
      if (requireAuthForMedia) {
        const mediaAuth = await verifyAnySessionAuth();
        if (!mediaAuth.ok) {
          return jsonRes({ error: mediaAuth.error }, mediaAuth.status);
        }
      }
      if (isRateLimited("stream_proxy", getClientIp(request), 600, 60_000)) {
        return jsonRes({ error: "RATE_LIMITED" }, 429);
      }
      if (await isIpBanned(getClientIp(request))) {
        return jsonRes({ error: "IP_BANNED" }, 403);
      }
      const streamDevId = (request.headers.get("X-Device-Id") || "").trim();
      if (streamDevId && await isDeviceRevoked(streamDevId)) {
        return jsonRes({ error: "DEVICE_BANNED" }, 403);
      }
      const targetHost = env.UPSTREAM_HOST || UPSTREAM_STREAMING_HOST;
      let currentUrl = new URL(request.url);
      currentUrl.host = targetHost;
      currentUrl.protocol = "https:";

      const forwardHeaders = new Headers();
      for (const h of ["range", "if-range", "accept", "accept-encoding"]) {
        const val = request.headers.get(h);
        if (val) forwardHeaders.set(h, val);
      }
      forwardHeaders.set("Host", targetHost);
      forwardHeaders.set("User-Agent", "StreamHub/4.8 (Android; Cloudflare-Worker-Proxy)");

      try {
        let upstreamResponse = null;
        for (let hop = 0; hop < 4; hop++) {
          upstreamResponse = await fetch(currentUrl.toString(), {
            method: request.method,
            headers: forwardHeaders,
            redirect: "manual",
          });
          if (upstreamResponse.status >= 300 && upstreamResponse.status < 400) {
            const loc = upstreamResponse.headers.get("Location");
            try { await upstreamResponse.body?.cancel(); } catch (_) {}
            if (!loc) {
              return jsonRes({ error: "Upstream redirect missing Location" }, 502);
            }
            const nextUrl = new URL(loc, currentUrl);
            if (nextUrl.protocol !== "https:" || nextUrl.host.toLowerCase() !== targetHost.toLowerCase()) {
              return jsonRes({ error: "Blocked unsafe upstream redirect" }, 502);
            }
            currentUrl = nextUrl;
            continue;
          }
          break;
        }

        if (!upstreamResponse || (upstreamResponse.status >= 300 && upstreamResponse.status < 400)) {
          return jsonRes({ error: "Too many upstream redirects" }, 502);
        }

        const responseHeaders = new Headers(upstreamResponse.headers);
        responseHeaders.delete("server");
        responseHeaders.delete("x-powered-by");
        responseHeaders.delete("via");
        responseHeaders.delete("location");
        for (const [key, value] of Object.entries(corsHeaders)) {
          responseHeaders.set(key, value);
        }
        responseHeaders.set("Accept-Ranges", "bytes");

        return new Response(upstreamResponse.body, {
          status: upstreamResponse.status,
          statusText: upstreamResponse.statusText,
          headers: responseHeaders,
        });
      } catch (err) {
        return jsonRes({ error: "Streaming proxy error", message: sanitizeError(err) }, 502);
      }
    }

    // ─────────────────────────────────────────────────────────────
    // 2. REBUILD / INITIALIZE SHARDS (/api/rebuild-shards)
    // Splits all D1 shows into category shards with 80% ceiling.
    // ─────────────────────────────────────────────────────────────
    if (pathname === "/api/rebuild-shards" && (request.method === "GET" || request.method === "POST")) {
      let authorized = false;
      const adminAuth = await requireAdminAuth();
      if (adminAuth.ok) {
        authorized = true;
      } else if (adminAuth.response?.status === 403) {
        return adminAuth.response;
      }
      const bearer = getBearerToken(request);
      if (!authorized && bearer && env.MIGRATION_SECRET) {
        authorized = await timingSafeEqualStr(bearer, env.MIGRATION_SECRET);
      }
      if (!authorized) {
        return jsonRes({ error: "Unauthorized: Bearer admin or migration secret required" }, 401);
      }

      try {
        const result = await rebuildAndSaveKVShards(env);
        return jsonRes({
          ok: true,
          message: "Successfully partitioned catalog into 80%-capped category shards!",
          manifest: result.manifest,
        });
      } catch (err) {
        return jsonRes({ ok: false, error: sanitizeError(err) }, 500);
      }
    }

    // ─────────────────────────────────────────────────────────────
    // 3. CATALOG API
    // ─────────────────────────────────────────────────────────────

    // GET /api/catalog (Served from KV category shards in parallel; 0 D1 reads for regular users)
    if (pathname === "/api/catalog" && request.method === "GET") {
      const catDevId = (request.headers.get("X-Device-Id") || "").trim();
      const catAuth = await verifyAnySessionAuth();
      if (requireAuthForMedia && !catAuth.ok) {
        return jsonRes({ error: catAuth.error }, catAuth.status);
      }
      if (await isRateLimitedGlobal("catalog_get", getClientIp(request), 120, 60_000)) {
        return jsonRes({ error: "RATE_LIMITED" }, 429);
      }
      const isOwnerReq = Boolean(catAuth.ok && catAuth.isOwner);
      const catalogCacheControl = requireAuthForMedia ? "private, no-store" : "public, max-age=60, s-maxage=3600";
      if (!isOwnerReq && await isIpBanned(getClientIp(request))) {
        return jsonRes({ error: "IP_BANNED" }, 403);
      }
      if (catDevId && await isDeviceRevoked(catDevId)) {
        return jsonRes({ error: "DEVICE_BANNED" }, 403);
      }
      // Optional category filter parameter: ?category=animes | movies | series
      const rawCatFilter = (url.searchParams.get("category") || "").trim().toLowerCase();
      const categoryFilter = !rawCatFilter
        ? ""
        : rawCatFilter.includes("anime")
          ? "animes"
          : rawCatFilter.includes("movie")
            ? "movies"
            : (rawCatFilter.includes("series") || rawCatFilter === "tv")
              ? "series"
              : rawCatFilter;
      const etagSuffix = categoryFilter || "all";
      let etag = `W/"1_0_${etagSuffix}"`;
      if (env.CATALOG_KV) {
        const versionInfo = await env.CATALOG_KV.get("catalog_version", { type: "json" });
        if (versionInfo && versionInfo.updatedAt) {
          etag = `W/"${versionInfo.version || "1"}_${versionInfo.updatedAt}_${etagSuffix}"`;
          // Check client If-None-Match header for instant 304 Not Modified (0 bytes transferred)
          const clientEtag = request.headers.get("If-None-Match");
          if (clientEtag && clientEtag === etag) {
            return new Response(null, {
              status: 304,
              headers: {
                ...corsHeaders,
                ETag: etag,
                "Cache-Control": catalogCacheControl,
              },
            });
          }
        }

        // Read manifest to get active category shards
        const manifest = await env.CATALOG_KV.get("catalog_manifest", "json");
        if (manifest && Array.isArray(manifest.shards)) {
          let targetShards = manifest.shards;
          if (categoryFilter) {
            targetShards = targetShards.filter((k) => k.toLowerCase().includes(categoryFilter));
          }

          // Fetch shards in parallel (~10-15ms edge read)
          const shardResponses = await Promise.all(
            targetShards.map((k) => env.CATALOG_KV.get(k, "json"))
          );
          let combinedItems = [];
          for (const s of shardResponses) {
            if (s && Array.isArray(s.items)) {
              combinedItems = combinedItems.concat(s.items);
            }
          }

          return new Response(JSON.stringify({ items: combinedItems }), {
            status: 200,
            headers: {
              ...corsHeaders,
              "Content-Type": "application/json",
              ETag: etag,
              "Cache-Control": catalogCacheControl,
            },
          });
        }

        // Backward compatibility fallback: check legacy catalog_full if manifest not yet built
        const catalogData = await env.CATALOG_KV.get("catalog_full");
        if (catalogData) {
          return new Response(catalogData, {
            status: 200,
            headers: {
              ...corsHeaders,
              "Content-Type": "application/json",
              ETag: etag,
              "Cache-Control": catalogCacheControl,
            },
          });
        }
      }

      // Self-healing fallback: If KV is empty but D1 has data, rebuild shards from D1 once
      if (env.DB) {
        try {
          const result = await rebuildAndSaveKVShards(env);
          if (result && result.ok) {
            let items = result.items || [];
            if (categoryFilter) {
              items = items.filter((item) => {
                const cat = (item.category || item.type || "").toLowerCase();
                if (categoryFilter.includes("anime")) return cat.includes("anime");
                if (categoryFilter.includes("movie")) return cat.includes("movie") || Boolean(item.isMovie);
                return !cat.includes("anime") && !cat.includes("movie") && !item.isMovie;
              });
            }
            const ver = result.manifest?.version || Date.now();
            const upd = result.manifest?.updatedAt || Date.now();
            return new Response(JSON.stringify({ items }), {
              status: 200,
              headers: {
                ...corsHeaders,
                "Content-Type": "application/json",
                ETag: `W/"${ver}_${upd}_${etagSuffix}"`,
                "Cache-Control": catalogCacheControl,
              },
            });
          }
        } catch (err) {
          return jsonRes({ error: sanitizeError(err) }, 500);
        }
      }

      return new Response(JSON.stringify({ items: [] }), {
        status: 200,
        headers: {
          ...corsHeaders,
          "Content-Type": "application/json",
          ETag: etag,
          "Cache-Control": catalogCacheControl,
        },
      });
    }

    // GET /api/catalog/manifest (Metadata inspect: view active shards & fill percentages)
    if (pathname === "/api/catalog/manifest" && request.method === "GET") {
      if (requireAuthForMedia) {
        const manAuth = await verifyAnySessionAuth();
        if (!manAuth.ok) return jsonRes({ error: manAuth.error }, manAuth.status);
      }
      let manifest = null;
      if (env.CATALOG_KV) {
        manifest = await env.CATALOG_KV.get("catalog_manifest", "json");
      }
      return new Response(JSON.stringify(manifest || {}), {
        status: 200,
        headers: {
          ...corsHeaders,
          "Content-Type": "application/json",
          "Cache-Control": requireAuthForMedia ? "private, no-store" : "no-store",
        },
      });
    }

    // GET /api/catalog/version
    if (pathname === "/api/catalog/version" && request.method === "GET") {
      if (requireAuthForMedia) {
        const verAuth = await verifyAnySessionAuth();
        if (!verAuth.ok) return jsonRes({ error: verAuth.error }, verAuth.status);
      }
      let versionInfo = null;
      if (env.CATALOG_KV) {
        versionInfo = await env.CATALOG_KV.get("catalog_version", "json");
      }
      if (!versionInfo && env.DB) {
        try {
          const row = await env.DB.prepare(
            "SELECT value FROM system_meta WHERE key = 'catalog_version'"
          ).first();
          if (row && row.value) versionInfo = JSON.parse(row.value);
        } catch (_) {}
      }
      return new Response(
        JSON.stringify(versionInfo || { version: "1", count: 0, updatedAt: 0 }),
        {
          status: 200,
          headers: {
            ...corsHeaders,
            "Content-Type": "application/json",
            "Cache-Control": requireAuthForMedia ? "private, no-store" : "no-store",
          },
        }
      );
    }

    // PUT /api/catalog/item (Creator Studio: Save/Update show)
    if (pathname === "/api/catalog/item" && request.method === "PUT") {
      const auth = await requireAdminAuth();
      if (!auth.ok) return auth.response;
      try {
        const item = await readJsonWithLimit(request, 512 * 1024);
        if (!item || !item.id || typeof item.id !== "string" || item.id.length > 160 || item.id.includes("..")) {
          return jsonRes({ error: "Invalid or missing item id" }, 400);
        }

        const now = Date.now();

        // 1. Write to D1 Relational SQLite Master
        if (env.DB) {
          await env.DB.prepare(`
            INSERT OR REPLACE INTO shows 
            (id, title, type, category, release_year, season_number, part_number, franchise_order, is_movie, episode_count, data_json, created_at, updated_at)
            VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
          `).bind(
            item.id,
            item.title || "",
            item.type || "",
            item.category || "",
            Number(item.releaseYear || item.year) || 0,
            Number(item.seasonNumber) || 0,
            Number(item.partNumber) || 0,
            Number(item.franchiseOrder) || 0.0,
            item.isMovie ? 1 : 0,
            Array.isArray(item.episodes) ? item.episodes.length : 0,
            JSON.stringify(item),
            Number(item.createdAt) || now,
            now
          ).run();
        }

        // 2. Rebuild KV category shards with 80% ceiling check
        const result = await rebuildAndSaveKVShards(env, now);

        return new Response(JSON.stringify({ ok: true, count: result.total || 0 }), {
          status: 200,
          headers: { ...corsHeaders, "Content-Type": "application/json" },
        });
      } catch (err) {
        return jsonRes({ error: sanitizeError(err) }, 500);
      }
    }

    // DELETE /api/catalog/item/:id (Creator Studio: Delete show)
    if (pathname.startsWith("/api/catalog/item/") && request.method === "DELETE") {
      const auth = await requireAdminAuth();
      if (!auth.ok) return auth.response;
      const id = decodeURIComponent(pathname.substring("/api/catalog/item/".length));
      if (!id || id.length > 160 || id.includes("..")) {
        return jsonRes({ error: "Invalid item id" }, 400);
      }
      try {
        const now = Date.now();

        // 1. Delete from D1
        if (env.DB) {
          await env.DB.prepare("DELETE FROM shows WHERE id = ?").bind(id).run();
        }

        // 2. Rebuild KV category shards (allowEmpty=true so deleting the last show works)
        const result = await rebuildAndSaveKVShards(env, now, true);

        return jsonRes({ ok: true, count: result.total || 0 });
      } catch (err) {
        return jsonRes({ error: sanitizeError(err) }, 500);
      }
    }

    // POST /api/catalog/import (Batch import shows)
    if (pathname === "/api/catalog/import" && request.method === "POST") {
      const auth = await requireAdminAuth();
      if (!auth.ok) return auth.response;
      try {
        const body = await readJsonWithLimit(request, MAX_SHARD_BYTES);
        const incomingItems = Array.isArray(body) ? body : (body?.items || []);
        if (!Array.isArray(incomingItems) || !incomingItems.length || incomingItems.length > 1000) {
          return jsonRes({ error: "Invalid items count (expected 1..1000)" }, 400);
        }
        for (const item of incomingItems) {
          if (!item || typeof item.id !== "string" || !item.id.trim()) {
            return jsonRes({ error: "Every imported item must have a non-empty string id" }, 400);
          }
        }

        const now = Date.now();

        // 1. Batch insert into D1
        if (env.DB) {
          for (let i = 0; i < incomingItems.length; i += 50) {
            const chunk = incomingItems.slice(i, i + 50);
            const statements = chunk.map((item) => {
              return env.DB.prepare(`
                INSERT OR REPLACE INTO shows 
                (id, title, type, category, release_year, season_number, part_number, franchise_order, is_movie, episode_count, data_json, created_at, updated_at)
                VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
              `).bind(
                item.id,
                item.title || "",
                item.type || "",
                item.category || "",
                Number(item.releaseYear || item.year) || 0,
                Number(item.seasonNumber) || 0,
                Number(item.partNumber) || 0,
                Number(item.franchiseOrder) || 0.0,
                item.isMovie ? 1 : 0,
                Array.isArray(item.episodes) ? item.episodes.length : 0,
                JSON.stringify(item),
                Number(item.createdAt) || now,
                now
              );
            });
            await env.DB.batch(statements);
          }
        }

        // 2. Rebuild KV category shards
        const result = await rebuildAndSaveKVShards(env, now);

        return jsonRes({ ok: true, imported: incomingItems.length, total: result.total || 0 });
      } catch (err) {
        return jsonRes({ error: sanitizeError(err) }, 500);
      }
    }

    // POST /api/catalog/refresh (Force rebuild KV shards directly from D1)
    if (pathname === "/api/catalog/refresh" && request.method === "POST") {
      const auth = await requireAdminAuth();
      if (!auth.ok) return auth.response;
      try {
        const result = await rebuildAndSaveKVShards(env);
        return jsonRes({ ok: true, message: "KV category shards rebuilt from D1", result });
      } catch (err) {
        return jsonRes({ error: sanitizeError(err) }, 500);
      }
    }

    // ─────────────────────────────────────────────────────────────
    // 4. GLOBAL BROADCAST ANNOUNCEMENTS
    // ─────────────────────────────────────────────────────────────

    // GET /api/broadcasts/latest (KV cacheTtl: 60 first = 0 D1 reads under steady polling; D1 fallback on cold miss)
    if (pathname === "/api/broadcasts/latest" && request.method === "GET") {
      if (requireAuthForMedia) {
        const bcastAuth = await verifyAnySessionAuth();
        if (!bcastAuth.ok) return jsonRes({ error: bcastAuth.error }, bcastAuth.status);
      }
      if (await isRateLimitedGlobal("broadcast_latest", getClientIp(request), 60, 60_000)) {
        return jsonRes({ error: "RATE_LIMITED" }, 429);
      }
      const now = Date.now();
      if (env.CATALOG_KV) {
        try {
          const bcastRaw = await env.CATALOG_KV.get("broadcast:latest", { cacheTtl: 60 });
          if (bcastRaw) {
            const parsed = safeJsonParse(bcastRaw, null);
            if (parsed && parsed.empty && (!parsed.expiresAt || Number(parsed.expiresAt) > now)) {
              return new Response(JSON.stringify({}), {
                status: 200,
                headers: { ...corsHeaders, "Content-Type": "application/json", "Cache-Control": "no-store" },
              });
            }
            if (parsed && !parsed.empty && (!parsed.expiresAt || Number(parsed.expiresAt) > now)) {
              return new Response(bcastRaw, {
                status: 200,
                headers: { ...corsHeaders, "Content-Type": "application/json", "Cache-Control": "no-store" },
              });
            }
          }
        } catch (_) {}
      }

      if (env.DB) {
        try {
          const row = await env.DB.prepare(`
            SELECT id, title, message, category, action_type, action_target, action_label, sender, created_at, expires_at
            FROM broadcasts
            WHERE is_active = 1 AND expires_at > ?
            ORDER BY created_at DESC LIMIT 1
          `).bind(now).first();
          if (row) {
            const bcastObj = {
              id: row.id,
              title: row.title,
              message: row.message,
              timestamp: row.created_at,
              expiresAt: row.expires_at,
              sender: row.sender || "Owner Admin",
              category: row.category || "INFO",
              actionType: row.action_type || "NONE",
              actionTarget: row.action_target || "",
              actionLabel: row.action_label || "",
            };
            const payloadStr = JSON.stringify(bcastObj);
            if (env.CATALOG_KV) {
              const remSec = Math.max(60, Math.min(7 * 86400, Math.floor((Number(row.expires_at) - now) / 1000)));
              try { await env.CATALOG_KV.put("broadcast:latest", payloadStr, { expirationTtl: remSec }); } catch (_) {}
            }
            return new Response(payloadStr, {
              status: 200,
              headers: { ...corsHeaders, "Content-Type": "application/json", "Cache-Control": "no-store" },
            });
          }
          if (env.CATALOG_KV) {
            try { await env.CATALOG_KV.put("broadcast:latest", JSON.stringify({ empty: true, expiresAt: now + 300_000 }), { expirationTtl: 300 }); } catch (_) {}
          }
          return new Response(JSON.stringify({}), {
            status: 200,
            headers: { ...corsHeaders, "Content-Type": "application/json", "Cache-Control": "no-store" },
          });
        } catch (_) {}
      }

      return new Response(JSON.stringify({}), {
        status: 200,
        headers: { ...corsHeaders, "Content-Type": "application/json", "Cache-Control": "no-store" },
      });
    }

    // POST /api/broadcasts (Publish announcement)
    if (pathname === "/api/broadcasts" && request.method === "POST") {
      const auth = await requireAdminAuth();
      if (!auth.ok) return auth.response;
      try {
        const body = await readJsonWithLimit(request, 65_536);
        const { title, message, expiryHours, category, actionType, actionTarget, actionLabel } = body;
        const cleanType = (actionType || "NONE").trim().toUpperCase();
        const cleanTarget = (actionTarget || "").trim();
        if (cleanType === "LINK" && cleanTarget && !cleanTarget.toLowerCase().startsWith("https://")) {
          return jsonRes({ error: "Broadcast LINK target must use https://" }, 400);
        }
        const now = Date.now();
        const parsedHours = Number(expiryHours);
        const hours = Math.max(1, Math.min(168, Number.isFinite(parsedHours) && parsedHours > 0 ? parsedHours : 24));
        const expiresAt = now + hours * 3600_000;

        const bcast = {
          id: `bcast_${now}`,
          title: title || "StreamHub Announcement 📢",
          message: message || "",
          timestamp: now,
          expiresAt: expiresAt,
          sender: "Owner Admin",
          category: category || "INFO",
          actionType: cleanType,
          actionTarget: cleanTarget,
          actionLabel: actionLabel || "",
        };

        // 1. Write to D1
        if (env.DB) {
          await env.DB.prepare(`
            INSERT OR REPLACE INTO broadcasts
            (id, title, message, category, action_type, action_target, action_label, sender, created_at, expires_at, is_active)
            VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, 1)
          `).bind(
            bcast.id,
            bcast.title,
            bcast.message,
            bcast.category,
            bcast.actionType,
            bcast.actionTarget,
            bcast.actionLabel,
            bcast.sender,
            now,
            expiresAt
          ).run();
        }

        // 2. Write to KV with TTL
        if (env.CATALOG_KV) {
          await env.CATALOG_KV.put("broadcast:latest", JSON.stringify(bcast), {
            expirationTtl: hours * 3600,
          });
        }

        return jsonRes({ ok: true, broadcast: bcast });
      } catch (err) {
        return jsonRes({ error: sanitizeError(err) }, 500);
      }
    }

    // DELETE /api/broadcasts
    if (pathname === "/api/broadcasts" && request.method === "DELETE") {
      const auth = await requireAdminAuth();
      if (!auth.ok) return auth.response;
      if (env.DB) {
        try {
          await env.DB.prepare("UPDATE broadcasts SET is_active = 0").run();
        } catch (_) {}
      }
      if (env.CATALOG_KV) {
        await env.CATALOG_KV.delete("broadcast:latest");
      }
      return jsonRes({ ok: true });
    }

    // ─────────────────────────────────────────────────────────────
    // 5. VIP VOUCHERS API (/api/vouchers)
    // ─────────────────────────────────────────────────────────────

    // Helper: fetch or build the consolidated voucher index
    async function getOrBuildVouchersIndex(workerEnv) {
      if (workerEnv.DB) {
        try {
          const { results } = await workerEnv.DB.prepare(
            "SELECT data_json FROM vouchers ORDER BY created_at DESC"
          ).all();
          if (results && results.length > 0) {
            return results.map((r) => safeJsonParse(r.data_json, null)).filter(Boolean);
          }
        } catch (_) {}
      }

      if (workerEnv.CATALOG_KV) {
        const cached = await workerEnv.CATALOG_KV.get("vouchers:all");
        if (cached) {
          try {
            return JSON.parse(cached);
          } catch (_) {}
        }
        const list = await workerEnv.CATALOG_KV.list({ prefix: "voucher:code:" });
        const rawList = await Promise.all(list.keys.map((k) => workerEnv.CATALOG_KV.get(k.name)));
        const vouchers = [];
        for (const raw of rawList) {
          if (raw) {
            try {
              vouchers.push(JSON.parse(raw));
            } catch (_) {}
          }
        }
        vouchers.sort((a, b) => (b.createdAt || 0) - (a.createdAt || 0));
        await workerEnv.CATALOG_KV.put("vouchers:all", JSON.stringify(vouchers));
        return vouchers;
      }
      return [];
    }

    if (pathname.startsWith("/api/vouchers") && env.DB) {
      await ensureVoucherDualSlotSchema(env.DB);
    }

    // GET /api/vouchers (Admin: List all vouchers)
    if (pathname === "/api/vouchers" && request.method === "GET") {
      const auth = await requireAdminAuth();
      if (!auth.ok) return auth.response;
      try {
        const vouchers = await getOrBuildVouchersIndex(env);
        return jsonRes({ ok: true, vouchers });
      } catch (err) {
        return jsonRes({ error: sanitizeError(err) }, 500);
      }
    }

    // POST /api/vouchers (Admin: Create voucher)
    if (pathname === "/api/vouchers" && request.method === "POST") {
      const auth = await requireAdminAuth();
      if (!auth.ok) return auth.response;
      try {
        const body = await readJsonWithLimit(request, 16_384);
        const code = (body.code || "").trim().toUpperCase();
        if (!code) {
          return jsonRes({ error: "Missing voucher code" }, 400);
        }
        const now = Date.now();
        const voucher = {
          code: code,
          label: (body.label || "").trim(),
          status: "AVAILABLE",
          createdAt: now,
          activatedAt: 0,
          expiresAt: 0,
          durationDays: body.durationDays || 30,
          boundDeviceId: "",
          deviceModel: "",
          boundPcDeviceId: "",
          pcDeviceModel: "",
        };

        // 1. Write to D1
        if (env.DB) {
          await env.DB.prepare(`
            INSERT OR REPLACE INTO vouchers
            (code, bound_device_id, bound_pc_device_id, label, status, duration_days, created_at, activated_at, expires_at, device_model, pc_device_model, data_json)
            VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
          `).bind(
            code,
            "",
            "",
            voucher.label,
            "AVAILABLE",
            voucher.durationDays,
            now,
            0,
            0,
            "",
            "",
            JSON.stringify(voucher)
          ).run();
        }

        // 2. Write to KV only when D1 is unavailable (avoids redundant KV write burn)
        if (!env.DB && env.CATALOG_KV) {
          await env.CATALOG_KV.put("voucher:code:" + code, JSON.stringify(voucher));
          try {
            const currentList = await getOrBuildVouchersIndex(env);
            const updatedList = [voucher, ...currentList.filter((v) => v.code !== code)];
            await env.CATALOG_KV.put("vouchers:all", JSON.stringify(updatedList));
          } catch (_) {}
        }

        return jsonRes({ ok: true, voucher });
      } catch (err) {
        return jsonRes({ error: sanitizeError(err) }, 500);
      }
    }

    // POST /api/vouchers/batch (Admin: Batch import vouchers)
    if (pathname === "/api/vouchers/batch" && request.method === "POST") {
      const auth = await requireAdminAuth();
      if (!auth.ok) return auth.response;
      try {
        const body = await readJsonWithLimit(request, 256 * 1024);
        const vouchers = Array.isArray(body) ? body : (body.vouchers || []);
        let count = 0;
        const d1Statements = [];

        for (const v of vouchers) {
          if (!v || !v.code) continue;
          const code = v.code.trim().toUpperCase();
          const cleanVoucher = {
            code: code,
            label: (v.label || "").trim(),
            status: v.status || "AVAILABLE",
            createdAt: Number(v.createdAt) || Date.now(),
            activatedAt: Number(v.activatedAt) || 0,
            expiresAt: Number(v.expiresAt) || 0,
            durationDays: Number(v.durationDays) || 30,
            boundDeviceId: (v.boundDeviceId || "").trim(),
            deviceModel: (v.deviceModel || "").trim(),
            boundPcDeviceId: (v.boundPcDeviceId || "").trim(),
            pcDeviceModel: (v.pcDeviceModel || "").trim(),
          };

          if (env.DB) {
            d1Statements.push(
              env.DB.prepare(`
                INSERT OR REPLACE INTO vouchers
                (code, bound_device_id, bound_pc_device_id, label, status, duration_days, created_at, activated_at, expires_at, device_model, pc_device_model, data_json)
                VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
              `).bind(
                cleanVoucher.code,
                cleanVoucher.boundDeviceId,
                cleanVoucher.boundPcDeviceId,
                cleanVoucher.label,
                cleanVoucher.status,
                cleanVoucher.durationDays,
                cleanVoucher.createdAt,
                cleanVoucher.activatedAt,
                cleanVoucher.expiresAt,
                cleanVoucher.deviceModel,
                cleanVoucher.pcDeviceModel,
                JSON.stringify(cleanVoucher)
              )
            );
          }

          if (!env.DB && env.CATALOG_KV) {
            await env.CATALOG_KV.put("voucher:code:" + code, JSON.stringify(cleanVoucher));
            if (cleanVoucher.boundDeviceId) {
              await env.CATALOG_KV.put("voucher:device:" + cleanVoucher.boundDeviceId, JSON.stringify(cleanVoucher));
            }
            if (cleanVoucher.boundPcDeviceId) {
              await env.CATALOG_KV.put("voucher:device:" + cleanVoucher.boundPcDeviceId, JSON.stringify(cleanVoucher));
            }
          }
          count++;
        }

        if (env.DB && d1Statements.length > 0) {
          for (let i = 0; i < d1Statements.length; i += 50) {
            await env.DB.batch(d1Statements.slice(i, i + 50));
          }
        }

        if (!env.DB && env.CATALOG_KV) {
          try {
            const allVouchers = await getOrBuildVouchersIndex(env);
            await env.CATALOG_KV.put("vouchers:all", JSON.stringify(allVouchers));
          } catch (_) {}
        }

        return jsonRes({ ok: true, imported: count });
      } catch (err) {
        return jsonRes({ error: sanitizeError(err) }, 500);
      }
    }

    // POST /api/vouchers/redeem (Device: Redeem code & bind hardware — supports Dual-Slot Phone + PC)
    if (pathname === "/api/vouchers/redeem" && request.method === "POST") {
      const redeemIp = getClientIp(request);
      if (await isRateLimitedGlobal("voucher_redeem", redeemIp, 12, 60_000)) {
        return jsonRes({ result: "ERROR", error: "Too many attempts. Please wait a minute." }, 429);
      }
      if (await isIpBanned(redeemIp, true)) {
        return jsonRes({ result: "ERROR", error: "IP_BANNED" }, 403);
      }
      try {
        const body = await readJsonWithLimit(request, 16_384);
        const code = (body.code || "").trim().toUpperCase();
        const deviceId = (body.deviceId || "").trim();
        const deviceModel = (body.deviceModel || "").trim();
        const platform = (body.platform || "ANDROID").trim().toUpperCase();
        const isWindows = platform === "WINDOWS" || platform === "PC";

        if (!code || !isValidDeviceId(deviceId)) {
          return jsonRes({ result: "INVALID_CODE" });
        }
        if (await isDeviceRevoked(deviceId, true)) {
          return jsonRes({ result: "ERROR", error: "DEVICE_BANNED" }, 403);
        }

        let voucher = null;
        if (env.DB) {
          try {
            const row = await env.DB.prepare("SELECT data_json FROM vouchers WHERE code = ?").bind(code).first();
            if (row && row.data_json) voucher = safeJsonParse(row.data_json, null);
          } catch (_) {}
        }
        if (!voucher && env.CATALOG_KV) {
          const raw = await env.CATALOG_KV.get("voucher:code:" + code);
          voucher = safeJsonParse(raw, null);
        }

        if (!voucher) {
          return jsonRes({ result: "INVALID_CODE" });
        }

        const now = Date.now();
        const issueVoucherSyncToken = async (overrideExpiresAt) => {
          if (!env.AUTH_SIGNING_SECRET) return "";
          const fallbackExp = now + (voucher.durationDays || 30) * 24 * 60 * 60 * 1000;
          const capExp = overrideExpiresAt || voucher.expiresAt || fallbackExp;
          const tokenExp = Math.max(now + 60_000, Math.min(now + SYNC_TOKEN_TTL_MS, capExp));
          return await issueSignedToken({ typ: "sync", sid: code, did: deviceId, iat: now, exp: tokenExp }, env.AUTH_SIGNING_SECRET);
        };

        if (voucher.status === "AVAILABLE") {
          const durationMs = (voucher.durationDays || 30) * 24 * 60 * 60 * 1000;
          const updated = {
            ...voucher,
            status: "ACTIVE",
            activatedAt: now,
            expiresAt: now + durationMs,
            boundDeviceId: isWindows ? (voucher.boundDeviceId || "") : deviceId,
            deviceModel: isWindows ? (voucher.deviceModel || "") : deviceModel,
            boundPcDeviceId: isWindows ? deviceId : (voucher.boundPcDeviceId || ""),
            pcDeviceModel: isWindows ? deviceModel : (voucher.pcDeviceModel || ""),
          };

          if (env.DB) {
            const dbRes = await env.DB.prepare(`
              UPDATE vouchers 
              SET bound_device_id = ?, bound_pc_device_id = ?, status = 'ACTIVE', activated_at = ?, expires_at = ?, device_model = ?, pc_device_model = ?, data_json = ?
              WHERE code = ? AND status = 'AVAILABLE'
            `).bind(
              updated.boundDeviceId,
              updated.boundPcDeviceId,
              now,
              now + durationMs,
              updated.deviceModel,
              updated.pcDeviceModel,
              JSON.stringify(updated),
              code
            ).run();
            if ((dbRes?.meta?.changes ?? 0) === 0) {
              return jsonRes({ result: "BOUND_TO_ANOTHER_DEVICE" });
            }
          }

          if (env.CATALOG_KV) {
            await env.CATALOG_KV.put("voucher:code:" + code, JSON.stringify(updated));
            await env.CATALOG_KV.put("voucher:device:" + deviceId, JSON.stringify(updated));
            if (isWindows) {
              try {
                const linkedKey = "linked_pcs:" + code;
                const existing = safeJsonParse(await env.CATALOG_KV.get(linkedKey), []);
                const filtered = (Array.isArray(existing) ? existing : []).filter((x) => x && x.pcDeviceId !== deviceId);
                filtered.unshift({
                  pcDeviceId: deviceId,
                  pcDeviceModel: deviceModel || "Windows PC",
                  unlockType: "VOUCHER",
                  role: "VIP_VOUCHER",
                  phoneModel: "",
                  linkedAt: now,
                  lastActiveAt: now,
                });
                await env.CATALOG_KV.put(linkedKey, JSON.stringify(filtered.slice(0, 12)));
              } catch (_) {}
            }
            if (!env.DB) {
              try {
                const currentList = await getOrBuildVouchersIndex(env);
                const updatedList = currentList.map((v) => (v.code === code ? updated : v));
                await env.CATALOG_KV.put("vouchers:all", JSON.stringify(updatedList));
              } catch (_) {}
            }
          }

          const syncToken = await issueVoucherSyncToken();
          await recordDeviceAudit({
            deviceId,
            platform: detectDevicePlatform(request, body.platform || ""),
            deviceName: deviceModel,
            accountType: "VOUCHER",
            accountRef: code,
            force: true,
          });
          return jsonRes({
            result: "SUCCESS",
            daysRemaining: voucher.durationDays || 30,
            expiresAt: updated.expiresAt,
            isReactivation: false,
            syncId: code,
            syncToken,
          }, 200, { "Cache-Control": "no-store" });
        } else if (voucher.status === "ACTIVE") {
          if (now >= voucher.expiresAt) {
            const expiredVoucher = { ...voucher, status: "EXPIRED" };
            if (env.DB) {
              await env.DB.prepare("UPDATE vouchers SET status = 'EXPIRED', data_json = ? WHERE code = ?")
                .bind(JSON.stringify(expiredVoucher), code).run();
            }
            if (env.CATALOG_KV) {
              await env.CATALOG_KV.delete("voucher:code:" + code);
              await env.CATALOG_KV.delete("voucher:device:" + deviceId);
              if (voucher.boundDeviceId) await env.CATALOG_KV.delete("voucher:device:" + voucher.boundDeviceId);
              if (voucher.boundPcDeviceId) await env.CATALOG_KV.delete("voucher:device:" + voucher.boundPcDeviceId);
              if (!env.DB) {
                try {
                  const currentList = await getOrBuildVouchersIndex(env);
                  const updatedList = currentList.filter((v) => v.code !== code);
                  await env.CATALOG_KV.put("vouchers:all", JSON.stringify(updatedList));
                } catch (_) {}
              }
            }
            return jsonRes({ result: "EXPIRED" });
          }

          const currentSlotId = isWindows ? (voucher.boundPcDeviceId || "") : (voucher.boundDeviceId || "");
          if (currentSlotId === deviceId || !currentSlotId) {
            const isNewSlotLink = !currentSlotId;
            const updated = {
              ...voucher,
              boundDeviceId: isWindows ? (voucher.boundDeviceId || "") : deviceId,
              deviceModel: isWindows ? (voucher.deviceModel || "") : (deviceModel || voucher.deviceModel || ""),
              boundPcDeviceId: isWindows ? deviceId : (voucher.boundPcDeviceId || ""),
              pcDeviceModel: isWindows ? (deviceModel || voucher.pcDeviceModel || "") : (voucher.pcDeviceModel || ""),
            };

            if (isNewSlotLink) {
              if (env.DB) {
                const slotGuardSql = isWindows
                  ? "AND (bound_pc_device_id = '' OR bound_pc_device_id IS NULL)"
                  : "AND (bound_device_id = '' OR bound_device_id IS NULL)";
                const dbRes = await env.DB.prepare(`
                  UPDATE vouchers SET bound_device_id = ?, bound_pc_device_id = ?, device_model = ?, pc_device_model = ?, data_json = ?
                  WHERE code = ? AND status = 'ACTIVE' ${slotGuardSql}
                `).bind(
                  updated.boundDeviceId,
                  updated.boundPcDeviceId,
                  updated.deviceModel,
                  updated.pcDeviceModel,
                  JSON.stringify(updated),
                  code
                ).run();
                if ((dbRes?.meta?.changes ?? 0) === 0) {
                  return jsonRes({ result: "BOUND_TO_ANOTHER_DEVICE" });
                }
              }
              if (env.CATALOG_KV) {
                await env.CATALOG_KV.put("voucher:code:" + code, JSON.stringify(updated));
                if (updated.boundDeviceId) await env.CATALOG_KV.put("voucher:device:" + updated.boundDeviceId, JSON.stringify(updated));
                if (updated.boundPcDeviceId) await env.CATALOG_KV.put("voucher:device:" + updated.boundPcDeviceId, JSON.stringify(updated));
                if (isWindows) {
                  try {
                    const linkedKey = "linked_pcs:" + code;
                    const existing = safeJsonParse(await env.CATALOG_KV.get(linkedKey), []);
                    const filtered = (Array.isArray(existing) ? existing : []).filter((x) => x && x.pcDeviceId !== deviceId);
                    filtered.unshift({
                      pcDeviceId: deviceId,
                      pcDeviceModel: deviceModel || "Windows PC",
                      unlockType: "VOUCHER",
                      role: "VIP_VOUCHER",
                      phoneModel: updated.deviceModel || "",
                      linkedAt: now,
                      lastActiveAt: now,
                    });
                    await env.CATALOG_KV.put(linkedKey, JSON.stringify(filtered.slice(0, 12)));
                  } catch (_) {}
                }
                if (!env.DB) {
                  try {
                    const currentList = await getOrBuildVouchersIndex(env);
                    const updatedList = currentList.map((v) => (v.code === code ? updated : v));
                    await env.CATALOG_KV.put("vouchers:all", JSON.stringify(updatedList));
                  } catch (_) {}
                }
              }
            } else if (env.CATALOG_KV) {
              await env.CATALOG_KV.put("voucher:device:" + deviceId, JSON.stringify(updated));
              if (isWindows) {
                try {
                  const linkedKey = "linked_pcs:" + code;
                  const existing = safeJsonParse(await env.CATALOG_KV.get(linkedKey), []);
                  const list = Array.isArray(existing) ? existing : [];
                  if (!list.some((x) => x && x.pcDeviceId === deviceId)) {
                    list.unshift({
                      pcDeviceId: deviceId,
                      pcDeviceModel: deviceModel || updated.pcDeviceModel || "Windows PC",
                      unlockType: "VOUCHER",
                      role: "VIP_VOUCHER",
                      phoneModel: updated.deviceModel || "",
                      linkedAt: now,
                      lastActiveAt: now,
                    });
                    await env.CATALOG_KV.put(linkedKey, JSON.stringify(list.slice(0, 12)));
                  }
                } catch (_) {}
              }
            }

            const daysRemaining = Math.max(1, Math.ceil((voucher.expiresAt - now) / (24 * 60 * 60 * 1000)));
            const syncToken = await issueVoucherSyncToken();
            await recordDeviceAudit({
              deviceId,
              platform: detectDevicePlatform(request, body.platform || ""),
              deviceName: deviceModel,
              accountType: "VOUCHER",
              accountRef: code,
              force: true,
            });
            return jsonRes({
              result: "SUCCESS",
              daysRemaining: daysRemaining,
              expiresAt: voucher.expiresAt,
              isReactivation: true,
              syncId: code,
              syncToken,
            }, 200, { "Cache-Control": "no-store" });
          } else {
            return jsonRes({ result: "BOUND_TO_ANOTHER_DEVICE" });
          }
        } else {
          return jsonRes({ result: "EXPIRED" });
        }
      } catch (err) {
        return jsonRes({ result: "ERROR", error: sanitizeError(err) }, 500);
      }
    }

    // GET /api/vouchers/check/:deviceId (Device: Check active voucher status on startup)
    if (pathname.startsWith("/api/vouchers/check/") && request.method === "GET") {
      if (await isRateLimitedGlobal("voucher_check", getClientIp(request), 30, 60_000)) {
        return jsonRes({ status: "VERIFICATION_FAILED", reason: "Rate limited" }, 429);
      }
      try {
        const deviceId = decodeURIComponent(pathname.substring("/api/vouchers/check/".length)).trim();
        if (!isValidDeviceId(deviceId)) {
          return jsonRes({ status: "REVOKED" }, 200, { "Cache-Control": "no-store" });
        }

        if (await isIpBanned(getClientIp(request), true) || await isDeviceRevoked(deviceId, true)) {
          return jsonRes({ status: "REVOKED" }, 200, { "Cache-Control": "no-store" });
        }

        let voucher = null;
        if (env.DB) {
          try {
            await ensureVoucherDualSlotSchema(env.DB);
            const row = await env.DB.prepare(
              "SELECT data_json FROM vouchers WHERE (bound_device_id = ? OR bound_pc_device_id = ?) AND status = 'ACTIVE'"
            ).bind(deviceId, deviceId).first();
            if (row && row.data_json) voucher = safeJsonParse(row.data_json, null);
          } catch (_) {}
        }
        if (!voucher && env.CATALOG_KV) {
          const raw = await env.CATALOG_KV.get("voucher:device:" + deviceId);
          voucher = safeJsonParse(raw, null);
        }

        if (!voucher) {
          return jsonRes({ status: "REVOKED" });
        }

        const now = Date.now();
        if (now >= voucher.expiresAt) {
          if (env.DB) {
            await env.DB.prepare("UPDATE vouchers SET status = 'EXPIRED' WHERE code = ?").bind(voucher.code).run();
          }
          if (env.CATALOG_KV) {
            await env.CATALOG_KV.delete("voucher:device:" + deviceId);
            if (voucher.boundDeviceId) await env.CATALOG_KV.delete("voucher:device:" + voucher.boundDeviceId);
            if (voucher.boundPcDeviceId) await env.CATALOG_KV.delete("voucher:device:" + voucher.boundPcDeviceId);
            await env.CATALOG_KV.delete("voucher:code:" + voucher.code);
          }
          return jsonRes({ status: "REVOKED" });
        }

        const syncHeader = (request.headers.get("X-Sync-Token") || "").trim();
        const codeHeader = (request.headers.get("X-Voucher-Code") || "").trim().toUpperCase();
        let hasPossessionProof = Boolean(codeHeader && voucher.code && codeHeader === voucher.code.toUpperCase());
        if (!hasPossessionProof && env.AUTH_SIGNING_SECRET && syncHeader) {
          const syncClaims = await verifySignedToken(syncHeader, env.AUTH_SIGNING_SECRET, "sync");
          if (syncClaims && syncClaims.sid === voucher.code && (syncClaims.did === deviceId || syncClaims.did === "*")) {
            hasPossessionProof = true;
          }
        }

        const syncToken = (hasPossessionProof && env.AUTH_SIGNING_SECRET)
          ? await issueSignedToken({
              typ: "sync",
              sid: voucher.code,
              did: deviceId,
              iat: now,
              exp: Math.max(now + 60_000, Math.min(now + SYNC_TOKEN_TTL_MS, voucher.expiresAt || (now + SYNC_TOKEN_TTL_MS))),
            }, env.AUTH_SIGNING_SECRET)
          : "";
        const rawCode = String(voucher.code || "");
        const maskedCode = rawCode.length > 6 ? `${rawCode.slice(0, 4)}****${rawCode.slice(-2)}` : "SH-****";
        const sanitizedVoucher = {
          code: hasPossessionProof ? voucher.code : maskedCode,
          label: hasPossessionProof ? (voucher.label || "") : "",
          status: voucher.status,
          durationDays: voucher.durationDays || 30,
          createdAt: voucher.createdAt || 0,
          activatedAt: voucher.activatedAt || 0,
          expiresAt: voucher.expiresAt || 0,
        };
        const headerDeviceName = (request.headers.get("X-Device-Name") || "").trim().slice(0, 80);
        const headerAppVer = (request.headers.get("X-App-Version") || "").trim().slice(0, 24);
        const fallbackModel = voucher.boundPcDeviceId === deviceId ? (voucher.pcDeviceModel || "") : (voucher.deviceModel || "");
        await recordDeviceAudit({
          deviceId,
          platform: detectDevicePlatform(request),
          deviceName: headerDeviceName || fallbackModel,
          appVersion: headerAppVer,
          accountType: "VOUCHER",
          accountRef: voucher.code,
          force: false,
        });
        return jsonRes({ status: "ACTIVE", voucher: sanitizedVoucher, syncToken }, 200, { "Cache-Control": "no-store" });
      } catch (err) {
        return jsonRes({ status: "VERIFICATION_FAILED", reason: sanitizeError(err) }, 500);
      }
    }

    // DELETE /api/vouchers/:code (Admin: Delete voucher)
    if (pathname.startsWith("/api/vouchers/") && request.method === "DELETE") {
      const auth = await requireAdminAuth();
      if (!auth.ok) return auth.response;
      try {
        const code = decodeURIComponent(pathname.substring("/api/vouchers/".length)).trim().toUpperCase();
        if (!code) {
          return jsonRes({ error: "Missing voucher code" }, 400);
        }

        let d1Voucher = null;
        if (env.DB) {
          try {
            const row = await env.DB.prepare("SELECT data_json FROM vouchers WHERE code = ?").bind(code).first();
            if (row && row.data_json) d1Voucher = safeJsonParse(row.data_json, null);
          } catch (_) {}
          await env.DB.prepare("DELETE FROM vouchers WHERE code = ?").bind(code).run();
        }

        if (env.CATALOG_KV) {
          const kvVoucher = safeJsonParse(await env.CATALOG_KV.get("voucher:code:" + code), null);
          const boundPhone = (kvVoucher && kvVoucher.boundDeviceId) || (d1Voucher && d1Voucher.boundDeviceId);
          const boundPc = (kvVoucher && kvVoucher.boundPcDeviceId) || (d1Voucher && d1Voucher.boundPcDeviceId);
          if (boundPhone) await env.CATALOG_KV.delete("voucher:device:" + boundPhone);
          if (boundPc) await env.CATALOG_KV.delete("voucher:device:" + boundPc);
          await env.CATALOG_KV.delete("voucher:code:" + code);
          await env.CATALOG_KV.delete("linked_pcs:" + code);
          if (!env.DB) {
            try {
              const currentList = await getOrBuildVouchersIndex(env);
              const updatedList = currentList.filter((v) => v.code !== code);
              await env.CATALOG_KV.put("vouchers:all", JSON.stringify(updatedList));
            } catch (_) {}
          }
        }

        return jsonRes({ ok: true });
      } catch (err) {
        return jsonRes({ error: sanitizeError(err) }, 500);
      }
    }

    // ─────────────────────────────────────────────────────────────
    // 6. STEAM-STYLE QR PAIRING & CLOUD SYNC (/api/pair & /api/sync)
    // ─────────────────────────────────────────────────────────────

    const sha256Hex = sha256HexGlobal;

    function randomTokenHex(bytesLen = 16) {
      const arr = new Uint8Array(bytesLen);
      crypto.getRandomValues(arr);
      return Array.from(arr).map((b) => b.toString(16).padStart(2, "0")).join("");
    }

    function randomShortCode() {
      const alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
      const arr = new Uint8Array(6);
      crypto.getRandomValues(arr);
      return Array.from(arr).map((b) => alphabet[b % alphabet.length]).join("");
    }

    const MAX_SYNC_BYTES = 128 * 1024; // 128 KB hard cap per user sync bundle

    // POST /api/pair/create (PC: Generates ephemeral 5-minute pairing QR + short code)
    if (pathname === "/api/pair/create" && request.method === "POST") {
      if (await isRateLimitedGlobal("pair_create", getClientIp(request), 10, 60_000)) {
        return jsonRes({ error: "RATE_LIMITED" }, 429);
      }
      try {
        if (!env.CATALOG_KV) {
          return jsonRes({ error: "KV storage unavailable" }, 503);
        }
        const body = await readJsonWithLimit(request, 16_384);
        const pcDeviceId = (body.pcDeviceId || "").trim();
        const pcDeviceModel = (body.pcDeviceModel || "Windows PC").trim();
        if (!isValidDeviceId(pcDeviceId)) {
          return jsonRes({ error: "Invalid pcDeviceId" }, 400);
        }
        if (await isIpBanned(getClientIp(request), true) || await isDeviceRevoked(pcDeviceId, true)) {
          return jsonRes({ error: "DEVICE_OR_IP_BANNED" }, 403);
        }

        const token = randomTokenHex(16);
        const pollSecret = randomTokenHex(16);
        let shortCode = "";
        for (let attempt = 0; attempt < 5; attempt++) {
          const candidate = randomShortCode();
          const exists = await env.CATALOG_KV.get("pair:code:" + candidate);
          if (!exists) {
            shortCode = candidate;
            break;
          }
        }
        if (!shortCode) {
          return jsonRes({ error: "PAIR_CODE_COLLISION_RETRY" }, 503);
        }

        const session = {
          token,
          pollSecret,
          shortCode,
          pcDeviceId,
          pcDeviceModel,
          status: "PENDING",
          createdAt: Date.now(),
        };

        await env.CATALOG_KV.put("pair:token:" + token, JSON.stringify(session), { expirationTtl: 300 });
        await env.CATALOG_KV.put("pair:code:" + shortCode, token, { expirationTtl: 300 });

        return jsonRes({
          ok: true,
          token,
          pollSecret,
          shortCode,
          expiresInSec: 300,
          qrPayload: `streamhub://pair?t=${token}`,
        });
      } catch (err) {
        return jsonRes({ error: sanitizeError(err) }, 500);
      }
    }

    // GET /api/pair/resolve?code=A7K9M2 (Phone: Resolves short 6-char code to token)
    if (pathname === "/api/pair/resolve" && request.method === "GET") {
      if (await isRateLimitedGlobal("pair_resolve", getClientIp(request), 12, 60_000)) {
        return jsonRes({ ok: false, error: "RATE_LIMITED" }, 429);
      }
      try {
        const code = (url.searchParams.get("code") || "").trim().toUpperCase().replace(/[^A-Z0-9]/g, "");
        if (!code || !env.CATALOG_KV) {
          return jsonRes({ ok: false, error: "INVALID_CODE" }, 400);
        }
        const token = await env.CATALOG_KV.get("pair:code:" + code);
        if (!token) {
          return jsonRes({ ok: false, error: "PAIR_SESSION_EXPIRED" }, 404);
        }
        return jsonRes({ ok: true, token });
      } catch (err) {
        return jsonRes({ ok: false, error: sanitizeError(err) }, 500);
      }
    }

    // POST /api/pair/approve (Phone: Scans QR or enters 6-char code to link & sync PC)
    if (pathname === "/api/pair/approve" && request.method === "POST") {
      if (await isRateLimitedGlobal("pair_approve", getClientIp(request), 12, 60_000)) {
        return jsonRes({ ok: false, error: "RATE_LIMITED" }, 429);
      }
      try {
        if (!env.CATALOG_KV) {
          return jsonRes({ ok: false, error: "KV storage unavailable" }, 503);
        }
        const body = await readJsonWithLimit(request, MAX_SYNC_BYTES + 16_384);
        let token = (body && typeof body.token === "string" ? body.token : "").trim();
        const shortCode = (body.shortCode || "").trim().toUpperCase().replace(/[^A-Z0-9]/g, "");
        const phoneDeviceId = (body.phoneDeviceId || "").trim();
        const phoneModel = (body.phoneModel || "Android Phone").trim();
        const unlockType = (body.unlockType || "").trim().toUpperCase();
        const voucherCode = (body.voucherCode || "").trim().toUpperCase();
        const syncPayload = body.syncPayload || null;

        if (!token && shortCode) {
          token = (await env.CATALOG_KV.get("pair:code:" + shortCode)) || "";
        }
        if (!token || !isValidDeviceId(phoneDeviceId)) {
          return jsonRes({ ok: false, error: "INVALID_OR_EXPIRED_SESSION" }, 400);
        }
        const approveBearer = getBearerToken(request);
        const approveAdminClaims = env.AUTH_SIGNING_SECRET && approveBearer
          ? await verifySignedToken(approveBearer, env.AUTH_SIGNING_SECRET, "admin")
          : null;
        const approveSyncHdr = (request.headers.get("X-Sync-Token") || "").trim();
        const approveSyncClaims = env.AUTH_SIGNING_SECRET && approveSyncHdr
          ? await verifySignedToken(approveSyncHdr, env.AUTH_SIGNING_SECRET, "sync")
          : null;
        const isOwnerCaller = Boolean(
          (approveAdminClaims && !(await isSessionTokenRevoked(phoneDeviceId, approveAdminClaims.iat))) ||
          (approveSyncClaims && typeof approveSyncClaims.sid === "string" && approveSyncClaims.sid.startsWith("owner_") &&
            !(await isSessionTokenRevoked(phoneDeviceId, approveSyncClaims.iat)))
        );
        if ((!isOwnerCaller && await isIpBanned(getClientIp(request), true)) || await isDeviceRevoked(phoneDeviceId, true)) {
          return jsonRes({ ok: false, error: "DEVICE_OR_IP_BANNED" }, 403);
        }

        const rawSession = await env.CATALOG_KV.get("pair:token:" + token);
        if (!rawSession) {
          return jsonRes({ ok: false, error: "PAIR_SESSION_EXPIRED" }, 404);
        }

        const session = safeJsonParse(rawSession, null);
        if (!session || session.status !== "PENDING") {
          return jsonRes({ ok: false, error: "PAIR_SESSION_ALREADY_USED" }, 409);
        }
        if (!isValidDeviceId(session.pcDeviceId) || await isDeviceRevoked(session.pcDeviceId, true)) {
          return jsonRes({ ok: false, error: "PC_DEVICE_BANNED" }, 403);
        }

        let grant = null;
        let syncId = "";
        let linkedRole = "";
        const now = Date.now();

        if (unlockType === "VOUCHER") {
          if (!voucherCode) {
            return jsonRes({ ok: false, error: "MISSING_VOUCHER_CODE" }, 403);
          }
          if (env.AUTH_SIGNING_SECRET) {
            const syncHeader = (request.headers.get("X-Sync-Token") || "").trim();
            const syncClaims = await verifySignedToken(syncHeader, env.AUTH_SIGNING_SECRET, "sync");
            if (!syncClaims || syncClaims.sid !== voucherCode || (syncClaims.did !== phoneDeviceId && syncClaims.did !== "*") ||
                await isSessionTokenRevoked(phoneDeviceId, syncClaims.iat)) {
              return jsonRes({ ok: false, error: "UNAUTHORIZED_VOUCHER_PROOF" }, 403);
            }
          }
          let voucher = null;
          if (env.DB) {
            await ensureVoucherDualSlotSchema(env.DB);
            const row = await env.DB.prepare("SELECT data_json FROM vouchers WHERE code = ?").bind(voucherCode).first();
            if (row && row.data_json) voucher = safeJsonParse(row.data_json, null);
          }
          if (!voucher) {
            voucher = safeJsonParse(await env.CATALOG_KV.get("voucher:code:" + voucherCode), null);
          }

          if (!voucher || voucher.status !== "ACTIVE" || now >= voucher.expiresAt) {
            return jsonRes({ ok: false, error: "VOUCHER_INACTIVE_OR_EXPIRED" }, 403);
          }
          if (voucher.boundDeviceId !== phoneDeviceId) {
            return jsonRes({ ok: false, error: "PHONE_NOT_BOUND_TO_VOUCHER" }, 403);
          }
          if (voucher.boundPcDeviceId && voucher.boundPcDeviceId !== session.pcDeviceId) {
            return jsonRes({ ok: false, error: "BOUND_TO_ANOTHER_PC" }, 403);
          }

          const updatedVoucher = {
            ...voucher,
            boundDeviceId: voucher.boundDeviceId || phoneDeviceId,
            deviceModel: voucher.deviceModel || phoneModel,
            boundPcDeviceId: session.pcDeviceId,
            pcDeviceModel: session.pcDeviceModel,
          };

          if (env.DB) {
            const dbRes = await env.DB.prepare(
              "UPDATE vouchers SET bound_device_id = ?, bound_pc_device_id = ?, device_model = ?, pc_device_model = ?, data_json = ? WHERE code = ? AND status = 'ACTIVE' AND (bound_pc_device_id = '' OR bound_pc_device_id IS NULL OR bound_pc_device_id = ?)"
            ).bind(
              updatedVoucher.boundDeviceId,
              updatedVoucher.boundPcDeviceId,
              updatedVoucher.deviceModel,
              updatedVoucher.pcDeviceModel,
              JSON.stringify(updatedVoucher),
              voucherCode,
              session.pcDeviceId
            ).run();
            if ((dbRes?.meta?.changes ?? 0) === 0) {
              return jsonRes({ ok: false, error: "BOUND_TO_ANOTHER_PC" }, 403);
            }
          }
          await env.CATALOG_KV.put("voucher:code:" + voucherCode, JSON.stringify(updatedVoucher));
          await env.CATALOG_KV.put("voucher:device:" + updatedVoucher.boundDeviceId, JSON.stringify(updatedVoucher));
          await env.CATALOG_KV.put("voucher:device:" + session.pcDeviceId, JSON.stringify(updatedVoucher));

          const daysRemaining = Math.max(1, Math.ceil((voucher.expiresAt - now) / (24 * 60 * 60 * 1000)));
          syncId = voucherCode;
          linkedRole = "VIP_VOUCHER";
          const pcSyncToken = env.AUTH_SIGNING_SECRET
            ? await issueSignedToken({
                typ: "sync",
                sid: syncId,
                did: session.pcDeviceId,
                iat: now,
                exp: Math.max(now + 60_000, Math.min(now + SYNC_TOKEN_TTL_MS, voucher.expiresAt || (now + SYNC_TOKEN_TTL_MS))),
              }, env.AUTH_SIGNING_SECRET)
            : "";
          grant = {
            unlockType: "VOUCHER",
            voucherCode: voucherCode,
            expiresAt: voucher.expiresAt,
            daysRemaining,
            isAdmin: false,
            syncId,
            syncToken: pcSyncToken,
          };
        } else if (unlockType === "PERMANENT") {
          if (!env.AUTH_SIGNING_SECRET) {
            return jsonRes({ ok: false, error: "SERVER_AUTH_NOT_CONFIGURED" }, 503);
          }
          const adminValid = Boolean(
            approveAdminClaims &&
            (approveAdminClaims.did === "*" || approveAdminClaims.did === phoneDeviceId) &&
            !(await isSessionTokenRevoked(phoneDeviceId, approveAdminClaims.iat))
          );
          const syncValid = Boolean(
            approveSyncClaims &&
            (approveSyncClaims.did === phoneDeviceId || approveSyncClaims.did === "*") &&
            typeof approveSyncClaims.sid === "string" &&
            !(await isSessionTokenRevoked(phoneDeviceId, approveSyncClaims.iat))
          );

          const isOwnerByAdmin = adminValid;
          const isOwnerBySync = !isOwnerByAdmin && syncValid && approveSyncClaims.sid.startsWith("owner_");
          const isOwner = isOwnerByAdmin || isOwnerBySync;
          const isVip = !isOwner && syncValid && approveSyncClaims.sid.startsWith("vip_perm_");
          if (!isOwner && !isVip) {
            return jsonRes({ ok: false, error: "UNAUTHORIZED_PERMANENT_PROOF" }, 403);
          }

          if (!isOwner) {
            const capCheck = await checkVipDeviceCap(session.pcDeviceId);
            if (!capCheck.allowed) {
              return jsonRes({ ok: false, error: `VIP_DEVICE_LIMIT_REACHED (max ${capCheck.maxDevices})` }, 403);
            }
          }

          syncId = isOwner
            ? "owner_" + (await sha256HexGlobal(`${env.AUTH_SIGNING_SECRET}:owner_sync`)).slice(0, 20)
            : approveSyncClaims.sid;
          linkedRole = isOwner ? "OWNER" : "VIP_PERMANENT";
          const pcSyncToken = await issueSignedToken(
            { typ: "sync", sid: syncId, did: session.pcDeviceId, iat: now, exp: now + SYNC_TOKEN_TTL_MS },
            env.AUTH_SIGNING_SECRET
          );
          const pcAdminToken = isOwnerByAdmin
            ? await issueSignedToken({ typ: "admin", role: "OWNER", did: session.pcDeviceId, jti: crypto.randomUUID(), iat: now, exp: now + ADMIN_TOKEN_TTL_MS }, env.AUTH_SIGNING_SECRET)
            : "";

          grant = {
            unlockType: "PERMANENT",
            voucherCode: "",
            expiresAt: 0,
            daysRemaining: -1,
            isAdmin: isOwnerByAdmin,
            syncId,
            syncToken: pcSyncToken,
            adminToken: pcAdminToken,
          };
        } else {
          return jsonRes({ ok: false, error: "UNSUPPORTED_UNLOCK_TYPE" }, 400);
        }

        // Seed size-capped cloud sync only when no existing snapshot exists (never clobber newer D1 state)
        if (syncPayload && syncId) {
          const syncEnvelope = {
            updatedAt: now,
            devices: [phoneDeviceId, session.pcDeviceId],
            payload: syncPayload,
          };
          const serialized = JSON.stringify(syncEnvelope);
          if (TEXT_ENCODER.encode(serialized).length <= MAX_SYNC_BYTES) {
            if (env.DB) {
              if (!_syncSchemaEnsured) {
                await env.DB.prepare(
                  "CREATE TABLE IF NOT EXISTS user_sync (sync_id TEXT PRIMARY KEY, data_json TEXT NOT NULL, updated_at INTEGER NOT NULL)"
                ).run();
                _syncSchemaEnsured = true;
              }
              await env.DB.prepare(
                "INSERT OR IGNORE INTO user_sync (sync_id, data_json, updated_at) VALUES (?, ?, ?)"
              ).bind(syncId, serialized, now).run();
            } else if (!(await env.CATALOG_KV.get("user_sync:" + syncId))) {
              await env.CATALOG_KV.put("user_sync:" + syncId, serialized);
            }
          }
        }

        const approvedSession = {
          ...session,
          status: "APPROVED",
          approvedAt: now,
          grant,
          syncPayload,
        };
        await env.CATALOG_KV.put("pair:token:" + token, JSON.stringify(approvedSession), { expirationTtl: 60 });

        if (env.CATALOG_KV && syncId && session.pcDeviceId) {
          const linkedKey = "linked_pcs:" + syncId;
          const existingList = safeJsonParse(await env.CATALOG_KV.get(linkedKey), []);
          const safeList = Array.isArray(existingList) ? existingList : [];
          const prev = safeList.find((x) => x && x.pcDeviceId === session.pcDeviceId);
          const updatedEntry = {
            pcDeviceId: session.pcDeviceId,
            pcDeviceModel: session.pcDeviceModel || "Windows PC",
            unlockType,
            role: linkedRole || (unlockType === "VOUCHER" ? "VIP_VOUCHER" : "VIP_PERMANENT"),
            phoneDeviceId,
            phoneModel,
            linkedAt: prev?.linkedAt || now,
            lastActiveAt: now,
          };
          const merged = [updatedEntry, ...safeList.filter((x) => x && x.pcDeviceId !== session.pcDeviceId)].slice(0, 10);
          await env.CATALOG_KV.put(linkedKey, JSON.stringify(merged));
        }

        await recordDeviceAudit({
          deviceId: session.pcDeviceId,
          platform: "WINDOWS",
          accountType: syncId.startsWith("owner_") ? "OWNER" : (syncId.startsWith("vip_perm_") ? "VIP" : "VOUCHER"),
          accountRef: syncId.startsWith("owner_") ? "owner" : (syncId.startsWith("vip_perm_") ? "vip_perm" : syncId),
          force: true,
        });
        return jsonRes({ ok: true, pcDeviceModel: session.pcDeviceModel, syncId });
      } catch (err) {
        if (err && err.status === 413) {
          return jsonRes({ ok: false, error: "PAYLOAD_TOO_LARGE" }, 413);
        }
        return jsonRes({ ok: false, error: sanitizeError(err) }, 500);
      }
    }

    // GET /api/pair/poll?t=<token>&s=<pollSecret> (PC: Polls for Mobile QR Approval)
    if (pathname === "/api/pair/poll" && request.method === "GET") {
      if (await isRateLimitedGlobal("pair_poll", getClientIp(request), 60, 60_000)) {
        return jsonRes({ status: "RATE_LIMITED" }, 429);
      }
      try {
        if (!env.CATALOG_KV) {
          return jsonRes({ status: "EXPIRED" });
        }
        const token = (url.searchParams.get("t") || "").trim();
        const secret = (url.searchParams.get("s") || "").trim();
        if (!token || !secret) {
          return jsonRes({ status: "EXPIRED" });
        }

        const raw = await env.CATALOG_KV.get("pair:token:" + token);
        if (!raw) {
          return jsonRes({ status: "EXPIRED" });
        }

        const session = safeJsonParse(raw, null);
        if (!session || !(await timingSafeEqualStr(session.pollSecret || "", secret))) {
          return jsonRes({ status: "UNAUTHORIZED" }, 403);
        }

        if (session.status !== "APPROVED") {
          return jsonRes({ status: "PENDING" });
        }

        // One-time atomic consume: delete ephemeral session immediately
        await env.CATALOG_KV.delete("pair:token:" + token);
        if (session.shortCode) await env.CATALOG_KV.delete("pair:code:" + session.shortCode);

        return jsonRes({
          status: "APPROVED",
          grant: session.grant,
          syncPayload: session.syncPayload || null,
        });
      } catch (err) {
        return jsonRes({ status: "ERROR", error: sanitizeError(err) }, 500);
      }
    }

    // Helper: authorize Linked PC Session management via Owner Bearer token or X-Sync-Token
    async function resolveLinkedSyncContext() {
      if (!env.AUTH_SIGNING_SECRET) return null;
      const bearer = getBearerToken(request);
      const syncHeader = (request.headers.get("X-Sync-Token") || "").trim();
      const reqDevId = (request.headers.get("X-Device-Id") || "").trim();
      if (bearer) {
        const adminClaims = await verifySignedToken(bearer, env.AUTH_SIGNING_SECRET, "admin");
        if (adminClaims) {
          const checkDev = (typeof adminClaims.did === "string" && adminClaims.did !== "*") ? adminClaims.did : reqDevId;
          if (checkDev && (await isDeviceRevoked(checkDev) || await isSessionTokenRevoked(checkDev, adminClaims.iat))) return null;
          const ownerSyncId = "owner_" + (await sha256HexGlobal(`${env.AUTH_SIGNING_SECRET}:owner_sync`)).slice(0, 20);
          return { syncId: ownerSyncId, isOwner: true, callerDid: checkDev || "" };
        }
      }
      if (syncHeader) {
        const syncClaims = await verifySignedToken(syncHeader, env.AUTH_SIGNING_SECRET, "sync");
        if (syncClaims && typeof syncClaims.sid === "string" && syncClaims.sid) {
          const checkDev = (typeof syncClaims.did === "string" && syncClaims.did !== "*") ? syncClaims.did : reqDevId;
          if (checkDev && (await isDeviceRevoked(checkDev) || await isSessionTokenRevoked(checkDev, syncClaims.iat))) return null;
          return { syncId: syncClaims.sid, isOwner: syncClaims.sid.startsWith("owner_"), callerDid: checkDev || "" };
        }
      }
      return null;
    }

    // GET /api/pair/sessions (Lists linked Windows PCs for this account / voucher)
    if (pathname === "/api/pair/sessions" && request.method === "GET") {
      try {
        if (!env.CATALOG_KV) return jsonRes({ ok: true, sessions: [] });
        const ctxAuth = await resolveLinkedSyncContext();
        if (!ctxAuth) return jsonRes({ ok: false, error: "UNAUTHORIZED" }, 401);

        const rawList = safeJsonParse(await env.CATALOG_KV.get("linked_pcs:" + ctxAuth.syncId), []);
        const sessions = (Array.isArray(rawList) ? rawList : [])
          .filter((x) => x && x.pcDeviceId)
          .sort((a, b) => (b.lastActiveAt || 0) - (a.lastActiveAt || 0));
        return jsonRes({ ok: true, syncId: ctxAuth.syncId, sessions });
      } catch (err) {
        return jsonRes({ ok: false, error: sanitizeError(err) }, 500);
      }
    }

    // DELETE /api/pair/sessions/:pcDeviceId (Terminate one linked PC or "all" PCs)
    if (pathname.startsWith("/api/pair/sessions/") && request.method === "DELETE") {
      try {
        if (!env.CATALOG_KV) return jsonRes({ ok: false, error: "KV_UNAVAILABLE" }, 500);
        const ctxAuth = await resolveLinkedSyncContext();
        if (!ctxAuth) return jsonRes({ ok: false, error: "UNAUTHORIZED" }, 401);

        const targetId = decodeURIComponent(pathname.substring("/api/pair/sessions/".length)).trim();
        if (!targetId) return jsonRes({ ok: false, error: "MISSING_DEVICE_ID" }, 400);

        const linkedKey = "linked_pcs:" + ctxAuth.syncId;
        const existingList = safeJsonParse(await env.CATALOG_KV.get(linkedKey), []);
        const safeList = Array.isArray(existingList) ? existingList : [];

        const revokeAll = targetId.toLowerCase() === "all";
        if (!revokeAll) {
          const isLinkedTarget = safeList.some((x) => x && x.pcDeviceId === targetId);
          const isSelfTarget = Boolean(ctxAuth.callerDid && ctxAuth.callerDid === targetId);
          if (!isLinkedTarget && !isSelfTarget) {
            return jsonRes({ ok: false, error: "FORBIDDEN_SESSION_TARGET" }, 403);
          }
        }
        const toRevoke = revokeAll
          ? safeList.map((x) => x && x.pcDeviceId).filter(Boolean)
          : [targetId];

        const revokeCutoff = String(Date.now());
        for (const revId of toRevoke) {
          await env.CATALOG_KV.put("session_revoked_before:" + revId, revokeCutoff, { expirationTtl: Math.floor(SYNC_TOKEN_TTL_MS / 1000) });
          if (ctxAuth.syncId.startsWith("SH-")) {
            await env.CATALOG_KV.delete("voucher:device:" + revId);
          }
        }

        const remaining = revokeAll
          ? []
          : safeList.filter((x) => x && x.pcDeviceId !== targetId);
        await env.CATALOG_KV.put(linkedKey, JSON.stringify(remaining));

        if (ctxAuth.syncId.startsWith("SH-")) {
          const vCode = ctxAuth.syncId.toUpperCase();
          let voucher = null;
          if (env.DB) {
            await ensureVoucherDualSlotSchema(env.DB);
            const row = await env.DB.prepare("SELECT data_json FROM vouchers WHERE code = ?").bind(vCode).first();
            if (row && row.data_json) voucher = safeJsonParse(row.data_json, null);
          }
          if (!voucher) {
            voucher = safeJsonParse(await env.CATALOG_KV.get("voucher:code:" + vCode), null);
          }
          if (voucher && (revokeAll || voucher.boundPcDeviceId === targetId)) {
            const updatedVoucher = { ...voucher, boundPcDeviceId: "", pcDeviceModel: "" };
            if (env.DB) {
              await env.DB.prepare("UPDATE vouchers SET bound_pc_device_id = '', pc_device_model = '', data_json = ? WHERE code = ?")
                .bind(JSON.stringify(updatedVoucher), vCode).run();
            }
            await env.CATALOG_KV.put("voucher:code:" + vCode, JSON.stringify(updatedVoucher));
            if (updatedVoucher.boundDeviceId) {
              await env.CATALOG_KV.put("voucher:device:" + updatedVoucher.boundDeviceId, JSON.stringify(updatedVoucher));
            }
          }
        }

        return jsonRes({ ok: true, revokedCount: toRevoke.length, remainingCount: remaining.length });
      } catch (err) {
        return jsonRes({ ok: false, error: sanitizeError(err) }, 500);
      }
    }

    // GET /api/pair/session-check?deviceId=... (PC/Phone checks if banned/revoked & updates lastActiveAt)
    if (pathname === "/api/pair/session-check" && request.method === "GET") {
      try {
        const devId = (url.searchParams.get("deviceId") || "").trim();
        if (!isValidDeviceId(devId)) return jsonRes({ active: false, status: "REVOKED" }, 400);

        const bearer = getBearerToken(request);
        const syncHeader = (request.headers.get("X-Sync-Token") || "").trim();
        let ownerExempt = false;
        let ctxAuth = await resolveLinkedSyncContext();
        let refreshedSyncToken = "";

        if (!ctxAuth && env.AUTH_SIGNING_SECRET && (bearer || syncHeader)) {
          const expAdmin = bearer ? await verifySignedTokenAllowExpired(bearer, env.AUTH_SIGNING_SECRET, "admin") : null;
          if (expAdmin && expAdmin.payload && (!expAdmin.expired || (Date.now() - Number(expAdmin.payload.exp || 0)) <= MAX_REFRESH_GRACE_MS)) {
            const p = expAdmin.payload;
            const checkDev = (typeof p.did === "string" && p.did !== "*") ? p.did : devId;
            if (!await isSessionTokenRevoked(checkDev, p.iat) && !await isDeviceRevoked(checkDev, true)) {
              const ownerSyncId = "owner_" + (await sha256HexGlobal(`${env.AUTH_SIGNING_SECRET}:owner_sync`)).slice(0, 20);
              ctxAuth = { syncId: ownerSyncId, isOwner: true, callerDid: checkDev };
            }
          }
          if (!ctxAuth && syncHeader) {
            const expSync = await verifySignedTokenAllowExpired(syncHeader, env.AUTH_SIGNING_SECRET, "sync");
            if (expSync && expSync.payload && typeof expSync.payload.sid === "string" && (!expSync.expired || (Date.now() - Number(expSync.payload.exp || 0)) <= MAX_REFRESH_GRACE_MS)) {
              const p = expSync.payload;
              const checkDev = (typeof p.did === "string" && p.did !== "*") ? p.did : devId;
              const isPermanentSid = p.sid.startsWith("owner_") || p.sid.startsWith("vip_perm_");
              const notRevoked = !await isSessionTokenRevoked(checkDev, p.iat) && !await isDeviceRevoked(checkDev, true);
              if (notRevoked) {
                let validSid = isPermanentSid;
                let refreshedVoucherExp = 0;
                if (!validSid && p.sid.toUpperCase().startsWith("SH-")) {
                  const nowCheck = Date.now();
                  let vObj = null;
                  if (env.DB) {
                    try {
                      await ensureVoucherDualSlotSchema(env.DB);
                      const vRow = await env.DB.prepare(
                        "SELECT data_json FROM vouchers WHERE code = ? AND status = 'ACTIVE' AND (bound_device_id = ? OR bound_pc_device_id = ?)"
                      ).bind(p.sid.toUpperCase(), checkDev, checkDev).first();
                      if (vRow && vRow.data_json) vObj = safeJsonParse(vRow.data_json, null);
                    } catch (_) {}
                  }
                  if (!vObj && env.CATALOG_KV) {
                    const rawV = await env.CATALOG_KV.get("voucher:device:" + checkDev);
                    const parsedV = safeJsonParse(rawV, null);
                    if (parsedV && parsedV.code && parsedV.code.toUpperCase() === p.sid.toUpperCase()) vObj = parsedV;
                  }
                  if (vObj && (!vObj.expiresAt || nowCheck < vObj.expiresAt)) {
                    validSid = true;
                    if (typeof vObj.expiresAt === "number" && vObj.expiresAt > 0) {
                      refreshedVoucherExp = vObj.expiresAt;
                    }
                  }
                }
                if (validSid) {
                  ctxAuth = { syncId: p.sid, isOwner: p.sid.startsWith("owner_"), callerDid: checkDev };
                  const now = Date.now();
                  const refreshedExp = refreshedVoucherExp > 0
                    ? Math.max(now + 60_000, Math.min(now + SYNC_TOKEN_TTL_MS, refreshedVoucherExp))
                    : now + SYNC_TOKEN_TTL_MS;
                  refreshedSyncToken = await issueSignedToken(
                    { typ: "sync", sid: p.sid, did: checkDev, iat: now, exp: refreshedExp },
                    env.AUTH_SIGNING_SECRET
                  );
                }
              }
            }
          }
        }

        if (ctxAuth && ctxAuth.isOwner) ownerExempt = true;

        if ((!ownerExempt && await isIpBanned(getClientIp(request), true)) || await isDeviceRevoked(devId, true)) {
          return jsonRes({ active: false, status: "REVOKED" });
        }

        if (env.CATALOG_KV) {
          const hasAuthHeaders = Boolean(bearer || syncHeader);
          if (hasAuthHeaders && !ctxAuth) {
            return jsonRes({ active: false, status: "REVOKED" });
          }
          if (ctxAuth) {
            const linkedKey = "linked_pcs:" + ctxAuth.syncId;
            const existingList = safeJsonParse(await env.CATALOG_KV.get(linkedKey), []);
            if (Array.isArray(existingList)) {
              const idx = existingList.findIndex((x) => x && x.pcDeviceId === devId);
              if (idx >= 0 && Date.now() - (existingList[idx].lastActiveAt || 0) > 30 * 60_000) {
                existingList[idx] = { ...existingList[idx], lastActiveAt: Date.now() };
                await env.CATALOG_KV.put(linkedKey, JSON.stringify(existingList));
              }
            }
          }
        }

        if (ctxAuth && ctxAuth.syncId) {
          const sid = ctxAuth.syncId;
          await recordDeviceAudit({
            deviceId: devId,
            platform: detectDevicePlatform(request),
            accountType: sid.startsWith("owner_") ? "OWNER" : (sid.startsWith("vip_perm_") ? "VIP" : "VOUCHER"),
            accountRef: sid.startsWith("owner_") ? "owner" : (sid.startsWith("vip_perm_") ? "vip_perm" : sid),
            force: false,
          });
        }

        return jsonRes(refreshedSyncToken
          ? { active: true, status: "ACTIVE", syncToken: refreshedSyncToken }
          : { active: true, status: "ACTIVE" });
      } catch (_) {
        return jsonRes({ active: true, status: "ACTIVE" });
      }
    }

    // GET /api/search/trending (Global dynamic top 10 community searches — shared across ALL Phone & PC devices)
    if (pathname === "/api/search/trending" && request.method === "GET") {
      if (requireAuthForMedia) {
        const trAuth = await verifyAnySessionAuth();
        if (!trAuth.ok) return jsonRes({ error: trAuth.error }, trAuth.status);
      }
      if (await isRateLimitedGlobal("search_trending", getClientIp(request), 60, 60_000)) {
        return jsonRes({ error: "RATE_LIMITED" }, 429);
      }
      try {
        if (env.CATALOG_KV) {
          const cached = await env.CATALOG_KV.get("search:trending:top10");
          if (cached) {
            return new Response(cached, {
              status: 200,
              headers: { ...corsHeaders, "Content-Type": "application/json", "Cache-Control": "private, max-age=60" },
            });
          }
        }

        let terms = [];
        if (env.DB) {
          if (!_searchSchemaEnsured) {
            await env.DB.prepare(
              "CREATE TABLE IF NOT EXISTS search_trends (term TEXT PRIMARY KEY, hits INTEGER NOT NULL DEFAULT 1, updated_at INTEGER NOT NULL)"
            ).run();
            _searchSchemaEnsured = true;
          }
          const { results } = await env.DB.prepare(
            "SELECT term, hits FROM search_trends ORDER BY hits DESC, updated_at DESC LIMIT 10"
          ).all();
          if (Array.isArray(results)) {
            terms = results.map((r) => r.term).filter(Boolean);
          }
        }

        const payload = JSON.stringify({ ok: true, terms });
        if (env.CATALOG_KV && terms.length > 0) {
          await env.CATALOG_KV.put("search:trending:top10", payload, { expirationTtl: 300 });
        }
        return new Response(payload, {
          status: 200,
          headers: { ...corsHeaders, "Content-Type": "application/json", "Cache-Control": "private, max-age=60" },
        });
      } catch (_) {
        return jsonRes({ ok: true, terms: [] });
      }
    }

    // POST /api/search/track (Records search terms in D1 SQLite — 100k free writes/day, 0 KV burn)
    if (pathname === "/api/search/track" && request.method === "POST") {
      if (requireAuthForMedia) {
        const stAuth = await verifyAnySessionAuth();
        if (!stAuth.ok) return jsonRes({ error: stAuth.error }, stAuth.status);
      }
      if (await isRateLimitedGlobal("search_track", getClientIp(request), 30, 60_000)) {
        return jsonRes({ ok: true, skipped: true });
      }
      try {
        const body = await readJsonWithLimit(request, 4096);
        const rawTerm = (body.query || "").trim().replace(/\s+/g, " ");
        if (rawTerm.length < 2 || rawTerm.length > 80 || rawTerm.startsWith("#")) {
          return jsonRes({ ok: true, skipped: true });
        }

        if (env.DB) {
          const now = Date.now();
          if (!_searchSchemaEnsured) {
            await env.DB.prepare(
              "CREATE TABLE IF NOT EXISTS search_trends (term TEXT PRIMARY KEY, hits INTEGER NOT NULL DEFAULT 1, updated_at INTEGER NOT NULL)"
            ).run();
            _searchSchemaEnsured = true;
          }
          await env.DB.prepare(
            "INSERT INTO search_trends (term, hits, updated_at) VALUES (?, 1, ?) ON CONFLICT(term) DO UPDATE SET hits = hits + 1, updated_at = excluded.updated_at"
          ).bind(rawTerm, now).run();
          if (Math.random() < 0.05 && ctx && typeof ctx.waitUntil === "function") {
            const pruneCutoff = now - 90 * 24 * 60 * 60 * 1000;
            ctx.waitUntil(
              env.DB.prepare("DELETE FROM search_trends WHERE updated_at < ?").bind(pruneCutoff).run().catch(() => {})
            );
          }
        }
        return jsonRes({ ok: true });
      } catch (err) {
        return jsonRes({ ok: false, error: sanitizeError(err) }, 200);
      }
    }

    // GET & PUT /api/sync/:syncId (Synced Profile, My List, History & Recent Searches between Bound Phone & PC)
    if (pathname.startsWith("/api/sync/")) {
      if (!env.CATALOG_KV) {
        return jsonRes({ error: "KV storage unavailable" }, 503);
      }
      const syncId = decodeURIComponent(pathname.substring("/api/sync/".length)).trim();
      const deviceId = (request.headers.get("X-Device-Id") || "").trim();
      const syncToken = (request.headers.get("X-Sync-Token") || "").trim();
      const bearer = getBearerToken(request);

      if (!syncId || !isValidDeviceId(deviceId)) {
        return jsonRes({ error: "Missing or invalid syncId/deviceId" }, 400);
      }
      if (!syncId.startsWith("owner_") && !syncId.startsWith("vip_perm_") && !syncId.startsWith("SH-")) {
        return jsonRes({ error: "Invalid syncId" }, 403);
      }

      const now = Date.now();
      if (!syncId.startsWith("owner_") && await isIpBanned(getClientIp(request), true)) {
        return jsonRes({ error: "IP_BANNED" }, 403);
      }
      if (await isDeviceRevoked(deviceId, true)) {
        return jsonRes({ error: "SESSION_REVOKED" }, 403);
      }

      let isAuthorized = false;

      if (env.AUTH_SIGNING_SECRET) {
        const syncClaims = await verifySignedToken(syncToken, env.AUTH_SIGNING_SECRET, "sync");
        if (syncClaims && syncClaims.sid === syncId && (syncClaims.did === deviceId || syncClaims.did === "*") && !(await isSessionTokenRevoked(deviceId, syncClaims.iat))) {
          isAuthorized = true;
        }
        if (!isAuthorized && syncId.startsWith("owner_") && bearer) {
          const adminClaims = await verifySignedToken(bearer, env.AUTH_SIGNING_SECRET, "admin");
          if (adminClaims && !(await isSessionTokenRevoked(deviceId, adminClaims.iat))) isAuthorized = true;
        }
      }

      if (syncId.startsWith("SH-")) {
        let voucher = null;
        if (env.DB) {
          await ensureVoucherDualSlotSchema(env.DB);
          const row = await env.DB.prepare("SELECT data_json FROM vouchers WHERE code = ?").bind(syncId.toUpperCase()).first();
          if (row && row.data_json) voucher = safeJsonParse(row.data_json, null);
        }
        if (!voucher) {
          voucher = safeJsonParse(await env.CATALOG_KV.get("voucher:code:" + syncId.toUpperCase()), null);
        }
        const voucherValid = Boolean(
          voucher &&
          voucher.status === "ACTIVE" &&
          (!voucher.expiresAt || now < voucher.expiresAt) &&
          (voucher.boundDeviceId === deviceId || voucher.boundPcDeviceId === deviceId)
        );
        if (!voucherValid) {
          isAuthorized = false;
        } else if (!env.AUTH_SIGNING_SECRET) {
          isAuthorized = true;
        }
      }

      if (!isAuthorized) {
        return jsonRes({ error: "Unauthorized sync session" }, 403);
      }

      await recordDeviceAudit({
        deviceId,
        platform: detectDevicePlatform(request),
        accountType: syncId.startsWith("owner_") ? "OWNER" : (syncId.startsWith("vip_perm_") ? "VIP" : "VOUCHER"),
        accountRef: syncId.startsWith("owner_") ? "owner" : (syncId.startsWith("vip_perm_") ? "vip_perm" : syncId),
        force: false,
      });

      if (env.DB && !_syncSchemaEnsured) {
        await env.DB.prepare(
          "CREATE TABLE IF NOT EXISTS user_sync (sync_id TEXT PRIMARY KEY, data_json TEXT NOT NULL, updated_at INTEGER NOT NULL)"
        ).run();
        _syncSchemaEnsured = true;
      }

      if (request.method === "GET") {
        let raw = null;
        if (env.DB) {
          const row = await env.DB.prepare("SELECT data_json FROM user_sync WHERE sync_id = ?").bind(syncId).first();
          if (row && row.data_json) {
            raw = row.data_json;
          } else if (env.CATALOG_KV) {
            // One-time seamless migration from KV -> D1
            raw = await env.CATALOG_KV.get("user_sync:" + syncId);
            if (raw) {
              const migrated = safeJsonParse(raw, null);
              await env.DB.prepare(
                "INSERT OR IGNORE INTO user_sync (sync_id, data_json, updated_at) VALUES (?, ?, ?)"
              ).bind(syncId, raw, migrated?.updatedAt || Date.now()).run();
            }
          }
        } else if (env.CATALOG_KV) {
          raw = await env.CATALOG_KV.get("user_sync:" + syncId);
        }
        if (!raw) {
          return jsonRes({ ok: true, payload: null });
        }
        const envData = safeJsonParse(raw, null);
        if (!envData) {
          return jsonRes({ ok: true, payload: null });
        }
        return jsonRes({ ok: true, updatedAt: envData.updatedAt, payload: envData.payload });
      }

      if (await isRateLimitedGlobal("sync", getClientIp(request), 60, 60_000)) {
        return jsonRes({ error: "RATE_LIMITED" }, 429);
      }
      if (request.method === "PUT") {
        const body = await readJsonWithLimit(request, MAX_SYNC_BYTES);
        if (!body || typeof body !== "object" || Array.isArray(body)) {
          return jsonRes({ error: "INVALID_SYNC_PAYLOAD" }, 400);
        }
        let existingRaw = null;
        if (env.DB) {
          const row = await env.DB.prepare("SELECT data_json FROM user_sync WHERE sync_id = ?").bind(syncId).first();
          existingRaw = row?.data_json || null;
        }
        if (!existingRaw && env.CATALOG_KV) {
          existingRaw = await env.CATALOG_KV.get("user_sync:" + syncId);
        }
        let devices = [deviceId];
        const existing = safeJsonParse(existingRaw, null);
        if (existing && Array.isArray(existing.devices) && existing.devices.length > 0) {
          devices = Array.from(new Set([...existing.devices, deviceId]));
        }
        const mergeDeleteMap = (a, b) => {
          const out = { ...(a && typeof a === "object" ? a : {}) };
          if (b && typeof b === "object") {
            for (const [k, v] of Object.entries(b)) {
              const nv = Number(v || 0);
              if (nv > Number(out[k] || 0)) out[k] = nv;
            }
          }
          return out;
        };
        const incomingPayload = body.payload || body;
        if (!incomingPayload || typeof incomingPayload !== "object" || Array.isArray(incomingPayload)) {
          return jsonRes({ error: "INVALID_SYNC_PAYLOAD" }, 400);
        }
        // Prevent future clock-skew poisoning on LWW timestamps and cap array lengths
        const maxFutureTs = now + 5 * 60_000;
        const clampTs = (v) => {
          const n = Number(v || 0);
          return Number.isFinite(n) && n > 0 ? Math.min(n, maxFutureTs) : 0;
        };
        incomingPayload.profileUpdatedAt = clampTs(incomingPayload.profileUpdatedAt);
        incomingPayload.myListUpdatedAt = clampTs(incomingPayload.myListUpdatedAt);
        incomingPayload.watchHistoryUpdatedAt = clampTs(incomingPayload.watchHistoryUpdatedAt);
        incomingPayload.recentSearchesUpdatedAt = clampTs(incomingPayload.recentSearchesUpdatedAt);
        incomingPayload.myListClearedAt = clampTs(incomingPayload.myListClearedAt);
        incomingPayload.watchHistoryClearedAt = clampTs(incomingPayload.watchHistoryClearedAt);
        if (Array.isArray(incomingPayload.myListIds)) incomingPayload.myListIds = incomingPayload.myListIds.slice(0, 500);
        if (Array.isArray(incomingPayload.watchHistory)) {
          incomingPayload.watchHistory = incomingPayload.watchHistory.slice(0, 100).map((h) => {
            if (h && typeof h === "object" && "lastUpdated" in h) {
              return { ...h, lastUpdated: clampTs(h.lastUpdated) };
            }
            return h;
          });
        }
        if (Array.isArray(incomingPayload.recentSearches)) incomingPayload.recentSearches = incomingPayload.recentSearches.slice(0, 20);
        const clampTombstones = (m) => {
          if (!m || typeof m !== "object" || Array.isArray(m)) return {};
          const out = {};
          for (const [k, v] of Object.entries(m)) {
            out[k] = clampTs(v);
          }
          return out;
        };
        if (incomingPayload.deletedMyListIds) incomingPayload.deletedMyListIds = clampTombstones(incomingPayload.deletedMyListIds);
        if (incomingPayload.deletedHistoryIds) incomingPayload.deletedHistoryIds = clampTombstones(incomingPayload.deletedHistoryIds);
        let finalPayload = incomingPayload;
        if (existing && existing.payload && typeof existing.payload === "object" && incomingPayload && typeof incomingPayload === "object") {
          const prev = existing.payload;
          const inc = incomingPayload;
          const merged = { ...inc };
          const prevProfTs = Number(prev.profileUpdatedAt || 0);
          const incProfTs = Number(inc.profileUpdatedAt || 0);
          if (prevProfTs > incProfTs && prev.profile) {
            merged.profile = prev.profile;
            merged.profileUpdatedAt = prevProfTs;
          }
          const prevListCleared = Number(prev.myListClearedAt || 0);
          const incListCleared = Number(inc.myListClearedAt || 0);
          merged.myListClearedAt = Math.max(prevListCleared, incListCleared);
          merged.deletedMyListIds = mergeDeleteMap(prev.deletedMyListIds, inc.deletedMyListIds);
          if (Array.isArray(prev.myListIds) || Array.isArray(inc.myListIds)) {
            const prevIds = Array.isArray(prev.myListIds) ? prev.myListIds : [];
            const incIds = Array.isArray(inc.myListIds) ? inc.myListIds : [];
            const unionIds = [];
            const seenIds = new Set();
            const addId = (rawId, isPrev) => {
              const id = String(rawId || "").trim();
              if (!id || seenIds.has(id.toLowerCase())) return;
              const delTs = Number(merged.deletedMyListIds[id] || 0);
              // Drop if explicitly deleted after the corresponding list's last update, or cleared by a newer clear watermark.
              const listTs = isPrev ? Number(prev.myListUpdatedAt || 0) : Number(inc.myListUpdatedAt || 0);
              if (delTs > 0 && delTs >= listTs) return;
              if (isPrev && incListCleared > prevListCleared) return;
              if (!isPrev && prevListCleared > incListCleared) return;
              seenIds.add(id.toLowerCase());
              unionIds.push(id);
            };
            incIds.forEach((id) => addId(id, false));
            prevIds.forEach((id) => addId(id, true));
            merged.myListIds = unionIds;
            merged.myListUpdatedAt = Math.max(Number(prev.myListUpdatedAt || 0), Number(inc.myListUpdatedAt || 0));
          }

          const prevHistCleared = Number(prev.watchHistoryClearedAt || 0);
          const incHistCleared = Number(inc.watchHistoryClearedAt || 0);
          merged.watchHistoryClearedAt = Math.max(prevHistCleared, incHistCleared);
          merged.deletedHistoryIds = mergeDeleteMap(prev.deletedHistoryIds, inc.deletedHistoryIds);
          if (Array.isArray(prev.watchHistory) || Array.isArray(inc.watchHistory)) {
            const prevHist = Array.isArray(prev.watchHistory) ? prev.watchHistory : [];
            const incHist = Array.isArray(inc.watchHistory) ? inc.watchHistory : [];
            const byMediaId = new Map();
            const ingestEntry = (entry) => {
              if (!entry || typeof entry !== "object") return;
              const mId = String(entry.mediaId || "").trim();
              if (!mId) return;
              const entryTs = Number(entry.lastUpdated || 0);
              const delTs = Number(merged.deletedHistoryIds[mId] || 0);
              if (delTs > 0 && delTs >= entryTs) return;
              if (merged.watchHistoryClearedAt > 0 && entryTs > 0 && entryTs <= merged.watchHistoryClearedAt) return;
              const key = mId.toLowerCase();
              const cur = byMediaId.get(key);
              if (!cur) {
                byMediaId.set(key, { ...entry });
                return;
              }
              const curTs = Number(cur.lastUpdated || 0);
              const winner = entryTs >= curTs ? { ...entry } : { ...cur };
              const compSet = new Set([
                ...(Array.isArray(cur.completedEpisodeIndices) ? cur.completedEpisodeIndices : []),
                ...(Array.isArray(entry.completedEpisodeIndices) ? entry.completedEpisodeIndices : []),
              ]);
              winner.completedEpisodeIndices = Array.from(compSet).sort((a, b) => Number(a) - Number(b));
              byMediaId.set(key, winner);
            };
            prevHist.forEach(ingestEntry);
            incHist.forEach(ingestEntry);
            merged.watchHistory = Array.from(byMediaId.values())
              .sort((a, b) => Number(b.lastUpdated || 0) - Number(a.lastUpdated || 0))
              .slice(0, 50);
            merged.watchHistoryUpdatedAt = Math.max(Number(prev.watchHistoryUpdatedAt || 0), Number(inc.watchHistoryUpdatedAt || 0));
          }

          const prevSearchTs = Number(prev.recentSearchesUpdatedAt || 0);
          const incSearchTs = Number(inc.recentSearchesUpdatedAt || 0);
          if (prevSearchTs > incSearchTs && Array.isArray(prev.recentSearches)) {
            merged.recentSearches = prev.recentSearches;
            merged.recentSearchesUpdatedAt = prevSearchTs;
          }
          if (prev.userStats && inc.userStats) {
            merged.userStats = {
              totalWatchMs: Math.max(Number(prev.userStats.totalWatchMs || 0), Number(inc.userStats.totalWatchMs || 0)),
              animeWatchMs: Math.max(Number(prev.userStats.animeWatchMs || 0), Number(inc.userStats.animeWatchMs || 0)),
              movieWatchMs: Math.max(Number(prev.userStats.movieWatchMs || 0), Number(inc.userStats.movieWatchMs || 0)),
              seriesWatchMs: Math.max(Number(prev.userStats.seriesWatchMs || 0), Number(inc.userStats.seriesWatchMs || 0)),
              streakDays: Math.max(Number(prev.userStats.streakDays || 0), Number(inc.userStats.streakDays || 0)),
              lastWatchDate: String(inc.userStats.lastWatchDate || "") >= String(prev.userStats.lastWatchDate || "")
                ? (inc.userStats.lastWatchDate || prev.userStats.lastWatchDate || "")
                : (prev.userStats.lastWatchDate || ""),
            };
          }
          finalPayload = merged;
        }
        const syncEnvelope = {
          updatedAt: Date.now(),
          devices,
          payload: finalPayload,
        };
        const serialized = JSON.stringify(syncEnvelope);
        if (TEXT_ENCODER.encode(serialized).length > MAX_SYNC_BYTES) {
          return jsonRes({ error: "Sync payload exceeds 128 KB limit" }, 413);
        }
        if (env.DB) {
          if (existing) {
            try {
              await env.DB.prepare(
                "CREATE TABLE IF NOT EXISTS user_sync_backups (id INTEGER PRIMARY KEY AUTOINCREMENT, sync_id TEXT NOT NULL, data_json TEXT NOT NULL, saved_at INTEGER NOT NULL)"
              ).run();
              await env.DB.prepare(
                "INSERT INTO user_sync_backups (sync_id, data_json, saved_at) VALUES (?, ?, ?)"
              ).bind(syncId, JSON.stringify(existing), syncEnvelope.updatedAt).run();
              // Retain only newest 5 backup snapshots per sync_id.
              await env.DB.prepare(
                "DELETE FROM user_sync_backups WHERE sync_id = ? AND id NOT IN (SELECT id FROM user_sync_backups WHERE sync_id = ? ORDER BY saved_at DESC, id DESC LIMIT 5)"
              ).bind(syncId, syncId).run();
            } catch (_) {}
          }
          await env.DB.prepare(
            "INSERT INTO user_sync (sync_id, data_json, updated_at) VALUES (?, ?, ?) ON CONFLICT(sync_id) DO UPDATE SET data_json = excluded.data_json, updated_at = excluded.updated_at"
          ).bind(syncId, serialized, syncEnvelope.updatedAt).run();
        } else if (env.CATALOG_KV) {
          await env.CATALOG_KV.put("user_sync:" + syncId, serialized);
        }
        return jsonRes({ ok: true, updatedAt: syncEnvelope.updatedAt });
      }
    }

    // ─────────────────────────────────────────────────────────────
    // ADMIN DEVICE & VIP AUDIT + DYNAMIC BAN / UNBAN
    // ─────────────────────────────────────────────────────────────
    if (pathname === "/api/admin/audit/devices" && request.method === "GET") {
      const auth = await requireAdminAuth();
      if (!auth.ok) return auth.response;
      if (!env.DB) return jsonRes({ error: "D1 database not configured" }, 503);
      try {
        await ensureAuditSchema();
        // Privacy retention: redact IPs/User-Agents on non-banned devices inactive for >90 days.
        const retentionCutoff = Date.now() - 90 * 24 * 60 * 60 * 1000;
        try {
          await env.DB.prepare(
            "UPDATE device_audit SET last_ip = '', user_agent = '' WHERE is_banned = 0 AND last_seen < ? AND (last_ip != '' OR user_agent != '')"
          ).bind(retentionCutoff).run();
        } catch (_) {}
        const vipMaxDevices = await getVipMaxDevices();
        const devRes = await env.DB.prepare(
          "SELECT device_id, platform, account_type, account_ref, last_ip, user_agent, device_name, app_version, first_seen, last_seen, is_banned FROM device_audit ORDER BY last_seen DESC LIMIT 250"
        ).all();
        const ipRes = await env.DB.prepare(
          "SELECT ip, reason, banned_at FROM banned_ips ORDER BY banned_at DESC LIMIT 200"
        ).all();

        // Enrich with Voucher note/expiry + User Sync custom profile names (0 KV reads)
        const voucherMap = new Map();
        try {
          const vRes = await env.DB.prepare("SELECT code, data_json FROM vouchers ORDER BY created_at DESC LIMIT 500").all();
          for (const vr of (vRes?.results || [])) {
            const parsedV = safeJsonParse(vr.data_json, null);
            if (vr.code && parsedV) voucherMap.set(vr.code.toUpperCase(), parsedV);
          }
        } catch (_) {}

        const syncNameMap = new Map();
        try {
          const sRes = await env.DB.prepare("SELECT sync_id, data_json FROM user_sync ORDER BY updated_at DESC LIMIT 500").all();
          for (const sr of (sRes?.results || [])) {
            const parsedS = safeJsonParse(sr.data_json, null);
            const customName = parsedS?.payload?.profile?.customName || "";
            if (sr.sync_id && customName) syncNameMap.set(sr.sync_id, customName);
          }
        } catch (_) {}

        let ownerSyncName = "";
        let vipSyncName = "";
        for (const [sid, sName] of syncNameMap.entries()) {
          if (sid.startsWith("owner_") && !ownerSyncName) ownerSyncName = sName;
          if (sid.startsWith("vip_perm_") && !vipSyncName) vipSyncName = sName;
        }

        const now = Date.now();
        const devices = (devRes?.results || []).map((r) => {
          const accountType = r.account_type || "VOUCHER";
          const accountRef = r.account_ref || "";
          const vInfo = accountType === "VOUCHER" ? voucherMap.get(accountRef.toUpperCase()) : null;
          const holderName = accountType === "OWNER"
            ? ownerSyncName
            : (accountType === "VIP"
                ? vipSyncName
                : (syncNameMap.get(accountRef.toUpperCase()) || ""));
          const voucherNote = vInfo?.note || vInfo?.label || "";
          const expiresAt = Number(vInfo?.expiresAt || 0);
          return {
            deviceId: r.device_id,
            platform: r.platform || "UNKNOWN",
            accountType,
            accountRef,
            lastIp: r.last_ip || "",
            userAgent: r.user_agent || "",
            deviceName: r.device_name || "",
            appVersion: r.app_version || "",
            holderName,
            voucherNote,
            expiresAt,
            firstSeen: Number(r.first_seen || 0),
            lastSeen: Number(r.last_seen || 0),
            isBanned: r.is_banned === 1,
          };
        });
        const bannedIps = (ipRes?.results || []).map((r) => ({
          ip: r.ip,
          reason: r.reason || "",
          bannedAt: Number(r.banned_at || 0),
        }));
        const summary = {
          total: devices.length,
          active15m: devices.filter((d) => !d.isBanned && now - d.lastSeen <= 15 * 60_000).length,
          active24h: devices.filter((d) => !d.isBanned && now - d.lastSeen <= 24 * 3600_000).length,
          phones: devices.filter((d) => d.platform === "ANDROID").length,
          pcs: devices.filter((d) => d.platform === "WINDOWS").length,
          ownerCount: devices.filter((d) => d.accountType === "OWNER" && !d.isBanned).length,
          vipCount: devices.filter((d) => d.accountType === "VIP" && !d.isBanned).length,
          voucherCount: devices.filter((d) => d.accountType === "VOUCHER" && !d.isBanned).length,
          bannedCount: devices.filter((d) => d.isBanned).length + bannedIps.length,
        };
        return jsonRes({ ok: true, vipMaxDevices, summary, devices, bannedIps });
      } catch (err) {
        return jsonRes({ error: sanitizeError(err) }, 500);
      }
    }

    if (pathname.startsWith("/api/admin/audit/device/") && request.method === "DELETE") {
      const auth = await requireAdminAuth();
      if (!auth.ok) return auth.response;
      if (!env.DB) return jsonRes({ error: "D1 database not configured" }, 503);
      try {
        await ensureAuditSchema();
        const targetId = decodeURIComponent(pathname.replace("/api/admin/audit/device/", "")).trim();
        if (!targetId) return jsonRes({ error: "Missing deviceId" }, 400);
        await env.DB.prepare("DELETE FROM device_audit WHERE device_id = ?").bind(targetId).run();
        DEVICE_AUDIT_WRITE_MAP.delete(targetId);
        // Preserve revoked_pc: KV ban markers when removing an audit row; use /api/admin/audit/unban to unban.
        return jsonRes({ ok: true });
      } catch (err) {
        return jsonRes({ error: sanitizeError(err) }, 500);
      }
    }

    if (pathname === "/api/admin/audit/vip-limit" && request.method === "PUT") {
      const auth = await requireAdminAuth();
      if (!auth.ok) return auth.response;
      if (!env.DB) return jsonRes({ error: "D1 database not configured" }, 503);
      try {
        await ensureAuditSchema();
        const body = await readJsonWithLimit(request, 16_384);
        const maxDevices = Math.max(0, Math.min(500, parseInt(body?.maxDevices ?? 0, 10) || 0));
        await env.DB.prepare(
          "INSERT INTO system_meta (key, value) VALUES ('vip_max_devices', ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value"
        ).bind(String(maxDevices)).run();
        return jsonRes({ ok: true, vipMaxDevices: maxDevices });
      } catch (err) {
        return jsonRes({ error: sanitizeError(err) }, 500);
      }
    }

    if (pathname === "/api/admin/audit/ban" && request.method === "POST") {
      const auth = await requireAdminAuth();
      if (!auth.ok) return auth.response;
      try {
        await ensureAuditSchema();
        const body = await readJsonWithLimit(request, 16_384);
        const targetDeviceId = (body?.deviceId || "").trim();
        const targetIp = (body?.ip || "").trim();
        const banDevice = body?.banDevice !== false && Boolean(targetDeviceId);
        const banIp = Boolean(body?.banIp && targetIp && targetIp !== "unknown");
        const reason = (body?.reason || "Banned by Admin").slice(0, 140);
        const now = Date.now();

        if (banDevice) {
          if (env.CATALOG_KV) await env.CATALOG_KV.put("revoked_pc:" + targetDeviceId, "1");
          if (env.DB) {
            await env.DB.prepare("UPDATE device_audit SET is_banned = 1 WHERE device_id = ?").bind(targetDeviceId).run();
          }
        }
        if (banIp) {
          if (env.CATALOG_KV) await env.CATALOG_KV.put("banned_ip:" + targetIp, "1");
          if (env.DB) {
            await env.DB.prepare(
              "INSERT INTO banned_ips (ip, reason, banned_at) VALUES (?, ?, ?) ON CONFLICT(ip) DO UPDATE SET reason = excluded.reason, banned_at = excluded.banned_at"
            ).bind(targetIp, reason, now).run();
          }
        }
        return jsonRes({ ok: true, bannedDevice: banDevice, bannedIp: banIp });
      } catch (err) {
        return jsonRes({ error: sanitizeError(err) }, 500);
      }
    }

    if (pathname === "/api/admin/audit/unban" && request.method === "POST") {
      const auth = await requireAdminAuth();
      if (!auth.ok) return auth.response;
      try {
        await ensureAuditSchema();
        const body = await readJsonWithLimit(request, 16_384);
        const targetDeviceId = (body?.deviceId || "").trim();
        const targetIp = (body?.ip || "").trim();

        if (targetDeviceId) {
          if (env.CATALOG_KV) await env.CATALOG_KV.delete("revoked_pc:" + targetDeviceId);
          if (env.DB) {
            await env.DB.prepare("UPDATE device_audit SET is_banned = 0 WHERE device_id = ?").bind(targetDeviceId).run();
          }
        }
        if (targetIp) {
          if (env.CATALOG_KV) await env.CATALOG_KV.delete("banned_ip:" + targetIp);
          if (env.DB) {
            await env.DB.prepare("DELETE FROM banned_ips WHERE ip = ?").bind(targetIp).run();
          }
        }
        return jsonRes({ ok: true });
      } catch (err) {
        return jsonRes({ error: sanitizeError(err) }, 500);
      }
    }

    // ─────────────────────────────────────────────────────────────
    // TMDB METADATA PROXY (keeps TMDB_API_KEY strictly on Cloudflare Edge)
    // ─────────────────────────────────────────────────────────────
    if (pathname.startsWith("/api/tmdb/") && request.method === "GET") {
      const tmdbIp = getClientIp(request);
      if (await isRateLimitedGlobal("tmdb", tmdbIp, 60, 60_000)) {
        return jsonRes({ error: "RATE_LIMITED" }, 429);
      }
      const tmdbAuth = await verifyAnySessionAuth();
      if (!tmdbAuth.ok) {
        return jsonRes({ error: tmdbAuth.error }, tmdbAuth.status);
      }
      const apiKey = (env.TMDB_API_KEY || "").trim();
      if (!apiKey) {
        return jsonRes({ error: "TMDB_PROXY_NOT_CONFIGURED" }, 503);
      }
      const subPath = pathname.slice("/api/tmdb/".length).replace(/^\/+/, "");
      const allowedTmdbPath =
        /^search\/(movie|tv|multi)$/.test(subPath) ||
        /^genre\/(movie|tv)\/list$/.test(subPath) ||
        /^(movie|tv)\/\d+$/.test(subPath) ||
        /^(movie|tv)\/\d+\/(credits|aggregate_credits|videos|recommendations|similar)$/.test(subPath) ||
        /^tv\/\d+\/season\/\d+$/.test(subPath) ||
        /^find\/tt\d+$/.test(subPath);
      if (!allowedTmdbPath) {
        return jsonRes({ error: "FORBIDDEN_TMDB_PATH" }, 403);
      }
      try {
        const upstreamUrl = new URL(`https://api.themoviedb.org/3/${subPath}`);
        for (const [k, v] of url.searchParams.entries()) {
          if (k.toLowerCase() === "api_key") continue;
          upstreamUrl.searchParams.set(k, v.slice(0, 200));
        }
        upstreamUrl.searchParams.set("api_key", apiKey);
        const tmdbRes = await fetch(upstreamUrl.toString(), {
          method: "GET",
          headers: { Accept: "application/json" },
          cf: { cacheTtl: 3600, cacheEverything: true },
        });
        const bodyText = await tmdbRes.text();
        return new Response(bodyText, {
          status: tmdbRes.status,
          headers: {
            ...corsHeaders,
            "Content-Type": "application/json",
            "X-Content-Type-Options": "nosniff",
            "Referrer-Policy": "no-referrer",
            "Strict-Transport-Security": "max-age=31536000; includeSubDomains",
            "Cache-Control": tmdbRes.ok ? "public, max-age=3600" : "no-store",
          },
        });
      } catch (err) {
        return jsonRes({ error: sanitizeError(err) }, 502);
      }
    }

    // Health check strictly on / and /health; return 404 for unknown paths.
    if (pathname === "/" || pathname === "/health") {
      return new Response(
        JSON.stringify({
          status: "healthy",
          service: "StreamHub Edge Proxy & Hybrid D1/KV Sharded Catalog Server",
          version: "4.8.481",
          database: env.DB ? "D1 Connected" : "KV Fallback",
        }),
        {
          status: 200,
          headers: { ...corsHeaders, "Content-Type": "application/json" },
        }
      );
    }

    return jsonRes({ error: "Not found" }, 404);
  },
};
