using System;
using System.IO;
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using global::Windows.ApplicationModel.DataTransfer;

namespace StreamHub.Windows.UI.Pages;

public sealed partial class AboutPage : Page
{
    private string _verLabel = "v4.8.474";
    private string _pipelineLabel = "libmpv Direct3D11 · Active";

    public AboutPage()
    {
        InitializeComponent();
        Loaded += (_, _) => ApplyResponsiveLayout(ActualWidth);
        SizeChanged += (_, e) => ApplyResponsiveLayout(e.NewSize.Width);
        KeyDown += OnPageKeyDown;
    }

    private void ApplyResponsiveLayout(double width)
    {
        if (width <= 0) return;

        bool compactBento = width < 900;
        if (compactBento)
        {
            BentoRightCol.Width = new GridLength(0);
            Grid.SetColumn(DiagnosticsCard, 0);
            Grid.SetRow(DiagnosticsCard, 1);
        }
        else
        {
            BentoRightCol.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetColumn(DiagnosticsCard, 1);
            Grid.SetRow(DiagnosticsCard, 0);
        }

        bool compactLinks = width < 880;
        if (compactLinks)
        {
            LinksRightCol.Width = new GridLength(0);
            Grid.SetColumn(LinkGitHubCard, 0); Grid.SetRow(LinkGitHubCard, 1);
            Grid.SetColumn(LinkIssuesCard, 0); Grid.SetRow(LinkIssuesCard, 2);
            Grid.SetColumn(LinkLicenseCard, 0); Grid.SetRow(LinkLicenseCard, 3);
        }
        else
        {
            LinksRightCol.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetColumn(LinkGitHubCard, 1); Grid.SetRow(LinkGitHubCard, 0);
            Grid.SetColumn(LinkIssuesCard, 0); Grid.SetRow(LinkIssuesCard, 1);
            Grid.SetColumn(LinkLicenseCard, 1); Grid.SetRow(LinkLicenseCard, 1);
        }
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        DispatcherQueue.TryEnqueue(() => ApplyResponsiveLayout(ActualWidth));
        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        _verLabel = ver is not null ? $"v{ver.Major}.{ver.Minor}.{ver.Build}" : "v4.8.458";
        VersionPillText.Text = $"{_verLabel} · Windows x64";
#if DEBUG
        BuildVersionDiagText.Text = $"{_verLabel} (Debug x64)";
#else
        BuildVersionDiagText.Text = $"{_verLabel} (Release x64)";
#endif

        var hasMpv = File.Exists(Path.Combine(AppContext.BaseDirectory, "libmpv-2.dll"));
        _pipelineLabel = hasMpv ? "libmpv Direct3D11 · Active" : "libmpv-2.dll Missing";
        PipelineDiagText.Text = _pipelineLabel;
    }

    private async void OnOpenLinkClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string url && Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            try { await global::Windows.System.Launcher.LaunchUriAsync(uri); } catch { }
        }
    }

    private void OnCopyDiagnosticsClicked(object sender, RoutedEventArgs e)
    {
        var summary =
            $"StreamHub Desktop {_verLabel} (Windows x64)\n" +
            $"OS: {Environment.OSVersion}\n" +
            $"Pipeline: {_pipelineLabel}\n" +
            $"Protocol: Cloudflare Anycast + 2 MB TCP Window\n" +
            $"Storage: DPAPI Local Vault + Edge KV";

        try
        {
            var pkg = new DataPackage();
            pkg.SetText(summary);
            Clipboard.SetContent(pkg);
            CopyDiagBtn.Content = "Copied ✓";
            DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    await System.Threading.Tasks.Task.Delay(1800);
                    if (IsLoaded) CopyDiagBtn.Content = "Copy Info";
                }
                catch { }
            });
        }
        catch { }
    }

    private void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == global::Windows.System.VirtualKey.Escape)
        {
            MainShellPage.ActiveInstance?.NavigateBack();
            e.Handled = true;
        }
    }

    private async void OnCheckUpdatesClicked(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is null) return;
        CheckUpdatesBtn.IsEnabled = false;
        CheckUpdatesBtnText.Text = "Checking...";
        try
        {
            var update = await Data.Api.AppUpdateService.CheckForUpdateAsync();
            if (update is not null)
            {
                await Data.Api.AppUpdateService.PromptUpdateDialogAsync(XamlRoot, update);
            }
            else
            {
                var dlg = new ContentDialog
                {
                    Title = "You're Up to Date",
                    Content = $"StreamHub Desktop {_verLabel} is the latest available release.",
                    CloseButtonText = "OK"
                };
                await UI.Dialogs.DialogHostHelper.TryShowAsync(XamlRoot, dlg);
            }
        }
        finally
        {
            CheckUpdatesBtn.IsEnabled = true;
            CheckUpdatesBtnText.Text = "Check for Updates";
        }
    }

    private void OnBackClicked(object sender, RoutedEventArgs e) =>
        MainShellPage.ActiveInstance?.NavigateBack();
}
