using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace StreamHub.Windows.Core.Security;

/// <summary>
/// Derives a persistent, privacy-preserving hardware fingerprint on Windows
/// using HKLM\SOFTWARE\Microsoft\Cryptography\MachineGuid hashed with SHA-256,
/// with a DPAPI-sealed installation salt fallback if MachineGuid is unavailable.
/// </summary>
public static class WindowsDeviceIdentity
{
    private const string DeviceSalt = "StreamHub_Hardware_Salt_2026_Secure";

    private static readonly string FallbackSaltFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "StreamHub",
        "device_identity.dat");

    public static string GetHashedDeviceId()
    {
        var rawGuid = TryReadMachineGuid();
        if (string.IsNullOrWhiteSpace(rawGuid))
        {
            var sid = TryReadUserSid();
            var installSalt = GetOrCreatePersistentInstallSalt();
            rawGuid = $"{Environment.MachineName}:{sid}:{installSalt}:win_device";
        }

        var combined = $"{DeviceSalt}:{rawGuid.Trim()}";
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(combined));
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }

    private static string TryReadUserSid()
    {
        try { return WindowsIdentity.GetCurrent().User?.Value ?? "sid"; }
        catch { return "sid"; }
    }

    private static string GetOrCreatePersistentInstallSalt()
    {
        try
        {
            if (File.Exists(FallbackSaltFile))
            {
                var enc = File.ReadAllBytes(FallbackSaltFile);
                if (enc.Length > 0)
                {
                    var plain = ProtectedData.Unprotect(enc, null, DataProtectionScope.CurrentUser);
                    var val = Encoding.UTF8.GetString(plain).Trim();
                    if (!string.IsNullOrWhiteSpace(val)) return val;
                }
            }
            var generated = Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(Path.GetDirectoryName(FallbackSaltFile)!);
            var protectedBytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(generated), null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(FallbackSaltFile, protectedBytes);
            return generated;
        }
        catch
        {
            return $"{Environment.MachineName}:{Environment.ProcessorCount}";
        }
    }

    public static string GetDeviceModelLabel()
    {
        var osDesc = RuntimeInformation.OSDescription.Trim();
        var arch = RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();
        return $"Windows PC ({Environment.MachineName} · {arch}) · {osDesc}";
    }

    private static string? TryReadMachineGuid()
    {
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography", writable: false);
            return key?.GetValue("MachineGuid")?.ToString();
        }
        catch
        {
            return null;
        }
    }
}
