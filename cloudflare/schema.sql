-- =====================================================================
-- StreamHub D1 SQLite Master Database Schema
-- 100% Free Tier Cloudflare Edge Database (5 GB Storage)
-- =====================================================================

-- 1. Shows & Episodes Table (Master Media Catalog)
-- Stores full media documents with indexed columns for ultra-fast filtering
CREATE TABLE IF NOT EXISTS shows (
    id TEXT PRIMARY KEY,
    title TEXT NOT NULL,
    type TEXT,
    category TEXT,
    release_year INTEGER DEFAULT 0,
    season_number INTEGER DEFAULT 0,
    part_number INTEGER DEFAULT 0,
    franchise_order REAL DEFAULT 0.0,
    is_movie INTEGER DEFAULT 0,
    episode_count INTEGER DEFAULT 0,
    data_json TEXT NOT NULL,
    created_at INTEGER,
    updated_at INTEGER
);

CREATE INDEX IF NOT EXISTS idx_shows_category ON shows(category);
CREATE INDEX IF NOT EXISTS idx_shows_type ON shows(type);
CREATE INDEX IF NOT EXISTS idx_shows_updated_at ON shows(updated_at);
CREATE INDEX IF NOT EXISTS idx_shows_franchise ON shows(franchise_order);

-- 2. VIP Vouchers Table (Access Codes & Dual-Slot Phone + PC Bindings)
-- Replaces linear KV key-scanning with indexed, ACID relational records
CREATE TABLE IF NOT EXISTS vouchers (
    code TEXT PRIMARY KEY,
    bound_device_id TEXT DEFAULT '',
    bound_pc_device_id TEXT DEFAULT '',
    label TEXT DEFAULT '',
    status TEXT DEFAULT 'AVAILABLE',
    duration_days INTEGER DEFAULT 30,
    created_at INTEGER,
    activated_at INTEGER DEFAULT 0,
    expires_at INTEGER DEFAULT 0,
    device_model TEXT DEFAULT '',
    pc_device_model TEXT DEFAULT '',
    data_json TEXT NOT NULL
);

CREATE INDEX IF NOT EXISTS idx_vouchers_device ON vouchers(bound_device_id);
CREATE INDEX IF NOT EXISTS idx_vouchers_pc_device ON vouchers(bound_pc_device_id);
CREATE INDEX IF NOT EXISTS idx_vouchers_status ON vouchers(status);
CREATE INDEX IF NOT EXISTS idx_vouchers_created ON vouchers(created_at);

-- 3. Broadcast Announcements Table (Admin Notifications / Push Alerts)
CREATE TABLE IF NOT EXISTS broadcasts (
    id TEXT PRIMARY KEY,
    title TEXT NOT NULL,
    message TEXT DEFAULT '',
    category TEXT DEFAULT 'INFO',
    action_type TEXT DEFAULT 'NONE',
    action_target TEXT DEFAULT '',
    action_label TEXT DEFAULT '',
    sender TEXT DEFAULT 'Owner Admin',
    created_at INTEGER,
    expires_at INTEGER,
    is_active INTEGER DEFAULT 1
);

CREATE INDEX IF NOT EXISTS idx_broadcasts_active ON broadcasts(is_active, expires_at);

-- 4. System Metadata Table (Catalog Version, ETags, Migration Flags)
CREATE TABLE IF NOT EXISTS system_meta (
    key TEXT PRIMARY KEY,
    value TEXT NOT NULL,
    updated_at INTEGER
);

-- 5. Global Dynamic Search Trends (Shared Top Searches across all Android & Windows devices)
CREATE TABLE IF NOT EXISTS search_trends (
    term TEXT PRIMARY KEY,
    hits INTEGER NOT NULL DEFAULT 1,
    updated_at INTEGER NOT NULL
);

CREATE INDEX IF NOT EXISTS idx_search_trends_hits ON search_trends(hits DESC, updated_at DESC);

-- 6. Cross-Device User Sync (Profile, My List, Watch History, Tombstones)
CREATE TABLE IF NOT EXISTS user_sync (
    sync_id TEXT PRIMARY KEY,
    data_json TEXT NOT NULL,
    updated_at INTEGER NOT NULL
);

CREATE INDEX IF NOT EXISTS idx_user_sync_updated_at ON user_sync(updated_at);

-- 7. Device & VIP Audit Log (Real Device Models, Versions & Dynamic Bans)
CREATE TABLE IF NOT EXISTS device_audit (
    device_id TEXT PRIMARY KEY,
    platform TEXT NOT NULL,
    account_type TEXT NOT NULL,
    account_ref TEXT NOT NULL,
    last_ip TEXT NOT NULL DEFAULT '',
    user_agent TEXT NOT NULL DEFAULT '',
    device_name TEXT NOT NULL DEFAULT '',
    app_version TEXT NOT NULL DEFAULT '',
    first_seen INTEGER NOT NULL,
    last_seen INTEGER NOT NULL,
    is_banned INTEGER NOT NULL DEFAULT 0
);

CREATE INDEX IF NOT EXISTS idx_device_audit_last_seen ON device_audit(last_seen DESC);
CREATE INDEX IF NOT EXISTS idx_device_audit_account ON device_audit(account_type, is_banned);

-- 8. Dynamic IP Ban List
CREATE TABLE IF NOT EXISTS banned_ips (
    ip TEXT PRIMARY KEY,
    reason TEXT NOT NULL DEFAULT '',
    banned_at INTEGER NOT NULL
);

-- 9. Global Auth Rate Limiting (Shared Across All Edge Isolates)
CREATE TABLE IF NOT EXISTS auth_rate_limits (
    bucket_key TEXT PRIMARY KEY,
    count INTEGER NOT NULL,
    reset_at INTEGER NOT NULL
);

-- 10. Rolling Sync Backups (Last 5 Snapshots Per sync_id for Data-Loss Recovery)
CREATE TABLE IF NOT EXISTS user_sync_backups (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    sync_id TEXT NOT NULL,
    data_json TEXT NOT NULL,
    saved_at INTEGER NOT NULL
);

CREATE INDEX IF NOT EXISTS idx_user_sync_backups_sid_time ON user_sync_backups(sync_id, saved_at DESC);
