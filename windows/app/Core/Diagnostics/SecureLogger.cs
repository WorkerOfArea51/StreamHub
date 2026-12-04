using System;
using System.Diagnostics;

namespace StreamHub.Windows.Core.Diagnostics;

/// <summary>
/// Security-hardened logger: Debug diagnostics are stripped completely in Release builds,
/// and voucher/token codes are masked before emission.
/// </summary>
public static class SecureLogger
{
    public static string MaskCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return "****";
        return code.Length > 4 ? $"{code[..4]}****" : "****";
    }

    [Conditional("DEBUG")]
    public static void Debug(string tag, string message)
    {
        System.Diagnostics.Debug.WriteLine($"[D/{tag}] {message}");
    }

    public static void Warn(string tag, string message)
    {
        System.Diagnostics.Debug.WriteLine($"[W/{tag}] {message}");
    }

    public static void Error(string tag, string message, Exception? ex = null)
    {
        System.Diagnostics.Debug.WriteLine($"[E/{tag}] {message}{(ex != null ? $" :: {ex.GetType().Name}: {ex.Message}" : string.Empty)}");
    }
}
