using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using QRCoder;
using Windows.Storage.Streams;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using StreamHub.Windows.Core;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Core.Security;

namespace StreamHub.Windows.UI.Pages;

public sealed partial class AccessGatePage : Page
{
    private const int DefaultRefreshIntervalSeconds = 240;
    private const int MaxAutoQrRefreshes = 2;
    private const string TelegramBotUrl = "https://t.me/Fil3Stor3_bot";

    private sealed record ActivePairSession(string Token, string PollSecret, DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc);

    private readonly DispatcherQueueTimer _tickTimer;
    private readonly List<ActivePairSession> _recentSessions = new();
    private System.Threading.CancellationTokenSource? _pageCts;
    private int _secondsUntilRefresh = DefaultRefreshIntervalSeconds;
    private int _autoRefreshCount;
    private int _pollCounter;
    private bool _isRefreshingQr;
    private bool _isPolling;

    private static readonly SolidColorBrush DarkQrSurfaceBrush = new(ColorHelper.FromArgb(255, 34, 37, 48));
    private static readonly SolidColorBrush WhiteQrSurfaceBrush = new(Colors.White);

    public AccessGatePage()
    {
        InitializeComponent();
        _tickTimer = DispatcherQueue.CreateTimer();
        _tickTimer.Interval = TimeSpan.FromSeconds(1);
        _tickTimer.Tick += OnTickTimer;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _pageCts?.Cancel();
        _pageCts?.Dispose();
        _pageCts = new System.Threading.CancellationTokenSource();
        _recentSessions.Clear();
        _autoRefreshCount = 0;
        _tickTimer.Start();
        _ = RefreshQrCodeAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _tickTimer.Stop();
        _pageCts?.Cancel();
        _pageCts?.Dispose();
        _pageCts = null;
        base.OnNavigatedFrom(e);
    }

    private void OnManualRefreshQrClicked(object sender, RoutedEventArgs e)
    {
        _autoRefreshCount = 0;
        _ = RefreshQrCodeAsync();
    }

    private async Task RefreshQrCodeAsync()
    {
        var ct = _pageCts?.Token ?? System.Threading.CancellationToken.None;
        if (_isRefreshingQr || ct.IsCancellationRequested) return;
        _isRefreshingQr = true;
        _secondsUntilRefresh = DefaultRefreshIntervalSeconds;

        try
        {
            if (QrCodeImage.Source is null)
            {
                QrSurfaceBorder.Background = DarkQrSurfaceBrush;
                QrPlaceholderPanel.Visibility = Visibility.Visible;
                QrLoadingRing.IsActive = true;
                QrPlaceholderText.Text = "Loading QR...";
            }

            var pcId = WindowsDeviceIdentity.GetHashedDeviceId();
            var pcModel = WindowsDeviceIdentity.GetDeviceModelLabel();
            var session = await AppServices.Current.PairingClient.CreatePairSessionAsync(pcId, pcModel, ct);
            if (ct.IsCancellationRequested) return;

            if (session is null || !session.Ok || string.IsNullOrWhiteSpace(session.QrPayload))
            {
                _secondsUntilRefresh = 25;
                if (QrCodeImage.Source is null)
                {
                    QrSurfaceBorder.Background = DarkQrSurfaceBrush;
                    QrCodeImage.Visibility = Visibility.Collapsed;
                    QrPlaceholderPanel.Visibility = Visibility.Visible;
                    QrLoadingRing.IsActive = false;
                    QrPlaceholderText.Text = "QR offline\n(Deploy Edge Worker)";
                }
                ShortCodeBadge.Visibility = Visibility.Collapsed;
                QrRefreshCountdownText.Text = $"Retrying in {_secondsUntilRefresh}s";
                return;
            }

            var validSec = Math.Clamp(session.ExpiresInSec, 60, 600);
            _secondsUntilRefresh = Math.Max(45, validSec - 45);
            var now = DateTimeOffset.UtcNow;
            _recentSessions.Insert(0, new ActivePairSession(session.Token, session.PollSecret, now, now.AddSeconds(validSec)));
            _recentSessions.RemoveAll(s => s.ExpiresUtc < now);
            if (_recentSessions.Count > 2) _recentSessions.RemoveRange(2, _recentSessions.Count - 2);

            await RenderQrBitmapAsync(session.QrPayload);
            if (ct.IsCancellationRequested) return;

            if (!string.IsNullOrWhiteSpace(session.ShortCode))
            {
                var sc = session.ShortCode.Trim().ToUpperInvariant();
                ShortCodeText.Text = sc.Length == 6 && !sc.Contains('-') ? $"{sc[..3]}-{sc[3..]}" : sc;
                ShortCodeBadge.Visibility = Visibility.Visible;
            }
            else
            {
                ShortCodeBadge.Visibility = Visibility.Collapsed;
            }

            QrSurfaceBorder.Background = WhiteQrSurfaceBrush;
            QrPlaceholderPanel.Visibility = Visibility.Collapsed;
            QrLoadingRing.IsActive = false;
            QrCodeImage.Visibility = Visibility.Visible;
            QrStatusText.Text = "Scan QR or enter link code in Android → Link PC";
            QrRefreshCountdownText.Text = $"Auto-refreshing in {_secondsUntilRefresh}s";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Core.Diagnostics.SecureLogger.Warn("AccessGate", $"QR refresh skipped: {ex.Message}");
        }
        finally
        {
            _isRefreshingQr = false;
        }
    }

