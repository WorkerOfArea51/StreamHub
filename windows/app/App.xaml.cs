using Microsoft.UI.Xaml;
using StreamHub.Windows.Core;

namespace StreamHub.Windows;

public partial class App : Application
{
    private Window? _mainWindow;
    private static System.Threading.Mutex? _singleInstanceMutex;

    public App()
    {
        AppServices.Initialize();
        InitializeComponent();
        UnhandledException += (_, args) =>
        {
            LogFatalException("AppCrash", "Unhandled UI exception", args.Exception, args.Message);
            args.Handled = args.Exception is not OutOfMemoryException and not StackOverflowException;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                LogFatalException("AppDomainCrash", "Unhandled domain exception", ex, ex.Message);
        };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogFatalException("UnobservedTask", "Unobserved task exception", args.Exception, args.Exception.Message);
            args.SetObserved();
        };
    }

    private static void LogFatalException(string tag, string context, System.Exception? ex, string? msg)
    {
        if (ex is not null) Core.Diagnostics.SecureLogger.Error(tag, context, ex);
        try
        {
            var logDir = System.IO.Path.Combine(
                System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),
                "StreamHub");
            System.IO.Directory.CreateDirectory(logDir);
            var safeText = System.Text.RegularExpressions.Regex.Replace(
                $"{msg}\n{ex}",
                @"(https?://[^\s?""']+)\?[^\s""']*",
                "$1?[REDACTED]");
            safeText = System.Text.RegularExpressions.Regex.Replace(
                safeText,
                @"\bsh1\.[A-Za-z0-9._-]+\b",
                "[TOKEN_REDACTED]");
            safeText = System.Text.RegularExpressions.Regex.Replace(
                safeText,
                @"\bSH-[A-Z0-9]{4}-[A-Z0-9]{4}-[A-Z0-9]{4}\b",
                "SH-****-****-****");
            System.IO.File.WriteAllText(
                System.IO.Path.Combine(logDir, "last_error.log"),
                safeText);
        }
        catch { }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _singleInstanceMutex = new System.Threading.Mutex(true, "Local\\StreamHub_Windows_SingleInstance_v1", out bool createdNew);
        if (!createdNew)
        {
            Exit();
            return;
        }
        ApplyThemeResources();
        AppServices.Current.Theme.ThemeChanged += ApplyThemeResources;
        _mainWindow = new MainWindow();
        _mainWindow.Activate();
    }

    public static void ReleaseSingleInstanceLock()
    {
        try
        {
            _singleInstanceMutex?.ReleaseMutex();
        }
        catch { }
        try
        {
            _singleInstanceMutex?.Dispose();
        }
        catch { }
        _singleInstanceMutex = null;
    }

    private void ApplyThemeResources()
    {
        var theme = AppServices.Current.Theme;
        var accent = theme.CurrentAccent;
        var primary = accent.Primary;
        bool isLightAccent = accent == UI.Theme.AppThemeAccent.White ||
                             accent == UI.Theme.AppThemeAccent.Lagoon ||
                             accent == UI.Theme.AppThemeAccent.Amber;

        if (Resources["ShPrimaryBrush"] is Microsoft.UI.Xaml.Media.SolidColorBrush pBrush)
            pBrush.Color = primary;
        if (Resources["ShPrimaryRedBrush"] is Microsoft.UI.Xaml.Media.SolidColorBrush rBrush)
            rBrush.Color = primary;
        if (Resources["ShOnPrimaryBrush"] is Microsoft.UI.Xaml.Media.SolidColorBrush onPrimary)
            onPrimary.Color = isLightAccent
                ? global::Windows.UI.Color.FromArgb(255, 10, 10, 15)
                : global::Windows.UI.Color.FromArgb(255, 255, 255, 255);
        if (Resources["ShPrimaryGradientBrush"] is Microsoft.UI.Xaml.Media.LinearGradientBrush grad && grad.GradientStops.Count >= 2)
        {
            grad.GradientStops[0].Color = primary;
            grad.GradientStops[1].Color = accent.IsEnhanced ? accent.GradientEnd : primary;
        }
        if (Resources["ShBgDarkBrush"] is Microsoft.UI.Xaml.Media.SolidColorBrush bgBrush)
            bgBrush.Color = theme.IsAmoledBlack
                ? global::Windows.UI.Color.FromArgb(255, 0, 0, 0)
                : global::Windows.UI.Color.FromArgb(255, 10, 10, 15);
        if (Resources["ShSurfaceDarkBrush"] is Microsoft.UI.Xaml.Media.SolidColorBrush surfBrush)
            surfBrush.Color = theme.IsAmoledBlack
                ? global::Windows.UI.Color.FromArgb(255, 8, 8, 12)
                : global::Windows.UI.Color.FromArgb(255, 19, 19, 26);
        if (Resources["ShSurfaceBrush"] is Microsoft.UI.Xaml.Media.SolidColorBrush shSurfBrush)
            shSurfBrush.Color = theme.IsAmoledBlack
                ? global::Windows.UI.Color.FromArgb(255, 8, 8, 12)
                : global::Windows.UI.Color.FromArgb(255, 19, 19, 26);
        if (Resources["ShCardSurfaceBrush"] is Microsoft.UI.Xaml.Media.SolidColorBrush cardBrush)
            cardBrush.Color = theme.IsAmoledBlack
                ? global::Windows.UI.Color.FromArgb(255, 10, 10, 16)
                : global::Windows.UI.Color.FromArgb(255, 20, 22, 31);
    }
}
