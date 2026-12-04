using System;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using WinRT.Interop;
using StreamHub.Windows.Core;

namespace StreamHub.Windows.UI.Player.Sheets;

/// <summary>
/// Builds and hosts centered floating Flyout menus anchored above bottom transport buttons
/// (Speed, Aspect &amp; Zoom, Audio, Subtitles, Ambient &amp; Engine), keeping full Android sheet parity
/// while working across both Windowed Mode and Fullscreen HWND airspace.
/// </summary>
internal sealed class TransportFlyoutHost
{
    private bool _audioSettingsOpen;
    private string _customRatioW = string.Empty;
    private string _customRatioH = string.Empty;
    private readonly SubtitleSearchState _subState = new();

    private PlayerSessionController? _session;
    private Action? _stateMutated;

    public Flyout? ActiveFlyout { get; private set; }
    public bool IsAnyOpen => ActiveFlyout is not null;

    public event Action<bool>? OpenChanged;

    public void Bind(PlayerSessionController session, Action stateMutated)
    {
        _session = session;
        _stateMutated = stateMutated;
    }

    public void CloseActive() => ActiveFlyout?.Hide();

    public Flyout CreatePopupFlyout(string section)
    {
        var titleText = new TextBlock
        {
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Colors.White)
        };
        var subtitleText = new TextBlock
        {
            FontSize = 11,
            Foreground = new SolidColorBrush(global::Windows.UI.Color.FromArgb(170, 203, 213, 225)),
            Margin = new Thickness(0, 0, 0, 8)
        };
        var contentHost = new StackPanel { Spacing = 8 };
        var scroller = new ScrollViewer
        {
            MaxHeight = 360,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = contentHost
        };

        var rootPanel = new StackPanel { Spacing = 2, MinWidth = 286, MaxWidth = 340 };
        rootPanel.Children.Add(titleText);
        rootPanel.Children.Add(subtitleText);
        rootPanel.Children.Add(scroller);

