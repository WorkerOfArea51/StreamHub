using System;
using System.Security.Cryptography;
using System.Text;

namespace StreamHub.Windows.Core.Security;

/// <summary>
/// Constant-time SHA-256 verification utility and Admin Mode security gate.
/// Eliminates timing attacks and prevents exposing raw credentials in compiled binaries.
/// </summary>
public sealed class AdminSecurityGate
{
    private readonly WindowsVaultStorage _vault;
    public bool IsAdminMode { get; private set; }
    public event Action<bool>? AdminModeChanged;

    public AdminSecurityGate(WindowsVaultStorage vault)
    {
        _vault = vault;
        var data = _vault.Read();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var hasValidToken = !string.IsNullOrWhiteSpace(data.AdminToken) &&
                            (data.AdminTokenExpiresAt == 0 || now < data.AdminTokenExpiresAt);
        IsAdminMode = data.OwnerVerified && hasValidToken;
    }

    public static string ComputeSha256Hex(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// <summary>
    /// Compares two strings in constant time to mitigate timing side-channels.
    /// </summary>
    public static bool FixedTimeEqualsAscii(string a, string b)
    {
        var bytesA = Encoding.UTF8.GetBytes(a);
        var bytesB = Encoding.UTF8.GetBytes(b);
        return bytesA.Length == bytesB.Length && CryptographicOperations.FixedTimeEquals(bytesA, bytesB);
    }

    public string GetValidAdminToken()
    {
        var data = _vault.Read();
        if (!data.OwnerVerified || string.IsNullOrWhiteSpace(data.AdminToken)) return string.Empty;
        if (data.AdminTokenExpiresAt > 0 && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() >= data.AdminTokenExpiresAt)
            return string.Empty;
        return data.AdminToken;
    }

    public void EnableAdminMode(string? adminToken = null, long expiresAtMs = 0)
    {
        if (string.IsNullOrWhiteSpace(adminToken)) return;
        IsAdminMode = true;
        _vault.Update(v =>
        {
            v.OwnerVerified = true;
            v.AdminToken = adminToken;
            v.AdminTokenExpiresAt = expiresAtMs;
        });
        AdminModeChanged?.Invoke(true);
    }

    public void DisableAdminMode()
    {
        IsAdminMode = false;
        _vault.Update(v =>
        {
            v.OwnerVerified = false;
            v.AdminToken = string.Empty;
            v.AdminTokenExpiresAt = 0;
        });
        AdminModeChanged?.Invoke(false);
    }
}
