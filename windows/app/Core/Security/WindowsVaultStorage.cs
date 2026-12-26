using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace StreamHub.Windows.Core.Security;

/// <summary>
/// Windows DPAPI encrypted local vault storage.
/// Mirrors Android's EncryptedSharedPreferences (AES256-GCM) by binding sensitive
/// local credentials strictly to the current Windows user's OS cryptographic identity.
/// </summary>
public sealed class WindowsVaultStorage
{
    private static readonly string VaultDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "StreamHub");

    private readonly string _vaultFilePath;
    private readonly object _syncLock = new();
    private VaultData _cache;

    public sealed class VaultData
    {
        public bool IsUnlocked { get; set; }
        public string UnlockType { get; set; } = string.Empty;
        public string VoucherCode { get; set; } = string.Empty;
        public long VoucherExpiresAt { get; set; }
        public long UnlockedAt { get; set; }
        public long LastSeenUtcMs { get; set; }
        public bool OwnerVerified { get; set; }
        public string SyncId { get; set; } = string.Empty;
        public string SyncToken { get; set; } = string.Empty;
        public string AdminToken { get; set; } = string.Empty;
        public long AdminTokenExpiresAt { get; set; }

        public VaultData Clone() => new()
        {
            IsUnlocked = IsUnlocked,
            UnlockType = UnlockType,
            VoucherCode = VoucherCode,
            VoucherExpiresAt = VoucherExpiresAt,
            UnlockedAt = UnlockedAt,
            LastSeenUtcMs = LastSeenUtcMs,
            OwnerVerified = OwnerVerified,
            SyncId = SyncId,
            SyncToken = SyncToken,
            AdminToken = AdminToken,
            AdminTokenExpiresAt = AdminTokenExpiresAt
        };
    }

    public WindowsVaultStorage(string fileName = "secure.vault")
    {
        Directory.CreateDirectory(VaultDirectory);
        _vaultFilePath = Path.Combine(VaultDirectory, fileName);
        _cache = LoadInternal();
    }

    public VaultData Read()
    {
        lock (_syncLock) return _cache.Clone();
    }

    public void Update(Action<VaultData> mutator)
    {
        lock (_syncLock)
        {
            var copy = _cache.Clone();
            mutator(copy);
            SaveInternal(copy);
            _cache = copy;
        }
    }

    private VaultData LoadInternal()
    {
        try
        {
            if (!File.Exists(_vaultFilePath)) return new VaultData();
            var encryptedBytes = File.ReadAllBytes(_vaultFilePath);
            if (encryptedBytes.Length == 0) return new VaultData();

            var plainBytes = ProtectedData.Unprotect(
                encryptedBytes,
                Encoding.UTF8.GetBytes("StreamHub_WinDPAPI_v1"),
                DataProtectionScope.CurrentUser);

            var json = Encoding.UTF8.GetString(plainBytes);
            return JsonSerializer.Deserialize<VaultData>(json) ?? new VaultData();
        }
        catch
        {
            // Preserve unreadable vault for recovery instead of silently destroying it, then fail closed.
            try
            {
                if (File.Exists(_vaultFilePath))
                    File.Copy(_vaultFilePath, $"{_vaultFilePath}.corrupt.bak", overwrite: true);
            }
            catch { }
            return new VaultData();
        }
    }

    private void SaveInternal(VaultData data)
    {
        var json = JsonSerializer.Serialize(data);
        var plainBytes = Encoding.UTF8.GetBytes(json);
        var encryptedBytes = ProtectedData.Protect(
            plainBytes,
            Encoding.UTF8.GetBytes("StreamHub_WinDPAPI_v1"),
            DataProtectionScope.CurrentUser);

        var tempPath = $"{_vaultFilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(tempPath, encryptedBytes);
            File.Move(tempPath, _vaultFilePath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
    }
}
