using System.Collections.Generic;
using Windows.UI;

namespace StreamHub.Windows.UI.Theme;

public sealed record AppThemeAccent(
    string Key,
    string Label,
    Color Primary,
    Color GradientEnd,
    bool IsEnhanced = false)
{
    // --- Classic Solid Themes (7) ---
    public static readonly AppThemeAccent White = new("WHITE", "White", Color.FromArgb(255, 255, 255, 255), Color.FromArgb(255, 255, 255, 255));
    public static readonly AppThemeAccent Crimson = new("RED", "Crimson", Color.FromArgb(255, 229, 9, 20), Color.FromArgb(255, 229, 9, 20));
    public static readonly AppThemeAccent Ocean = new("OCEAN", "Ocean", Color.FromArgb(255, 0, 122, 255), Color.FromArgb(255, 0, 122, 255));
    public static readonly AppThemeAccent Violet = new("PURPLE", "Violet", Color.FromArgb(255, 157, 78, 221), Color.FromArgb(255, 157, 78, 221));
    public static readonly AppThemeAccent Emerald = new("GREEN", "Emerald", Color.FromArgb(255, 16, 185, 129), Color.FromArgb(255, 16, 185, 129));
    public static readonly AppThemeAccent Amber = new("ORANGE", "Amber", Color.FromArgb(255, 255, 149, 0), Color.FromArgb(255, 255, 149, 0));
    public static readonly AppThemeAccent Rose = new("ROSE", "Rose", Color.FromArgb(255, 255, 45, 85), Color.FromArgb(255, 255, 45, 85));

    // --- Enhanced Dual-Tone Gradients (6) ---
    public static readonly AppThemeAccent Messenger = new("MESSENGER", "Messenger", Color.FromArgb(255, 0, 132, 255), Color.FromArgb(255, 0, 198, 255), true);
    public static readonly AppThemeAccent Amethyst = new("AMETHYST", "Amethyst", Color.FromArgb(255, 168, 85, 247), Color.FromArgb(255, 236, 72, 153), true);
    public static readonly AppThemeAccent Blossom = new("BLOSSOM", "Blossom", Color.FromArgb(255, 255, 94, 126), Color.FromArgb(255, 255, 153, 172), true);
    public static readonly AppThemeAccent Lagoon = new("LAGOON", "Lagoon", Color.FromArgb(255, 0, 201, 255), Color.FromArgb(255, 146, 254, 157), true);
    public static readonly AppThemeAccent Sunset = new("SUNSET", "Sunset", Color.FromArgb(255, 255, 81, 47), Color.FromArgb(255, 240, 152, 25), true);
    public static readonly AppThemeAccent Custom = new("CUSTOM", "Custom", Color.FromArgb(255, 255, 0, 128), Color.FromArgb(255, 121, 40, 202), true);

    public static IReadOnlyList<AppThemeAccent> ClassicThemes { get; } =
        [White, Crimson, Ocean, Violet, Emerald, Amber, Rose];

    public static IReadOnlyList<AppThemeAccent> EnhancedThemes { get; } =
        [Messenger, Amethyst, Blossom, Lagoon, Sunset, Custom];

    public static AppThemeAccent FromKey(string? key) => key?.Trim().ToUpperInvariant() switch
    {
        "WHITE" => White,
        "OCEAN" or "CYAN" or "BLUE" => Ocean,
        "PURPLE" or "VIOLET" => Violet,
        "GREEN" or "EMERALD" => Emerald,
        "ORANGE" or "AMBER" => Amber,
        "ROSE" => Rose,
        "MESSENGER" => Messenger,
        "AMETHYST" => Amethyst,
        "BLOSSOM" => Blossom,
        "LAGOON" => Lagoon,
        "SUNSET" => Sunset,
        "CUSTOM" => Custom,
        _ => Crimson
    };
}