        var style = new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(global::Windows.UI.Color.FromArgb(245, 16, 18, 28))));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, new SolidColorBrush(global::Windows.UI.Color.FromArgb(46, 255, 255, 255))));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(12)));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12, 10, 12, 12)));
        style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 360.0));
        style.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, 440.0));

        var flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.Top,
            ShouldConstrainToRootBounds = false,
            FlyoutPresenterStyle = style,
            Content = rootPanel
        };

        void Redraw()
        {
            contentHost.Children.Clear();
            if (_session is null) return;
            var session = _session;
            Action mutate = () => _stateMutated?.Invoke();

            switch (section)
            {
                case "speed":
                    DisplayAndMoreSheets.BuildSpeedView(contentHost, titleText, subtitleText, session, mutate, Redraw);
                    break;
                case "aspect":
                    DisplayAndMoreSheets.BuildAspectView(
                        contentHost, titleText, subtitleText, session,
                        ref _customRatioW, ref _customRatioH,
                        (w, h) => { _customRatioW = w; _customRatioH = h; },
                        mutate, Redraw);
                    break;
                case "audio":
                    PlaylistAndAudioSheets.BuildAudioView(
                        contentHost, titleText, subtitleText, session,
                        _audioSettingsOpen, o => _audioSettingsOpen = o, Redraw, () => PickExternalAudioAsync(Redraw));
                    break;
                case "subtitles":
                    SubtitlesSheetBuilder.BuildSubtitlesView(
                        contentHost, titleText, subtitleText, session,
                        _subState, () => PickExternalSubtitleAsync(Redraw), () => SearchOnlineSubtitlesAsync(Redraw), Redraw);
                    break;
                case "ambient":
                    BuildAmbientAndEngineView(contentHost, titleText, subtitleText, session, mutate, Redraw);
                    break;
            }
        }

        Action onTracksChanged = () => rootPanel.DispatcherQueue.TryEnqueue(() =>
        {
            if (ReferenceEquals(ActiveFlyout, flyout))
                Redraw();
        });

        flyout.Opening += (_, _) =>
        {
            ActiveFlyout = flyout;
            if (section is "audio" or "subtitles")
                AppServices.Current.PlayerEngine.TrackListChanged += onTracksChanged;
            OpenChanged?.Invoke(true);
            Redraw();
        };
        flyout.Closed += (_, _) =>
        {
            AppServices.Current.PlayerEngine.TrackListChanged -= onTracksChanged;
            if (ReferenceEquals(ActiveFlyout, flyout)) ActiveFlyout = null;
            OpenChanged?.Invoke(false);
        };

        return flyout;
    }

    private static void BuildAmbientAndEngineView(
        StackPanel host,
        TextBlock titleText,
        TextBlock subtitleText,
        PlayerSessionController session,
        Action mutate,
        Action redraw)
    {
        DisplayAndMoreSheets.BuildAmbientView(host, titleText, subtitleText, session, mutate, redraw);
        host.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 4, 0, 2), Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(24, 255, 255, 255)) });
        var dummyTitle = new TextBlock();
        var dummySub = new TextBlock();
        DisplayAndMoreSheets.BuildMoreView(host, dummyTitle, dummySub, session, mutate, redraw);
        titleText.Text = "Ambient & Player FX";
    }

    private async Task SearchOnlineSubtitlesAsync(Action redraw)
    {
        if (_session?.CurrentItem is null || _subState.IsSearching) return;
        _subState.IsSearching = true;
        _subState.StatusMessage = null;
        redraw();
        try
        {
            var raw = _subState.Query.Trim();
            string? imdbId = raw.StartsWith("tt", StringComparison.OrdinalIgnoreCase) && raw.Length >= 5 ? raw.Split(' ')[0] : null;
            _subState.Results = await AppServices.Current.OnlineSubtitles.SearchSubtitlesAsync(
                raw, _session.IsMovie, _subState.Season, _subState.Episode, imdbId: imdbId);
            if (_subState.Results.Count == 0)
                _subState.StatusMessage = "No subtitles found from OpenSubtitles v3. Try adjusting title, IMDb ID (tt...), or S/E.";
        }
        catch (Exception ex)
        {
            _subState.StatusMessage = $"Search error: {ex.Message}";
        }
        finally
        {
            _subState.IsSearching = false;
            redraw();
        }
    }

    private async void PickExternalAudioAsync(Action redraw)
    {
        if (MainWindow.ActiveInstance is not { } win) return;
        var session = _session;
        CloseActive();
        try
        {
            var picker = new FileOpenPicker();
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(win));
            foreach (var ext in new[] { ".mka", ".ac3", ".eac3", ".aac", ".flac", ".mp3", ".dts", ".ogg", ".wav", ".m4a" })
                picker.FileTypeFilter.Add(ext);
            var file = await picker.PickSingleFileAsync();
            if (file is null || session is null || !ReferenceEquals(_session, session)) return;
            AppServices.Current.PlayerEngine.AddExternalAudio(file.Path);
            session.NotifyToast($"Loaded Audio: {file.Name}");
            _stateMutated?.Invoke();
            if (IsAnyOpen) redraw();
        }
        catch
        {
            session?.NotifyToast("Could not open audio file.");
        }
    }

    private async void PickExternalSubtitleAsync(Action redraw)
    {
        if (MainWindow.ActiveInstance is not { } win) return;
        var session = _session;
        CloseActive();
        try
        {
            var picker = new FileOpenPicker();
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(win));
            foreach (var ext in new[] { ".srt", ".ass", ".ssa", ".vtt", ".sub" })
                picker.FileTypeFilter.Add(ext);
            var file = await picker.PickSingleFileAsync();
            if (file is null || session is null || !ReferenceEquals(_session, session)) return;
            AppServices.Current.PlayerEngine.AddExternalSubtitle(file.Path);
            session.SessionSubMode = "auto";
            session.NotifyToast($"Loaded Subtitle: {file.Name}");
            _stateMutated?.Invoke();
            if (IsAnyOpen) redraw();
        }
        catch
        {
            session?.NotifyToast("Could not open subtitle file.");
        }
    }
}
