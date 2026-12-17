using System;
using System.Linq;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using StreamHub.Windows.Core;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Input;
using StreamHub.Windows.NativeOS;
using StreamHub.Windows.UI.Pages;

namespace StreamHub.Windows;

public sealed partial class MainWindow : Window
{
    public static MainWindow? ActiveInstance { get; private set; }

    private readonly DispatcherQueue _uiQueue;
    private readonly DispatcherQueueTimer _sessionHealthTimer;
    private readonly DispatcherQueueTimer _fullscreenHideTimer;
    private readonly KeyboardShortcutRouter _keyboardRouter = new();
    private readonly GamepadController _gamepadController = new();
    private bool _isFullscreen;
    private bool _isPotMenuOpen;
    private bool _isPointerInsideTitleBar;
    private bool? _isGateWindowMode;
    private bool _wasMaximizedBeforeFullscreen;
    private global::Windows.Graphics.RectInt32? _boundsBeforeFullscreen;
    private bool _wasFullscreenBeforeMini;
    private bool _wasMaximizedBeforeGate;
    private global::Windows.Graphics.RectInt32? _boundsBeforeGate;
    private DateTimeOffset _lastAutoSyncUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastProfilePullUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastBroadcastPullUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastSessionCheckUtc = DateTimeOffset.MinValue;
    private int _isCheckingSession;
    private UI.Player.MiniPlayerWindow? _miniPlayerWindow;
    private bool _confirmedCloseWithDownloads;
    private bool _isClosePromptOpen;
    private bool _isPinnedAlwaysOnTop;
    private bool _isWindowActive = true;
    private bool _wasMinimized;
    private DateTimeOffset _lastOpenPlayerUtc = DateTimeOffset.MinValue;
    private global::Windows.Graphics.RectInt32? _lastNonMinimizedBounds;
    private global::Windows.Graphics.RectInt32? _lastWorkArea;

    public bool IsFullscreen => _isFullscreen;
    public global::Windows.Graphics.RectInt32? LastNonMinimizedBounds => _lastNonMinimizedBounds;
    public global::Windows.Graphics.RectInt32? LastWorkArea => _lastWorkArea;
    public bool IsPotMenuOpen => _isPotMenuOpen;
    public bool IsPinnedAlwaysOnTop => _isPinnedAlwaysOnTop;
    public bool IsPlayerActive => RootFrame.CurrentSourcePageType == typeof(PlayerPage);
    public bool IsMiniPlayerActive => _miniPlayerWindow is not null;
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush PinActiveBrush =
        new(Microsoft.UI.ColorHelper.FromArgb(255, 250, 204, 21));
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush PinInactiveBrush =
        new(Microsoft.UI.ColorHelper.FromArgb(180, 203, 213, 225));

    public void SetPlayerHeaderTitle(string? title)
    {
        bool active = !string.IsNullOrWhiteSpace(title);
        PlayerHeaderPanel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        PlayerTitleText.Text = title ?? string.Empty;
        PinAlwaysOnTopButton.Visibility = active && !_isFullscreen ? Visibility.Visible : Visibility.Collapsed;
        if (!active && _isPinnedAlwaysOnTop)
            SetPinAlwaysOnTop(false);
    }

    public void TogglePinAlwaysOnTop() => SetPinAlwaysOnTop(!_isPinnedAlwaysOnTop);

    private void SetPinAlwaysOnTop(bool pinned)
    {
        _isPinnedAlwaysOnTop = pinned;
        WindowBackdropHelper.SetWindowAlwaysOnTop(this, pinned);
        PinAlwaysOnTopIcon.Foreground = pinned ? PinActiveBrush : PinInactiveBrush;
        PinAlwaysOnTopButton.Background = pinned ? MenuShortcutBg : MenuTransparentBrush;
    }

    public void EnsureCurrentPageKeyboardFocus() => EnsureCurrentPageKeyboardFocus(force: true);

    public void EnsureCurrentPageKeyboardFocus(bool force)
    {
        try
        {
            if (WindowBackdropHelper.IsWindowMinimized(this) || RootLayout.XamlRoot is null) return;
            var focused = FocusManager.GetFocusedElement(RootLayout.XamlRoot);
            if (focused is TextBox or PasswordBox) return;
            if (!force && focused is not null) return;
            var target = RootFrame.Content is MainShellPage shell && shell.ActiveInnerPage is Control inner
                ? inner
                : RootFrame.Content as Control;
            if (target is not null)
            {
                target.IsTabStop = true;
                target.Focus(FocusState.Programmatic);
            }
        }
        catch { }
    }

    private void OnPinAlwaysOnTopClicked(object sender, RoutedEventArgs e)
    {
        TogglePinAlwaysOnTop();
        if (RootFrame.Content is PlayerPage activePlayer)
            activePlayer.NotifyPinStateChanged(_isPinnedAlwaysOnTop);
        EnsureCurrentPageKeyboardFocus();
    }

    public void RevealFullscreenTitleBarFromVideoHost(bool topHotZone)
    {
        if (!_isFullscreen) return;
        if (topHotZone)
        {
            _fullscreenHideTimer.Stop();
            SetFullscreenBarVisible(true);
        }
        else if (!_isPotMenuOpen && !_isPointerInsideTitleBar && TitleBarGrid.Visibility == Visibility.Visible)
        {
            if (!_fullscreenHideTimer.IsRunning)
                _fullscreenHideTimer.Start();
        }
    }

    public void HandleMouseBack()
    {
        if (_isFullscreen) ToggleFullscreen();
        if (RootFrame.CanGoBack)
        {
            RootFrame.GoBack();
            return;
        }
        if (RootFrame.Content is MainShellPage shell && shell.CanGoBackInShell)
            shell.NavigateBack();
    }
    public void PauseMiniPlayer() => _miniPlayerWindow?.PauseIfPlaying();
    public event Action<bool>? FullscreenChanged;
    public event Action? BoundsChanged;
    public KeyboardShortcutRouter Keyboard => _keyboardRouter;
    public GamepadController Gamepad => _gamepadController;

