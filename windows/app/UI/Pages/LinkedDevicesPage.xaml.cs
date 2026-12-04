using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using StreamHub.Windows.Core;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Core.Security;
using StreamHub.Windows.UI.Dialogs;

namespace StreamHub.Windows.UI.Pages;

public sealed partial class LinkedDevicesPage : Page
{
    private readonly string _thisPcId = WindowsDeviceIdentity.GetHashedDeviceId();
    private List<LinkedPcSessionDto> _sessions = new();
    private bool _isBusy;

    public LinkedDevicesPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ThisDeviceNameText.Text = WindowsDeviceIdentity.GetDeviceModelLabel();
        var gate = AppServices.Current.AccessGate;
        PassInfoText.Text = gate.RemainingDays > 0
            ? $"VIP Pass · {gate.RemainingDays} days left"
            : "Permanent / Owner Access";
        _ = RefreshSessionsAsync();
    }

    private void OnBackClicked(object sender, RoutedEventArgs e) =>
        MainShellPage.ActiveInstance?.NavigateBack();

    private void OnRefreshClicked(object sender, RoutedEventArgs e) =>
        _ = RefreshSessionsAsync();

    private void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == global::Windows.System.VirtualKey.Escape)
        {
            MainShellPage.ActiveInstance?.NavigateBack();
            e.Handled = true;
        }
    }

    private async Task RefreshSessionsAsync()
    {
        LoadingRing.Visibility = Visibility.Visible;
        LoadingRing.IsActive = true;
        ErrorBannerText.Visibility = Visibility.Collapsed;
        EmptySessionsCard.Visibility = Visibility.Collapsed;
        SessionsListPanel.Children.Clear();

        try
        {
            var gate = AppServices.Current.AccessGate;
            var adminToken = AppServices.Current.AdminGate.GetValidAdminToken() ?? string.Empty;
            var res = await AppServices.Current.PairingClient.FetchLinkedSessionsAsync(gate.SyncToken, adminToken);
            _sessions = res?.Sessions ?? new List<LinkedPcSessionDto>();
            RenderSessions();
        }
        catch (Exception ex)
        {
            ErrorBannerText.Text = $"Unable to load active sessions: {ex.Message}";
            ErrorBannerText.Visibility = Visibility.Visible;
        }
        finally
        {
            LoadingRing.IsActive = false;
            LoadingRing.Visibility = Visibility.Collapsed;
        }
    }

    private void RenderSessions()
    {
        SessionsListPanel.Children.Clear();
        var others = _sessions.Where(s => !string.Equals(s.PcDeviceId, _thisPcId, StringComparison.OrdinalIgnoreCase)).ToList();
        TerminateAllBtn.Visibility = others.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (_sessions.Count == 0)
        {
            EmptySessionsCard.Visibility = Visibility.Visible;
            return;
        }

        EmptySessionsCard.Visibility = Visibility.Collapsed;
        foreach (var session in _sessions)
        {
            bool isCurrent = string.Equals(session.PcDeviceId, _thisPcId, StringComparison.OrdinalIgnoreCase);
            SessionsListPanel.Children.Add(BuildSessionCard(session, isCurrent));
        }
    }

    private Border BuildSessionCard(LinkedPcSessionDto session, bool isCurrent)
    {
        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconBorder = new Border
        {
            Width = 42,
            Height = 42,
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(ColorHelper.FromArgb(30, 56, 189, 248))
        };
        iconBorder.Child = new FontIcon
        {
            Glyph = "\uE977",
            FontSize = 18,
            Foreground = new SolidColorBrush(ColorHelper.FromArgb(255, 56, 189, 248)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(iconBorder, 0);

        var title = string.IsNullOrWhiteSpace(session.PcDeviceModel) ? "Windows PC" : session.PcDeviceModel;
        if (isCurrent) title += " (This PC)";

        var lastActive = session.LastActiveAt > 0
            ? FormatRelativeTime(session.LastActiveAt)
            : "Recently active";
        var subLine = string.IsNullOrWhiteSpace(session.PhoneModel)
            ? lastActive
            : $"{lastActive} · Linked via {session.PhoneModel}";

        var infoStack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        infoStack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Colors.White)
        });
        infoStack.Children.Add(new TextBlock
        {
            Text = subLine,
            FontSize = 12,
            Foreground = new SolidColorBrush(isCurrent
                ? ColorHelper.FromArgb(255, 74, 222, 128)
                : ColorHelper.FromArgb(255, 148, 163, 184))
        });
        Grid.SetColumn(infoStack, 1);

        var actionBtn = new Button
        {
            Content = isCurrent ? "Sign Out" : "Terminate",
            Background = new SolidColorBrush(ColorHelper.FromArgb(36, 239, 68, 68)),
            BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(85, 239, 68, 68)),
            BorderThickness = new Thickness(1),
            Foreground = new SolidColorBrush(ColorHelper.FromArgb(255, 252, 165, 165)),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 7, 12, 7),
            VerticalAlignment = VerticalAlignment.Center
        };
        actionBtn.Click += async (_, _) =>
        {
            if (isCurrent)
                await SignOutCurrentAsync();
            else
                await TerminateSpecificAsync(session);
        };
        Grid.SetColumn(actionBtn, 2);

        grid.Children.Add(iconBorder);
        grid.Children.Add(infoStack);
        grid.Children.Add(actionBtn);

        return new Border
        {
            Background = new SolidColorBrush(ColorHelper.FromArgb(255, 23, 25, 35)),
            BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 37, 40, 55)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(16),
            Child = grid
        };
    }

    private async void OnSignOutThisPcClicked(object sender, RoutedEventArgs e) =>
        await SignOutCurrentAsync();

    private async Task SignOutCurrentAsync()
    {
        if (_isBusy || XamlRoot is null) return;
        var dlg = new ContentDialog
        {
            Title = "Sign Out This PC?",
            Content = "This Windows PC will be signed out and removed from your active linked devices.",
            PrimaryButtonText = "Sign Out",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        if (await DialogHostHelper.TryShowAsync(XamlRoot, dlg) != ContentDialogResult.Primary) return;

        _isBusy = true;
        try
        {
            await AppServices.Current.AccessGate.SignOutAsync(AppServices.Current.PairingClient);
            MainWindow.ActiveInstance?.NavigateInitialRoute();
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task TerminateSpecificAsync(LinkedPcSessionDto session)
    {
        if (_isBusy || XamlRoot is null) return;
        var dlg = new ContentDialog
        {
            Title = "Terminate Session?",
            Content = $"Sign out \"{session.PcDeviceModel}\" remotely?",
            PrimaryButtonText = "Terminate",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        if (await DialogHostHelper.TryShowAsync(XamlRoot, dlg) != ContentDialogResult.Primary) return;

        _isBusy = true;
        try
        {
            var gate = AppServices.Current.AccessGate;
            var adminToken = AppServices.Current.AdminGate.GetValidAdminToken() ?? string.Empty;
            var ok = await AppServices.Current.PairingClient.TerminateSessionAsync(session.PcDeviceId, gate.SyncToken, adminToken);
            if (ok)
                await RefreshSessionsAsync();
            else
            {
                ErrorBannerText.Text = "Failed to terminate remote session.";
                ErrorBannerText.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async void OnTerminateAllOtherClicked(object sender, RoutedEventArgs e)
    {
        if (_isBusy || XamlRoot is null) return;
        var others = _sessions.Where(s => !string.Equals(s.PcDeviceId, _thisPcId, StringComparison.OrdinalIgnoreCase)).ToList();
        if (others.Count == 0) return;

        var dlg = new ContentDialog
        {
            Title = "Terminate All Other Sessions?",
            Content = $"This will remotely sign out {others.Count} other Windows PC session(s).",
            PrimaryButtonText = "Terminate All",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        if (await DialogHostHelper.TryShowAsync(XamlRoot, dlg) != ContentDialogResult.Primary) return;

        _isBusy = true;
        try
        {
            var gate = AppServices.Current.AccessGate;
            var adminToken = AppServices.Current.AdminGate.GetValidAdminToken() ?? string.Empty;
            foreach (var other in others)
                await AppServices.Current.PairingClient.TerminateSessionAsync(other.PcDeviceId, gate.SyncToken, adminToken);
            await RefreshSessionsAsync();
        }
        finally
        {
            _isBusy = false;
        }
    }

    private static string FormatRelativeTime(long epochMs)
    {
        var diff = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(epochMs);
        if (diff.TotalMinutes < 1) return "Active now";
        if (diff.TotalMinutes < 60) return $"{(int)diff.TotalMinutes}m ago";
        if (diff.TotalHours < 24) return $"{(int)diff.TotalHours}h ago";
        return $"{(int)diff.TotalDays}d ago";
    }
}
