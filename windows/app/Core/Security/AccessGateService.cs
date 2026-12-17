using System;
using System.Threading;
using System.Threading.Tasks;
using StreamHub.Windows.Core.Diagnostics;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Data.Api;

namespace StreamHub.Windows.Core.Security;

/// <summary>
/// Manages StreamHub's access gate on Windows (Permanent Lifetime codes + hardware-bound 30-day VIP passes).
/// Persists authorization inside Windows DPAPI-encrypted vault storage.
/// </summary>
public sealed class AccessGateService
{
    public const string UnlockTypePermanent = "PERMANENT";
    public const string UnlockTypeVoucher = "VOUCHER";

    private readonly WindowsVaultStorage _vault;
    private readonly AdminSecurityGate _adminGate;
    private readonly CloudflareCatalogClient _cloudClient;

    public bool IsUnlocked { get; private set; }
    public bool IsOwner => _adminGate.IsAdminMode;
    public int RemainingDays { get; private set; }
    public string SyncId { get; private set; } = string.Empty;
    public string SyncToken { get; private set; } = string.Empty;
    private int _failedUnlockAttempts;
    private DateTimeOffset _lockoutUntilUtc = DateTimeOffset.MinValue;
    public event Action<bool>? UnlockStateChanged;

    public AccessGateService(
        WindowsVaultStorage vault,
        AdminSecurityGate adminGate,
        CloudflareCatalogClient cloudClient)
    {
        _vault = vault;
        _adminGate = adminGate;
        _cloudClient = cloudClient;
    }

    public bool HasLocalUnlockCandidate()
    {
        var data = _vault.Read();
        if (!data.IsUnlocked) return false;
        if (data.UnlockType == UnlockTypeVoucher && data.VoucherExpiresAt > 0)
        {
            return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() < data.VoucherExpiresAt;
        }
        return true;
    }