    public MainWindow()
    {
        ActiveInstance = this;
        _uiQueue = DispatcherQueue.GetForCurrentThread();
        InitializeComponent();

        WindowBackdropHelper.ConfigureStreamHubWindow(this);
        SetTitleBar(TitleBarDragArea);
        AppWindow.Changed += (_, args) =>
        {
            try
            {
                bool isMinimized = WindowBackdropHelper.IsWindowMinimized(this);
                bool justMinimized = isMinimized && !_wasMinimized;
                _wasMinimized = isMinimized;
                if (isMinimized)
                {
                    if (_sessionHealthTimer is { IsRunning: true }) _sessionHealthTimer.Stop();
                }
                else if (_sessionHealthTimer is { IsRunning: false })
                {
                    _sessionHealthTimer.Start();
                }

                if (!isMinimized && _pendingFullscreenPresenterReset)
                {
                    _pendingFullscreenPresenterReset = false;
                    WindowBackdropHelper.SetFullscreen(this, false, _wasMaximizedBeforeFullscreen, _boundsBeforeFullscreen);
                    if (_isPinnedAlwaysOnTop)
                        WindowBackdropHelper.SetWindowAlwaysOnTop(this, true);
                }

                if (!isMinimized && (args.DidPositionChange || args.DidSizeChange || args.DidPresenterChange))
                {
                    _lastNonMinimizedBounds = WindowBackdropHelper.GetWindowBounds(this);
                    _lastWorkArea = WindowBackdropHelper.GetWorkAreaForWindow(this);
                }

                if (args.DidPositionChange || args.DidSizeChange || args.DidPresenterChange)
                    BoundsChanged?.Invoke();

                if ((args.DidPresenterChange || justMinimized) &&
                    isMinimized &&
                    _miniPlayerWindow is null &&
                    AppServices.Current.AccessGate.IsUnlocked &&
                    AppServices.Current.StorageAndPrefs.AutoPipEnabled &&
                    RootFrame.Content is PlayerPage activePlayer &&
                    !AppServices.Current.PlayerEngine.IsPaused)
                {
                    activePlayer.TryEnterMiniPlayer();
                }
            }
            catch (Exception ex)
            {
                Core.Diagnostics.SecureLogger.Warn("MainWindow", $"AppWindow.Changed ignored: {ex.Message}");
            }
        };

        // Catch pointer coordinates near top edge even over scrollable catalog grids or media surfaces
        RootLayout.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnRootPointerMoved), true);
        RootLayout.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnRootPointerPressed), true);
        RootLayout.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnWindowKeyDown), true);
        RootLayout.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler(OnWindowKeyUp), true);

        var f11Accel = new KeyboardAccelerator { Key = global::Windows.System.VirtualKey.F11 };
        f11Accel.Invoked += (_, args) =>
        {
            if (args.Handled) return;
            args.Handled = true;
            ToggleFullscreen();
        };
        var escAccel = new KeyboardAccelerator { Key = global::Windows.System.VirtualKey.Escape };
        escAccel.Invoked += (_, args) =>
        {
            if (args.Handled) return;
            var focused = RootLayout.XamlRoot is not null ? FocusManager.GetFocusedElement(RootLayout.XamlRoot) : null;
            if (focused is TextBox or PasswordBox) return;
            args.Handled = true;
            HandleEscape();
        };
        RootLayout.KeyboardAccelerators.Add(f11Accel);
        RootLayout.KeyboardAccelerators.Add(escAccel);
        RootLayout.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;

        RootFrame.Navigated += (_, _) => EnsureCurrentPageKeyboardFocus();

        // Always boot unobtrusively at Steam compact size on SplashPage so there is never a blank window or login flash
        ApplyWindowMode(isGate: true);
        RootFrame.Navigate(typeof(SplashPage), "Starting StreamHub...", new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());

        _keyboardRouter.FullscreenToggleRequested += ToggleFullscreen;
        _keyboardRouter.EscapeRequested += HandleEscape;
        _gamepadController.ConnectionChanged += OnGamepadConnectionChanged;
        _gamepadController.ActionTriggered += OnGlobalGamepadAction;

        _sessionHealthTimer = _uiQueue.CreateTimer();
        _sessionHealthTimer.Interval = TimeSpan.FromSeconds(15);
        _sessionHealthTimer.Tick += OnSessionHealthTick;
        _sessionHealthTimer.Start();

        AppServices.Current.AccessGate.UnlockStateChanged += unlocked =>
        {
            if (!unlocked)
                _uiQueue.TryEnqueue(NavigateInitialRoute);
        };

        _fullscreenHideTimer = _uiQueue.CreateTimer();
        _fullscreenHideTimer.Interval = TimeSpan.FromMilliseconds(550);
        _fullscreenHideTimer.IsRepeating = false;
        _fullscreenHideTimer.Tick += (_, _) =>
        {
            if (_isFullscreen && !_isPotMenuOpen && !_isPointerInsideTitleBar)
            {
                SetFullscreenBarVisible(false);
            }
        };

        Activated += OnWindowActivated;
        AppWindow.Closing += OnAppWindowClosing;

        Closed += (_, _) =>
        {
            if (RootFrame.Content is PlayerPage activePlayer)
            {
                activePlayer.CommitProgressOnAppExit();
                activePlayer.ShutdownOverlaysForExit();
            }
            AppServices.Current.StorageAndPrefs.FlushPendingSave();
            _miniPlayerWindow?.CommitExitAndStop();
            _miniPlayerWindow?.Close();
            _miniPlayerWindow = null;
            _sessionHealthTimer.Stop();
            _fullscreenHideTimer.Stop();
            UI.Controls.MarqueeTextControl.Shutdown();
            _gamepadController.ActionTriggered -= OnGlobalGamepadAction;
            _gamepadController.Dispose();
            AppServices.Current.Dispose();
            ActiveInstance = null;
            App.ReleaseSingleInstanceLock();
            Application.Current.Exit();
        };

        _ = BootstrapAsync();
    }

    private async void OnAppWindowClosing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        if (_confirmedCloseWithDownloads) return;
        bool hasActiveDownloads = AppServices.Current.Downloads.GetAll()
            .Any(d => d.Status is DownloadItemStatus.Downloading or DownloadItemStatus.Queued);
        if (!hasActiveDownloads) return;

        if (_isClosePromptOpen)
        {
            args.Cancel = true;
            return;
        }
        if (RootLayout.XamlRoot is null)
        {
            AppServices.Current.Downloads.PauseAll();
            return;
        }

        args.Cancel = true;
        _isClosePromptOpen = true;
        try
        {
            var dlg = new ContentDialog
            {
                Title = "Active Offline Downloads",
                Content = "Downloads are still in progress. Pause transfers and close StreamHub?",
                PrimaryButtonText = "Pause & Exit",
                CloseButtonText = "Keep Downloading",
                DefaultButton = ContentDialogButton.Close
            };
            if (await UI.Dialogs.DialogHostHelper.TryShowAsync(RootLayout.XamlRoot, dlg) == ContentDialogResult.Primary)
            {
                _confirmedCloseWithDownloads = true;
                AppServices.Current.Downloads.PauseAll();
                Close();
            }
        }
        catch { }
        finally
        {
            _isClosePromptOpen = false;
        }
    }

    private async System.Threading.Tasks.Task BootstrapAsync()
    {
        var bootStartedUtc = DateTimeOffset.UtcNow;
        try
        {
            UpdateSplashStatus("Loading local library...");
            AppServices.Current.Downloads.Initialize();
            await AppServices.Current.Catalog.WarmStartFromDiskAsync();

            UpdateSplashStatus("Verifying access pass...");
            await AppServices.Current.AccessGate.InitializeAsync();

            if (AppServices.Current.AccessGate.IsUnlocked)
            {
                UpdateSplashStatus("Syncing your profile & catalog...");
                System.Threading.Tasks.Task syncTask;
                if (AppServices.Current.Catalog.Items.Count == 0)
                {
                    syncTask = System.Threading.Tasks.Task.Run(async () =>
                    {
                        await AppServices.Current.Catalog.SyncFromCloudAsync().ConfigureAwait(false);
                        await AppServices.Current.ProfileSync.PullAndMergeAsync().ConfigureAwait(false);
                    });
                }
                else
                {
                    syncTask = System.Threading.Tasks.Task.WhenAll(
                        AppServices.Current.Catalog.SyncFromCloudAsync(),
                        AppServices.Current.ProfileSync.PullAndMergeAsync());
                }
                await System.Threading.Tasks.Task.WhenAny(syncTask, System.Threading.Tasks.Task.Delay(1200));
            }

            // Keep Splash visible for at least 650ms so transitions feel intentional like Steam (no flicker)
            var elapsedMs = (DateTimeOffset.UtcNow - bootStartedUtc).TotalMilliseconds;
            if (elapsedMs < 650)
            {
                await System.Threading.Tasks.Task.Delay((int)(650 - elapsedMs));
            }

            _uiQueue.TryEnqueue(NavigateInitialRoute);
        }
        catch (Exception ex)
        {
            Core.Diagnostics.SecureLogger.Error("Bootstrap", "Bootstrap failed", ex);
            _uiQueue.TryEnqueue(NavigateInitialRoute);
        }
    }

    public async System.Threading.Tasks.Task CompleteLoginWithSplashAsync()
    {
        var loginStartedUtc = DateTimeOffset.UtcNow;
        _uiQueue.TryEnqueue(() =>
        {
            ApplyWindowMode(isGate: true);
            RootFrame.Navigate(typeof(SplashPage), "Signed in! Syncing profile & library...", new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
            RootFrame.BackStack.Clear();
        });

        try
        {
            System.Threading.Tasks.Task syncTask;
            if (AppServices.Current.Catalog.Items.Count == 0)
            {
                syncTask = System.Threading.Tasks.Task.Run(async () =>
                {
                    await AppServices.Current.Catalog.SyncFromCloudAsync().ConfigureAwait(false);
                    await AppServices.Current.ProfileSync.PullAndMergeAsync().ConfigureAwait(false);
                });
            }
            else
            {
                syncTask = System.Threading.Tasks.Task.WhenAll(
                    AppServices.Current.Catalog.SyncFromCloudAsync(),
                    AppServices.Current.ProfileSync.PullAndMergeAsync());
            }
            await System.Threading.Tasks.Task.WhenAny(syncTask, System.Threading.Tasks.Task.Delay(2500));
        }
        catch (Exception ex)
        {
            Core.Diagnostics.SecureLogger.Warn("LoginSplash", $"Initial sync warning: {ex.Message}");
        }

        var elapsedMs = (DateTimeOffset.UtcNow - loginStartedUtc).TotalMilliseconds;
        if (elapsedMs < 750)
        {
            await System.Threading.Tasks.Task.Delay((int)(750 - elapsedMs));
        }

        UpdateSplashStatus("Launching StreamHub...");
        await System.Threading.Tasks.Task.Delay(150);
        _uiQueue.TryEnqueue(NavigateInitialRoute);
    }

    private void UpdateSplashStatus(string text)
    {
        _uiQueue.TryEnqueue(() =>
        {
            if (RootFrame.Content is SplashPage splash)
                splash.SetStatus(text);
        });
    }

    public void NavigateInitialRoute()
    {
        var isUnlocked = AppServices.Current.AccessGate.IsUnlocked;
        var targetIsGate = !isUnlocked;
        var targetPage = isUnlocked ? typeof(MainShellPage) : typeof(AccessGatePage);

        if (targetIsGate)
        {
            MainShellPage.ActiveInstance?.ResetShellOnLock();
            if (RootFrame.Content is PlayerPage activePlayer)
            {
                activePlayer.CommitProgressOnAppExit();
                activePlayer.ShutdownOverlaysForExit();
            }
            if (_miniPlayerWindow is not null)
            {
                _miniPlayerWindow.CommitExitAndStop();
                _miniPlayerWindow.Close();
                _miniPlayerWindow = null;
            }
        }

        var modeChanged = _isGateWindowMode.HasValue && _isGateWindowMode.Value != targetIsGate;

        if (modeChanged)
        {
            // Hide window briefly across Steam compact -> full shell resize so SplashPage never renders in the top-left of a black frame
            WindowBackdropHelper.SetHwndVisibilityNoActivate(WinRT.Interop.WindowNative.GetWindowHandle(this), false);
            RootFrame.Visibility = Visibility.Collapsed;
            ApplyWindowMode(isGate: targetIsGate);
            RootFrame.Navigate(targetPage, null, new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
            RootFrame.BackStack.Clear();
            RootFrame.Opacity = 1;
            _uiQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                RootFrame.Visibility = Visibility.Visible;
                WindowBackdropHelper.SetHwndVisibilityNoActivate(WinRT.Interop.WindowNative.GetWindowHandle(this), true);
                if (isUnlocked && RootLayout.XamlRoot is not null)
                    _ = Data.Api.AppUpdateService.CheckOnStartupOnceAsync(RootLayout.XamlRoot);
            });
            return;
        }

        ApplyWindowMode(isGate: targetIsGate);
        if (RootFrame.CurrentSourcePageType != targetPage)
        {
            RootFrame.Navigate(targetPage, null, new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
            RootFrame.BackStack.Clear();
        }
        if (isUnlocked && RootLayout.XamlRoot is not null)
            _ = Data.Api.AppUpdateService.CheckOnStartupOnceAsync(RootLayout.XamlRoot);
    }

    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush GateTitleBrush =
        new(Microsoft.UI.ColorHelper.FromArgb(255, 20, 22, 29));
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush FullscreenHoverBarBrush =
        new(Microsoft.UI.ColorHelper.FromArgb(238, 12, 13, 18));
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush TransparentBrush =
        new(Microsoft.UI.Colors.Transparent);

    private Microsoft.UI.Xaml.Media.Brush AppCanvasBrush =>
        (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["ShBgDarkBrush"];

    private void ApplyWindowMode(bool isGate)
    {
        if (_isGateWindowMode == isGate) return;

        if (isGate)
        {
            // Remember user's desktop size/maximized state before collapsing down to Gate (and exit fullscreen safely)
            if (_isFullscreen)
            {
                _wasMaximizedBeforeGate = _wasMaximizedBeforeFullscreen;
                _boundsBeforeGate = _boundsBeforeFullscreen;
                _isFullscreen = false;
                _fullscreenHideTimer.Stop();
                FullscreenTopTrigger.Visibility = Visibility.Collapsed;
                FullscreenCaptionPanel.Visibility = Visibility.Collapsed;
                Grid.SetRow(TitleBarGrid, 0);
                TitleBarRow.Height = new GridLength(36);
                TitleBarGrid.Visibility = Visibility.Visible;
            }
            else if (_isGateWindowMode == false)
            {
                _wasMaximizedBeforeGate = WindowBackdropHelper.IsMaximized(this);
                if (!_wasMaximizedBeforeGate)
                    _boundsBeforeGate = WindowBackdropHelper.GetWindowBounds(this);
            }
        }

        _isGateWindowMode = isGate;
        StreamHubMenuButton.Visibility = isGate ? Visibility.Collapsed : Visibility.Visible;
        TitleBarGrid.Background = isGate ? GateTitleBrush : TransparentBrush;
        RootLayout.Background = isGate ? GateTitleBrush : AppCanvasBrush;

        if (isGate)
            WindowBackdropHelper.ConfigureWindowMode(this, isCompactGate: true);
        else
            WindowBackdropHelper.ConfigureWindowMode(this, isCompactGate: false, _wasMaximizedBeforeGate, _boundsBeforeGate);
    }

    private async void OnSessionHealthTick(DispatcherQueueTimer sender, object args)
    {
        if (WindowBackdropHelper.IsWindowMinimized(this)) return;
        await VerifyAndSyncSessionAsync(forceSync: false);
    }

    private async System.Threading.Tasks.Task VerifyAndSyncSessionAsync(bool forceSync)
    {
        if (System.Threading.Interlocked.Exchange(ref _isCheckingSession, 1) == 1) return;
        try
        {
            if (!AppServices.Current.AccessGate.IsUnlocked) return;
            var now = DateTimeOffset.UtcNow;
            if (forceSync || (now - _lastSessionCheckUtc).TotalSeconds >= 90)
            {
                _lastSessionCheckUtc = now;
                var stillValid = await AppServices.Current.AccessGate.VerifyActiveSessionAsync();
                if (!stillValid)
                {
                    _uiQueue.TryEnqueue(NavigateInitialRoute);
                    return;
                }
            }
            TriggerSilentBackgroundSync(force: forceSync);
        }
        catch (Exception ex)
        {
            Core.Diagnostics.SecureLogger.Warn("SessionHealth", $"Health check warning: {ex.Message}");
        }
        finally
        {
            System.Threading.Interlocked.Exchange(ref _isCheckingSession, 0);
        }
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        _isWindowActive = args.WindowActivationState != WindowActivationState.Deactivated;
        if (!_isWindowActive)
        {
            _keyboardRouter.ResetHoldState();
            return;
        }
        if (AppServices.Current.AccessGate.IsUnlocked)
        {
            if ((DateTimeOffset.UtcNow - _lastSessionCheckUtc).TotalSeconds >= 30)
                _ = VerifyAndSyncSessionAsync(forceSync: true);
            else
                TriggerSilentBackgroundSync(force: false);
        }
        _uiQueue.TryEnqueue(() => EnsureCurrentPageKeyboardFocus(force: false));
    }

    private void TriggerSilentBackgroundSync(bool force)
    {
        var now = DateTimeOffset.UtcNow;
        if ((force && (now - _lastProfilePullUtc).TotalSeconds >= 10) || (_isWindowActive && (now - _lastProfilePullUtc).TotalSeconds >= 45))
        {
            _lastProfilePullUtc = now;
            _ = AppServices.Current.ProfileSync.PullAndMergeAsync();
        }

        if ((force && (now - _lastBroadcastPullUtc).TotalSeconds >= 10) || (_isWindowActive && (now - _lastBroadcastPullUtc).TotalSeconds >= 60))
        {
            _lastBroadcastPullUtc = now;
            _ = AppServices.Current.Catalog.RefreshBroadcastAsync();
        }

        if ((force && (now - _lastAutoSyncUtc).TotalSeconds >= 20) || (_isWindowActive && (now - _lastAutoSyncUtc).TotalSeconds >= 90))
        {
            _lastAutoSyncUtc = now;
            _ = AppServices.Current.Catalog.SyncFromCloudAsync();
        }
    }

    private DateTimeOffset _lastOpenDetailsUtc = DateTimeOffset.MinValue;
    private string _lastOpenDetailsId = string.Empty;

    public void OpenDetails(MediaItem item)
    {
        var now = DateTimeOffset.UtcNow;
        if (RootFrame.CurrentSourcePageType == typeof(DetailsPage) &&
            string.Equals(_lastOpenDetailsId, item.Id, StringComparison.OrdinalIgnoreCase) &&
            (now - _lastOpenDetailsUtc).TotalMilliseconds < 600)
            return;
        _lastOpenDetailsUtc = now;
        _lastOpenDetailsId = item.Id;
        RootFrame.Navigate(typeof(DetailsPage), item);
    }

    public void OpenPlayer(MediaItem item, int episodeIndex = 0)
    {
        var now = DateTimeOffset.UtcNow;
        if (RootFrame.CurrentSourcePageType == typeof(PlayerPage) && (now - _lastOpenPlayerUtc).TotalMilliseconds < 600)
            return;
        _lastOpenPlayerUtc = now;
        _wasFullscreenBeforeMini = false;

        if (_miniPlayerWindow is not null)
        {
            _miniPlayerWindow.CommitExitAndStop();
            _miniPlayerWindow.Close();
            _miniPlayerWindow = null;
        }
        RootFrame.Navigate(
            typeof(PlayerPage),
            new PlayerLaunchArgs(item, episodeIndex),
            new global::Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
    }

    public void OpenPlayerFromContinueWatching(MediaItem item, int episodeIndex = 0)
    {
        var now = DateTimeOffset.UtcNow;
        if (RootFrame.CurrentSourcePageType == typeof(PlayerPage) && (now - _lastOpenPlayerUtc).TotalMilliseconds < 600)
            return;
        _lastOpenPlayerUtc = now;
        _wasFullscreenBeforeMini = false;

        if (_miniPlayerWindow is not null)
        {
            _miniPlayerWindow.CommitExitAndStop();
            _miniPlayerWindow.Close();
            _miniPlayerWindow = null;
        }
        DetailsPage.ClearSavedScroll(item.Id);
        RootFrame.Navigate(
            typeof(PlayerPage),
            new PlayerLaunchArgs(item, episodeIndex),
            new global::Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
        // Insert DetailsPage onto the BackStack right below PlayerPage so pressing Back from Continue Watching lands directly on Details Episode List (Android parity)
        if (RootFrame.BackStack.Count == 0 ||
            RootFrame.BackStack[^1].SourcePageType != typeof(DetailsPage) ||
            (RootFrame.BackStack[^1].Parameter as MediaItem)?.Id != item.Id)
        {
            RootFrame.BackStack.Add(new global::Microsoft.UI.Xaml.Navigation.PageStackEntry(typeof(DetailsPage), item, null));
        }
    }

    public void StartMiniPlayer(UI.Player.PlayerSessionController session)
    {
        _wasFullscreenBeforeMini = _isFullscreen;
        if (_isFullscreen)
        {
            if (WindowBackdropHelper.IsWindowMinimized(this))
                ExitFullscreenStateWhileMinimized();
            else
                ToggleFullscreen();
        }
        if (_miniPlayerWindow is not null)
        {
            _miniPlayerWindow.Close();
            _miniPlayerWindow = null;
        }

        session.IsMiniPlayerActive = true;
        var mini = new UI.Player.MiniPlayerWindow(this, session);
        mini.ClosedRequested += () => _uiQueue.TryEnqueue(() =>
        {
            if (ReferenceEquals(_miniPlayerWindow, mini))
            {
                _miniPlayerWindow = null;
                _wasFullscreenBeforeMini = false;
            }
        });
        mini.ExpandRequested += s => _uiQueue.TryEnqueue(() =>
        {
            var expandedFromMini = s;
            bool restoreFs = _wasFullscreenBeforeMini;
            _wasFullscreenBeforeMini = false;
            _miniPlayerWindow = null;
            WindowBackdropHelper.ShowWindowNoActivate(mini, false);
            mini.Cleanup();
            WindowBackdropHelper.RestoreWindow(this);
            Activate();
            if (restoreFs && !_isFullscreen)
                ToggleFullscreen();
            else if (_pendingFullscreenPresenterReset && !WindowBackdropHelper.IsWindowMinimized(this))
            {
                _pendingFullscreenPresenterReset = false;
                WindowBackdropHelper.SetFullscreen(this, false, _wasMaximizedBeforeFullscreen, _boundsBeforeFullscreen);
                if (_isPinnedAlwaysOnTop)
                    WindowBackdropHelper.SetWindowAlwaysOnTop(this, true);
            }
            if (expandedFromMini.CurrentItem is not null)
                RootFrame.Navigate(
                    typeof(PlayerPage),
                    new PlayerLaunchArgs(expandedFromMini.CurrentItem, expandedFromMini.CurrentEpisodeIndex, expandedFromMini),
                    new global::Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
            mini.Close();
        });
        _miniPlayerWindow = mini;
        WindowBackdropHelper.ShowWindowNoActivate(mini, true);

        if (RootFrame.CanGoBack) RootFrame.GoBack();
        else NavigateToShellSection("home");
    }

    private DateTimeOffset _lastFullscreenToggleUtc = DateTimeOffset.MinValue;
    private bool _pendingFullscreenPresenterReset;

    private void ExitFullscreenStateWhileMinimized()
    {
        _isFullscreen = false;
        _pendingFullscreenPresenterReset = true;
        _fullscreenHideTimer.Stop();
        _isPointerInsideTitleBar = false;
        FullscreenTopTrigger.Visibility = Visibility.Collapsed;
        FullscreenCaptionPanel.Visibility = Visibility.Collapsed;
        PinAlwaysOnTopButton.Visibility = RootFrame.CurrentSourcePageType == typeof(PlayerPage) ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetRow(TitleBarGrid, 0);
        TitleBarRow.Height = new GridLength(36);
        TitleBarGrid.Background = TransparentBrush;
        TitleBarGrid.Visibility = Visibility.Visible;
        FullscreenChanged?.Invoke(false);
    }

    public void ToggleFullscreen()
    {
        if (!AppServices.Current.AccessGate.IsUnlocked) return;
        var now = DateTimeOffset.UtcNow;
        if ((now - _lastFullscreenToggleUtc).TotalMilliseconds < 180) return;
        _lastFullscreenToggleUtc = now;

        if (!_isFullscreen)
        {
            _wasMaximizedBeforeFullscreen = WindowBackdropHelper.IsMaximized(this);
            if (!_wasMaximizedBeforeFullscreen && !WindowBackdropHelper.IsWindowMinimized(this))
            {
                var candidateBounds = WindowBackdropHelper.GetWindowBounds(this);
                if (candidateBounds.X > -10000 && candidateBounds.Y > -10000 && candidateBounds.Width > 400 && candidateBounds.Height > 300)
                    _boundsBeforeFullscreen = candidateBounds;
            }

            _isFullscreen = true;
            WindowBackdropHelper.SetFullscreen(this, true);

            TitleBarRow.Height = new GridLength(0);
            Grid.SetRow(TitleBarGrid, 1);
            TitleBarGrid.Background = FullscreenHoverBarBrush;
            PinAlwaysOnTopButton.Visibility = Visibility.Collapsed;
            FullscreenCaptionPanel.Visibility = Visibility.Visible;
            FullscreenTopTrigger.Visibility = Visibility.Visible;
            SetFullscreenBarVisible(false);
        }
        else
        {
            _isFullscreen = false;
            _fullscreenHideTimer.Stop();
            _isPointerInsideTitleBar = false;
            WindowBackdropHelper.SetFullscreen(this, false, _wasMaximizedBeforeFullscreen, _boundsBeforeFullscreen);
            if (_isPinnedAlwaysOnTop)
                WindowBackdropHelper.SetWindowAlwaysOnTop(this, true);

            FullscreenTopTrigger.Visibility = Visibility.Collapsed;
            FullscreenCaptionPanel.Visibility = Visibility.Collapsed;
            PinAlwaysOnTopButton.Visibility = RootFrame.CurrentSourcePageType == typeof(PlayerPage) ? Visibility.Visible : Visibility.Collapsed;
            Grid.SetRow(TitleBarGrid, 0);
            TitleBarRow.Height = new GridLength(36);
            TitleBarGrid.Background = TransparentBrush;
            TitleBarGrid.Visibility = Visibility.Visible;
        }
        FullscreenChanged?.Invoke(_isFullscreen);
        _uiQueue.TryEnqueue(() => EnsureCurrentPageKeyboardFocus(force: false));
    }

    private void SetFullscreenBarVisible(bool visible)
    {
        if (!_isFullscreen) return;
        if ((TitleBarGrid.Visibility == Visibility.Visible) == visible) return;

        var isPlayer = RootFrame.CurrentSourcePageType == typeof(PlayerPage);
        PinAlwaysOnTopButton.Visibility = isPlayer && !_isFullscreen ? Visibility.Visible : Visibility.Collapsed;
        if (visible)
        {
            // Dock cleanly into Row 0 even over Direct3D11 Player video so StreamHub menu & title remain crisp with zero Win32 airspace issues
            Grid.SetRow(TitleBarGrid, 0);
            TitleBarRow.Height = new GridLength(36);
            TitleBarGrid.Visibility = Visibility.Visible;
        }
        else
        {
            TitleBarRow.Height = new GridLength(0);
            Grid.SetRow(TitleBarGrid, 1);
            TitleBarGrid.Visibility = Visibility.Collapsed;
        }
    }

    private void OnFullscreenTriggerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (!_isFullscreen) return;
        _fullscreenHideTimer.Stop();
        SetFullscreenBarVisible(true);
    }

    private void OnTitleBarPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _isPointerInsideTitleBar = true;
        if (_isFullscreen)
        {
            _fullscreenHideTimer.Stop();
            SetFullscreenBarVisible(true);
        }
    }

    private void OnTitleBarPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isPointerInsideTitleBar = false;
        if (_isFullscreen && !_isPotMenuOpen)
        {
            _fullscreenHideTimer.Stop();
            _fullscreenHideTimer.Start();
        }
    }

    private void OnRootPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isFullscreen) return;
        var y = e.GetCurrentPoint(RootLayout).Position.Y;

        if (y <= 12)
        {
            _fullscreenHideTimer.Stop();
            SetFullscreenBarVisible(true);
        }
        else if (y > 46 && !_isPotMenuOpen && !_isPointerInsideTitleBar && TitleBarGrid.Visibility == Visibility.Visible)
        {
            if (!_fullscreenHideTimer.IsRunning)
                _fullscreenHideTimer.Start();
        }
    }

    private void OnMinimizeCaptionClicked(object sender, RoutedEventArgs e)
    {
        WindowBackdropHelper.MinimizeWindow(this);
    }

    private void OnRootPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.Handled) return;
        var props = e.GetCurrentPoint(RootLayout).Properties;
        if (props.IsXButton1Pressed)
        {
            e.Handled = true;
            HandleMouseBack();
        }
    }

    private void HandleEscape()
    {
        if (RootFrame.Content is PlayerPage activePlayer && activePlayer.TryHandleEscape())
            return;
        if (_isFullscreen)
        {
            ToggleFullscreen();
            return;
        }
        if (RootFrame.CanGoBack)
        {
            RootFrame.GoBack();
            return;
        }
        if (RootFrame.Content is MainShellPage shell && shell.CanGoBackInShell)
        {
            shell.NavigateBack();
        }
    }

    private static readonly Brush MenuActiveBg = new SolidColorBrush(ColorHelper.FromArgb(40, 229, 9, 20));
    private static readonly Brush MenuActiveBorder = new SolidColorBrush(ColorHelper.FromArgb(95, 229, 9, 20));
    private static readonly Brush MenuActiveFg = new SolidColorBrush(ColorHelper.FromArgb(255, 252, 165, 165));
    private static readonly Brush MenuDangerBg = new SolidColorBrush(ColorHelper.FromArgb(24, 229, 9, 20));
    private static readonly Brush MenuNormalFg = new SolidColorBrush(ColorHelper.FromArgb(255, 244, 244, 248));
    private static readonly Brush MenuMutedFg = new SolidColorBrush(ColorHelper.FromArgb(255, 148, 163, 184));
    private static readonly Brush MenuDividerBrush = new SolidColorBrush(ColorHelper.FromArgb(22, 255, 255, 255));
    private static readonly Brush MenuShortcutBg = new SolidColorBrush(ColorHelper.FromArgb(18, 255, 255, 255));
    private static readonly Brush MenuTransparentBrush = new SolidColorBrush(Colors.Transparent);

    private void OnPotMenuOpening(object sender, object e)
    {
        _isPotMenuOpen = true;
        _fullscreenHideTimer.Stop();
        if (_isFullscreen) SetFullscreenBarVisible(true);

        var active = MainShellPage.ActiveInstance?.ActiveSectionTag ?? "home";
        var inShell = RootFrame.CurrentSourcePageType == typeof(MainShellPage);
        var inPlayer = RootFrame.CurrentSourcePageType == typeof(PlayerPage);

        StreamHubMenuPanel.Children.Clear();
        var btnStyle = (Style)Application.Current.Resources["ShPreserveColorButtonStyle"];

        void AddNav(string glyph, string label, string shortcut, string tag)
        {
            bool isActive = inShell && string.Equals(active, tag, StringComparison.OrdinalIgnoreCase);
            StreamHubMenuPanel.Children.Add(BuildStreamHubMenuButton(
                btnStyle, glyph, label, shortcut, isActive, danger: false,
                () =>
                {
                    StreamHubMainFlyout.Hide();
                    NavigateToShellSection(tag);
                }));
        }

        void AddDivider()
        {
            StreamHubMenuPanel.Children.Add(new Border
            {
                Height = 1,
                Margin = new Thickness(6, 4, 6, 4),
                Background = MenuDividerBrush
            });
        }

        if (inPlayer && RootFrame.Content is PlayerPage activePlayer)
        {
            StreamHubMenuPanel.Children.Add(BuildStreamHubMenuButton(
                btnStyle, "\uE8A0", "Playlist Panel", "F6", isActive: false, danger: false,
                () => { StreamHubMainFlyout.Hide(); activePlayer.InvokeQuickMenuCommand("playlist"); }));
            StreamHubMenuPanel.Children.Add(BuildStreamHubMenuButton(
                btnStyle, "\uE722", "Screenshot (PNG)", "Ctrl+E", isActive: false, danger: false,
                () => { StreamHubMainFlyout.Hide(); activePlayer.InvokeQuickMenuCommand("screenshot"); }));
            StreamHubMenuPanel.Children.Add(BuildStreamHubMenuButton(
                btnStyle, "\uE9D9", "Stats for Nerds", "I", isActive: false, danger: false,
                () => { StreamHubMainFlyout.Hide(); activePlayer.InvokeQuickMenuCommand("stats"); }));
            StreamHubMenuPanel.Children.Add(BuildStreamHubMenuButton(
                btnStyle, "\uE840", _isPinnedAlwaysOnTop ? "Unpin Always on Top" : "Pin Always on Top", "", isActive: _isPinnedAlwaysOnTop, danger: false,
                () => { StreamHubMainFlyout.Hide(); OnPinAlwaysOnTopClicked(this, new RoutedEventArgs()); }));
            StreamHubMenuPanel.Children.Add(BuildStreamHubMenuButton(
                btnStyle, "\uE71B", "Return to Details", "Esc", isActive: false, danger: false,
                () => { StreamHubMainFlyout.Hide(); HandleMouseBack(); }));
            AddDivider();
        }

        AddNav("\uE80F", "Browse Catalog", "F1", "home");
        AddNav("\uE721", "Search", "Ctrl+F", "search");
        AddNav("\uE896", "Downloads", "F4", "downloads");
        AddNav("\uEB51", "My List", "F2", "mylist");
        AddNav("\uE77B", "Profile Hub", "F6", "profile");
        AddNav("\uE81C", "Watch History", "F3", "history");
        AddNav("\uEA8F", "Notifications", "", "notifications");

        AddDivider();

        AddNav("\uE713", "Preferences / Settings", "F5", "settings");
        AddNav("\uEDA2", "Storage & Cache", "F7", "storage");
        AddNav("\uE946", "About StreamHub", "F8", "about");

        AddDivider();

        StreamHubMenuPanel.Children.Add(BuildStreamHubMenuButton(
            btnStyle, "\uE72E", "Sign Out", "Ctrl+L", isActive: false, danger: true,
            () =>
            {
                StreamHubMainFlyout.Hide();
                OnLockMenuClicked(this, new RoutedEventArgs());
            }));

        StreamHubMenuPanel.Children.Add(BuildStreamHubMenuButton(
            btnStyle, "\uE8BB", "Exit", "Alt+F4", isActive: false, danger: true,
            () =>
            {
                StreamHubMainFlyout.Hide();
                OnExitMenuClicked(this, new RoutedEventArgs());
            }));
    }

    private static Button BuildStreamHubMenuButton(
        Style btnStyle,
        string glyph,
        string label,
        string shortcut,
        bool isActive,
        bool danger,
        Action onClick)
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var fg = isActive || danger ? MenuActiveFg : MenuNormalFg;

        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 13.5,
            Foreground = isActive || danger ? MenuActiveFg : MenuMutedFg,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(icon, 0);
        row.Children.Add(icon);

        var txt = new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            FontWeight = isActive ? FontWeights.Bold : FontWeights.SemiBold,
            Foreground = fg,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(txt, 1);
        row.Children.Add(txt);

        if (!string.IsNullOrEmpty(shortcut))
        {
            var badge = new Border
            {
                Padding = new Thickness(6, 2, 6, 2),
                CornerRadius = new CornerRadius(6),
                Background = MenuShortcutBg,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = shortcut,
                    FontSize = 10.5,
                    Foreground = MenuMutedFg,
                    FontFamily = new FontFamily("Consolas")
                }
            };
            Grid.SetColumn(badge, 2);
            row.Children.Add(badge);
        }

        var btn = new Button
        {
            Style = btnStyle,
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(11, 8, 10, 8),
            CornerRadius = new CornerRadius(10),
            Background = isActive ? MenuActiveBg : (danger ? MenuDangerBg : MenuTransparentBrush),
            BorderBrush = isActive ? MenuActiveBorder : MenuTransparentBrush,
            BorderThickness = new Thickness(1)
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void OnPotMenuClosed(object sender, object e)
    {
        _isPotMenuOpen = false;
        if (_isFullscreen && !_isPointerInsideTitleBar)
        {
            _fullscreenHideTimer.Stop();
            _fullscreenHideTimer.Start();
        }
        _uiQueue.TryEnqueue(() => EnsureCurrentPageKeyboardFocus(force: false));
    }

    public void NavigateToShellSection(string sectionTag, object? parameter = null)
    {
        if (!AppServices.Current.AccessGate.IsUnlocked) return;

        if (RootFrame.CurrentSourcePageType != typeof(MainShellPage))
        {
            RootFrame.Navigate(typeof(MainShellPage), null, new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
            RootFrame.BackStack.Clear();
        }

        MainShellPage.ActiveInstance?.NavigateSection(sectionTag, parameter);
    }

    private void OnFullscreenMenuClicked(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private async void OnLockMenuClicked(object sender, RoutedEventArgs e)
    {
        await AppServices.Current.AccessGate.SignOutAsync(AppServices.Current.PairingClient);
        NavigateInitialRoute();
    }

    private void OnExitMenuClicked(object sender, RoutedEventArgs e) => Close();

    private void OnGamepadConnectionChanged(bool connected)
    {
    }

    private void OnGlobalGamepadAction(GamepadAction action)
    {
        _uiQueue.TryEnqueue(() =>
        {
            if (!_isWindowActive || RootLayout.XamlRoot is null) return;
            if (!AppServices.Current.AccessGate.IsUnlocked) return;
            if (RootFrame.CurrentSourcePageType == typeof(PlayerPage)) return;

            var navOpts = new FindNextElementOptions { SearchRoot = RootLayout };
            switch (action)
            {
                case GamepadAction.VolumeUp:
                    FocusManager.TryMoveFocus(FocusNavigationDirection.Up, navOpts);
                    break;
                case GamepadAction.VolumeDown:
                    FocusManager.TryMoveFocus(FocusNavigationDirection.Down, navOpts);
                    break;
                case GamepadAction.SeekBackward:
                    FocusManager.TryMoveFocus(FocusNavigationDirection.Left, navOpts);
                    break;
                case GamepadAction.SeekForward:
                    FocusManager.TryMoveFocus(FocusNavigationDirection.Right, navOpts);
                    break;
                case GamepadAction.Back:
                    HandleMouseBack();
                    break;
                case GamepadAction.Primary:
                    var focused = RootLayout.XamlRoot is not null ? FocusManager.GetFocusedElement(RootLayout.XamlRoot) : null;
                    if (focused is UI.Controls.ClickableSurface surface)
                    {
                        surface.RaiseInvokeClick();
                    }
                    else if (focused is UIElement uiElem &&
                        Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(uiElem)?.GetPattern(
                            Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
                        is Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider invoker)
                    {
                        invoker.Invoke();
                    }
                    break;
            }
        });
    }

    private void OnWindowKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var focused = RootLayout.XamlRoot is not null ? FocusManager.GetFocusedElement(RootLayout.XamlRoot) : null;
        var isTyping = focused is TextBox or PasswordBox;
        if (!isTyping && AppServices.Current.AccessGate.IsUnlocked)
        {
            var ctrlDown = Microsoft.UI.Input.InputKeyboardSource
                .GetKeyStateForCurrentThread(global::Windows.System.VirtualKey.Control)
                .HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);

            if (ctrlDown && e.Key == global::Windows.System.VirtualKey.L)
            {
                OnLockMenuClicked(this, new RoutedEventArgs());
                e.Handled = true;
                return;
            }
            if (ctrlDown && e.Key == global::Windows.System.VirtualKey.F)
            {
                NavigateToShellSection("search");
                e.Handled = true;
                return;
            }

            if (RootFrame.CurrentSourcePageType != typeof(PlayerPage))
            {
                switch (e.Key)
                {
                    case global::Windows.System.VirtualKey.F1:
                        NavigateToShellSection("home");
                        e.Handled = true;
                        return;
                    case global::Windows.System.VirtualKey.F2:
                        NavigateToShellSection("mylist");
                        e.Handled = true;
                        return;
                    case global::Windows.System.VirtualKey.F3:
                        NavigateToShellSection("history");
                        e.Handled = true;
                        return;
                    case global::Windows.System.VirtualKey.F4:
                        NavigateToShellSection("downloads");
                        e.Handled = true;
                        return;
                    case global::Windows.System.VirtualKey.F5:
                        NavigateToShellSection("settings");
                        e.Handled = true;
                        return;
                    case global::Windows.System.VirtualKey.F6:
                        NavigateToShellSection("profile");
                        e.Handled = true;
                        return;
                    case global::Windows.System.VirtualKey.F7:
                        NavigateToShellSection("storage");
                        e.Handled = true;
                        return;
                    case global::Windows.System.VirtualKey.F8:
                        NavigateToShellSection("about");
                        e.Handled = true;
                        return;
                }
            }
        }
        if (RootFrame.CurrentSourcePageType == typeof(PlayerPage))
        {
            if (e.Key != global::Windows.System.VirtualKey.F11 && e.Key != global::Windows.System.VirtualKey.Escape)
                _keyboardRouter.HandleKeyDown(e, isTyping);
        }
    }

    private void OnWindowKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (RootFrame.CurrentSourcePageType != typeof(PlayerPage)) return;
        var focused = RootLayout.XamlRoot is not null ? FocusManager.GetFocusedElement(RootLayout.XamlRoot) : null;
        var isTyping = focused is TextBox or PasswordBox;
        _keyboardRouter.HandleKeyUp(e, isTyping);
    }
}
