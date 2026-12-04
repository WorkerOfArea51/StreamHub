using System;
using System.IO;
using System.Text.Json;

namespace StreamHub.Windows.UI.Theme;

public sealed class ThemeService
{
    private static readonly string StoreFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "StreamHub",
        "theme_prefs.json");

    public AppThemeAccent CurrentAccent { get; private set; } = AppThemeAccent.Crimson;
    public bool IsAmoledBlack { get; private set; }
    public event Action? ThemeChanged;

    public ThemeService()
    {
        Load();
    }

    public void SetAccent(AppThemeAccent accent)
    {
        CurrentAccent = accent;
        Save();
        ThemeChanged?.Invoke();
    }

    public void SetAmoledBlack(bool enabled)
    {
        IsAmoledBlack = enabled;
        Save();
        ThemeChanged?.Invoke();
    }

    private sealed class ThemePrefsDto
    {
        public string AccentKey { get; set; } = "RED";
        public bool Amoled { get; set; }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(StoreFile)) return;
            var dto = JsonSerializer.Deserialize<ThemePrefsDto>(File.ReadAllText(StoreFile));
            if (dto is null) return;
            IsAmoledBlack = dto.Amoled;
            CurrentAccent = AppThemeAccent.FromKey(dto.AccentKey);
        }
        catch { }
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StoreFile)!);
        var tmp = StoreFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(new ThemePrefsDto
        {
            AccentKey = CurrentAccent.Key,
            Amoled = IsAmoledBlack
        }));
        File.Move(tmp, StoreFile, overwrite: true);
    }
}