    public async Task<bool> VerifyActiveSessionAsync(CancellationToken ct = default)
    {
        var data = _vault.Read();
        if (!data.IsUnlocked)
        {
            SetUnlocked(false, 0, string.Empty);
            return false;
        }

        var deviceId = WindowsDeviceIdentity.GetHashedDeviceId();
        var pairingClient = Core.AppServices.Current?.PairingClient;
        if (pairingClient is not null)
        {
            var stillActive = await pairingClient.CheckPairSessionActiveAsync(
                deviceId,
                data.SyncToken,
                _adminGate.GetValidAdminToken(),
                ct,
                freshTok =>
                {
                    _vault.Update(v => v.SyncToken = freshTok);
                    SyncToken = freshTok;
                }).ConfigureAwait(false);
            if (!stillActive)
            {
                SecureLogger.Warn("AccessGate", "PC session was unlinked/terminated remotely — locking app.");
                LockApp();
                return false;
            }
        }

        if (data.UnlockType != UnlockTypeVoucher) return true;

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (data.LastSeenUtcMs > 0 && now + 300_000 < data.LastSeenUtcMs)
        {
            SecureLogger.Warn("AccessGate", "System clock rollback detected — forcing re-verification.");
            now = data.LastSeenUtcMs;
        }
        if (data.VoucherExpiresAt > 0 && now >= data.VoucherExpiresAt)
        {
            LockApp();
            return false;
        }
        _vault.Update(v => { if (now > v.LastSeenUtcMs) v.LastSeenUtcMs = now; });

        var status = await _cloudClient.CheckDeviceVoucherAsync(deviceId, data.SyncToken, data.VoucherCode, ct).ConfigureAwait(false);
        if (status is VoucherStatusCheck.Revoked)
        {
            SecureLogger.Warn("AccessGate", "Active VIP pass revoked or expired on Edge — locking app.");
            LockApp();
            return false;
        }
        if (status is VoucherStatusCheck.Active active && active.Voucher.ExpiresAt > 0)
        {
            _vault.Update(v =>
            {
                v.VoucherExpiresAt = active.Voucher.ExpiresAt;
                if (!string.IsNullOrWhiteSpace(active.SyncToken)) v.SyncToken = active.SyncToken;
            });
            var refreshedToken = !string.IsNullOrWhiteSpace(active.SyncToken) ? active.SyncToken : SyncToken;
            SetUnlocked(true, Math.Max(1, active.Voucher.RemainingDays), SyncId, refreshedToken);
        }

        return true;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        var data = _vault.Read();
        if (!data.IsUnlocked)
        {
            SetUnlocked(false, 0, string.Empty);
            return;
        }

        if (data.UnlockType == UnlockTypeVoucher)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var effectiveNow = (data.LastSeenUtcMs > 0 && now + 300_000 < data.LastSeenUtcMs) ? data.LastSeenUtcMs : now;
            if (data.VoucherExpiresAt > 0 && effectiveNow >= data.VoucherExpiresAt)
            {
                LockApp();
                return;
            }
            _vault.Update(v => { if (now > v.LastSeenUtcMs) v.LastSeenUtcMs = now; });

            var daysLeft = Math.Max(1, (int)Math.Ceiling((data.VoucherExpiresAt - effectiveNow) / (1000.0 * 60 * 60 * 24.0)));
            var resolvedSyncId = string.IsNullOrWhiteSpace(data.SyncId) ? data.VoucherCode : data.SyncId;
            SetUnlocked(true, daysLeft, resolvedSyncId, data.SyncToken);

            // Only affirmatively relock on explicit server REVOKED status (offline preserves local unlock)
            var deviceId = WindowsDeviceIdentity.GetHashedDeviceId();
            var status = await _cloudClient.CheckDeviceVoucherAsync(deviceId, data.SyncToken, data.VoucherCode, ct).ConfigureAwait(false);
            if (status is VoucherStatusCheck.Revoked)
            {
                SecureLogger.Warn("AccessGate", "Voucher revoked on Cloudflare Edge KV — relocking.");
                LockApp();
            }
            else if (status is VoucherStatusCheck.Active active && active.Voucher.ExpiresAt > 0)
            {
                _vault.Update(v =>
                {
                    v.VoucherExpiresAt = active.Voucher.ExpiresAt;
                    if (!string.IsNullOrWhiteSpace(active.SyncToken)) v.SyncToken = active.SyncToken;
                });
                var refreshedToken = !string.IsNullOrWhiteSpace(active.SyncToken) ? active.SyncToken : data.SyncToken;
                SetUnlocked(true, Math.Max(1, active.Voucher.RemainingDays), resolvedSyncId, refreshedToken);
            }
        }
        else
        {
            SetUnlocked(true, -1, data.SyncId, data.SyncToken);
            var pairingClient = Core.AppServices.Current?.PairingClient;
            if (pairingClient is not null)
            {
                var deviceId = WindowsDeviceIdentity.GetHashedDeviceId();
                var stillActive = await pairingClient.CheckPairSessionActiveAsync(
                    deviceId,
                    data.SyncToken,
                    _adminGate.GetValidAdminToken(),
                    ct,
                    freshTok =>
                    {
                        _vault.Update(v => v.SyncToken = freshTok);
                        SyncToken = freshTok;
                    }).ConfigureAwait(false);
                if (!stillActive)
                {
                    SecureLogger.Warn("AccessGate", "PC session was unlinked/terminated remotely — locking app.");
                    LockApp();
                }
            }
        }
    }

    public async Task<VoucherVerificationResult> VerifyAndUnlockAsync(string inputCode, CancellationToken ct = default)
    {
        var nowUtc = DateTimeOffset.UtcNow;
        if (nowUtc < _lockoutUntilUtc)
        {
            var waitSec = Math.Max(1, (int)Math.Ceiling((_lockoutUntilUtc - nowUtc).TotalSeconds));
            return new VoucherVerificationResult.Error($"Too many failed attempts. Try again in {waitSec}s.");
        }

        var clean = inputCode.Trim();
        if (string.IsNullOrWhiteSpace(clean))
            return new VoucherVerificationResult.InvalidCode();

        var hashedId = WindowsDeviceIdentity.GetHashedDeviceId();

        // 1. Check permanent Owner / VIP codes via Cloudflare Worker (zero hardcoded auth hashes in client)
        if (!clean.StartsWith("SH-", StringComparison.OrdinalIgnoreCase))
        {
            var serverAuth = await _cloudClient.AuthenticateUnlockAsync(clean, hashedId, ct).ConfigureAwait(false);
            if (serverAuth.Ok)
            {
                _failedUnlockAttempts = 0;
                _lockoutUntilUtc = DateTimeOffset.MinValue;
                if (serverAuth.IsAdmin) _adminGate.EnableAdminMode(serverAuth.AdminToken, serverAuth.AdminExpiresAt);
                else _adminGate.DisableAdminMode();
                SaveUnlock(UnlockTypePermanent, string.Empty, 0, serverAuth.SyncId, serverAuth.SyncToken);
                SetUnlocked(true, -1, serverAuth.SyncId, serverAuth.SyncToken);
                return new VoucherVerificationResult.Success(-1, IsReactivation: false, IsPermanent: true, SyncToken: serverAuth.SyncToken);
            }
            if (serverAuth.ErrorCode is "RATE_LIMITED")
                return new VoucherVerificationResult.Error("Too many attempts. Please wait a minute.");
            if (serverAuth.ErrorCode is "SERVER_AUTH_NOT_CONFIGURED" or "WORKER_UPGRADE_REQUIRED")
                return new VoucherVerificationResult.Error("Server authentication is not configured yet on Cloudflare Worker.");
            if (string.Equals(serverAuth.ErrorCode, "DEVICE_BANNED", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(serverAuth.ErrorCode, "SESSION_REVOKED", StringComparison.OrdinalIgnoreCase))
                return new VoucherVerificationResult.Error("This device has been banned by the owner.");
            if (string.Equals(serverAuth.ErrorCode, "IP_BANNED", StringComparison.OrdinalIgnoreCase))
                return new VoucherVerificationResult.Error("This network IP has been banned by the owner.");
            if (serverAuth.ErrorCode.StartsWith("VIP_DEVICE_LIMIT_REACHED", StringComparison.OrdinalIgnoreCase))
                return new VoucherVerificationResult.Error("Permanent VIP device limit reached. Contact @Fil3Stor3_bot for access.");
            if (string.Equals(serverAuth.ErrorCode, "INVALID_DEVICE_ID", StringComparison.OrdinalIgnoreCase))
                return new VoucherVerificationResult.Error("Device verification failed. Please restart the app.");
        }

        // 2. Redeem single-device 30-day VIP voucher on Cloudflare Worker
        var deviceModel = WindowsDeviceIdentity.GetDeviceModelLabel();
        var normalizedCode = clean.ToUpperInvariant();
        var result = await _cloudClient.RedeemVoucherAsync(normalizedCode, hashedId, deviceModel, ct)
            .ConfigureAwait(false);

        if (result is VoucherVerificationResult.Success success)
        {
            _failedUnlockAttempts = 0;
            _lockoutUntilUtc = DateTimeOffset.MinValue;
            _adminGate.DisableAdminMode();
            var expiresAt = success.ExpiresAtMs > 0
                ? success.ExpiresAtMs
                : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + (success.DaysRemaining * 24L * 60L * 60L * 1000L);
            SaveUnlock(UnlockTypeVoucher, normalizedCode, expiresAt, normalizedCode, success.SyncToken);
            SetUnlocked(true, success.DaysRemaining, normalizedCode, success.SyncToken);
        }
        else if (result is VoucherVerificationResult.InvalidCode or VoucherVerificationResult.Expired or VoucherVerificationResult.BoundToAnotherDevice)
        {
            _failedUnlockAttempts++;
            if (_failedUnlockAttempts >= 5)
            {
                var delaySec = Math.Min(120, 5 * (1 << Math.Min(4, _failedUnlockAttempts - 5)));
                _lockoutUntilUtc = DateTimeOffset.UtcNow.AddSeconds(delaySec);
            }
        }

        return result;
    }

    public void ApplyQrPairingGrant(PairGrant grant)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var type = grant.UnlockType == UnlockTypeVoucher ? UnlockTypeVoucher : UnlockTypePermanent;
        if (type == UnlockTypeVoucher && grant.ExpiresAt > 0 && now >= grant.ExpiresAt)
        {
            SecureLogger.Warn("AccessGate", "Rejected expired QR pairing grant.");
            return;
        }

        var days = type == UnlockTypeVoucher ? Math.Max(1, grant.DaysRemaining) : -1;
        var resolvedSyncId = grant.SyncId;
        var resolvedSyncToken = grant.SyncToken;

        if (grant.IsAdmin && !string.IsNullOrWhiteSpace(grant.AdminToken))
            _adminGate.EnableAdminMode(grant.AdminToken, now + (30L * 24 * 60 * 60 * 1000));
        else
            _adminGate.DisableAdminMode();

        var storedCode = type == UnlockTypeVoucher ? grant.VoucherCode : string.Empty;
        SaveUnlock(type, storedCode, grant.ExpiresAt, resolvedSyncId, resolvedSyncToken);
        SetUnlocked(true, days, resolvedSyncId, resolvedSyncToken);
    }

    public async Task SignOutAsync(Data.Api.PairingAndSyncClient? pairingClient = null)
    {
        var token = SyncToken;
        var admin = _adminGate.GetValidAdminToken() ?? string.Empty;
        var deviceId = WindowsDeviceIdentity.GetHashedDeviceId();
        if (pairingClient is not null && !string.IsNullOrWhiteSpace(deviceId) &&
            (!string.IsNullOrWhiteSpace(token) || !string.IsNullOrWhiteSpace(admin)))
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                await pairingClient.TerminateSessionAsync(deviceId, token, admin, cts.Token).ConfigureAwait(false);
            }
            catch { }
        }
        LockApp();
    }

    public void LockApp()
    {
        _adminGate.DisableAdminMode();
        _vault.Update(v =>
        {
            v.IsUnlocked = false;
            v.UnlockType = string.Empty;
            v.VoucherCode = string.Empty;
            v.VoucherExpiresAt = 0;
            v.OwnerVerified = false;
            v.SyncId = string.Empty;
            v.SyncToken = string.Empty;
            v.AdminToken = string.Empty;
            v.AdminTokenExpiresAt = 0;
        });
        SetUnlocked(false, 0, string.Empty, string.Empty);
    }

    private void SaveUnlock(string type, string code, long expiresAt, string syncId, string syncToken)
    {
        _vault.Update(v =>
        {
            v.IsUnlocked = true;
            v.UnlockType = type;
            v.VoucherCode = code;
            v.VoucherExpiresAt = expiresAt;
            v.SyncId = syncId;
            v.SyncToken = syncToken;
            v.UnlockedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        });
    }

    private void SetUnlocked(bool unlocked, int days, string syncId, string syncToken = "")
    {
        IsUnlocked = unlocked;
        RemainingDays = days;
        SyncId = syncId;
        SyncToken = syncToken;
        UnlockStateChanged?.Invoke(unlocked);
    }
}