    private async Task RenderQrBitmapAsync(string payload)
    {
        using var generator = new QRCodeGenerator();
        using var qrData = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        var pngQr = new PngByteQRCode(qrData);
        var bytes = pngQr.GetGraphic(10);

        using var memStream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(memStream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
            await writer.FlushAsync();
            writer.DetachStream();
        }
        memStream.Seek(0);

        var bmp = new BitmapImage();
        await bmp.SetSourceAsync(memStream);
        QrCodeImage.Source = bmp;
    }

    private async void OnTickTimer(DispatcherQueueTimer sender, object args)
    {
        var ct = _pageCts?.Token ?? System.Threading.CancellationToken.None;
        if (ct.IsCancellationRequested) return;

        try
        {
            _secondsUntilRefresh--;
            if (_secondsUntilRefresh <= 0)
            {
                if (_autoRefreshCount < MaxAutoQrRefreshes)
                {
                    _autoRefreshCount++;
                    _secondsUntilRefresh = DefaultRefreshIntervalSeconds;
                    _ = RefreshQrCodeAsync();
                }
                else
                {
                    _secondsUntilRefresh = 0;
                    QrRefreshCountdownText.Text = "QR idle — click Refresh QR when ready";
                }
            }
            else
            {
                QrRefreshCountdownText.Text = QrCodeImage.Source is null
                    ? $"Retrying in {_secondsUntilRefresh}s"
                    : $"Auto-refreshing in {_secondsUntilRefresh}s";
            }

            _pollCounter++;
            if (_pollCounter % 2 != 0 || _isPolling || _recentSessions.Count == 0) return;

            _isPolling = true;
            try
            {
                var snapshot = _recentSessions.ToArray();
                foreach (var session in snapshot)
                {
                    if (ct.IsCancellationRequested) return;
                    var poll = await AppServices.Current.PairingClient.PollPairSessionAsync(session.Token, session.PollSecret, ct);
                    if (poll is null || ct.IsCancellationRequested) continue;

                    if (poll.Status is "EXPIRED" or "UNAUTHORIZED" or "CONSUMED")
                    {
                        _recentSessions.Remove(session);
                        continue;
                    }

                    if (poll.Status == "APPROVED" && poll.Grant is not null)
                    {
                        _tickTimer.Stop();
                        QrStatusText.Text = "✓ Approved! Launching StreamHub...";
                        AppServices.Current.AccessGate.ApplyQrPairingGrant(poll.Grant);
                        AppServices.Current.ProfileSync.ApplyIncomingSync(poll.SyncPayload);
                        if (MainWindow.ActiveInstance is not null)
                            await MainWindow.ActiveInstance.CompleteLoginWithSplashAsync();
                        return;
                    }
                }
            }
            finally
            {
                _isPolling = false;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Core.Diagnostics.SecureLogger.Warn("AccessGate", $"Poll tick warning: {ex.Message}");
        }
    }

    private void OnInputKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == global::Windows.System.VirtualKey.Enter) _ = AttemptUnlockAsync();
    }

    private void OnUnlockClicked(object sender, RoutedEventArgs e) => _ = AttemptUnlockAsync();

    private async void OnGetCodeTelegramClicked(object sender, RoutedEventArgs e)
    {
        try { await global::Windows.System.Launcher.LaunchUriAsync(new Uri(TelegramBotUrl)); }
        catch { }
    }

    private async Task AttemptUnlockAsync()
    {
        var ct = _pageCts?.Token ?? System.Threading.CancellationToken.None;
        var code = CodeInputBox.Password;
        UnlockButton.IsEnabled = false;
        StatusText.Visibility = Visibility.Collapsed;

        var result = await AppServices.Current.AccessGate.VerifyAndUnlockAsync(code, ct);
        if (ct.IsCancellationRequested || !IsLoaded) return;
        UnlockButton.IsEnabled = true;

        switch (result)
        {
            case VoucherVerificationResult.Success:
                _tickTimer.Stop();
                if (MainWindow.ActiveInstance is not null)
                    await MainWindow.ActiveInstance.CompleteLoginWithSplashAsync();
                break;
            case VoucherVerificationResult.InvalidCode:
                ShowError("Invalid access code. Verify your code or request one on Telegram.");
                break;
            case VoucherVerificationResult.Expired:
                ShowError("This 30-day VIP pass has expired. Renew via Telegram bot.");
                break;
            case VoucherVerificationResult.BoundToAnotherDevice:
                ShowError("This access code is already bound to another PC. Sharing is blocked.");
                break;
            case VoucherVerificationResult.Error err:
                ShowError($"Verification error: {err.Message}");
                break;
        }
    }

    private void ShowError(string message)
    {
        StatusText.Text = message;
        StatusText.Visibility = Visibility.Visible;
    }
}
