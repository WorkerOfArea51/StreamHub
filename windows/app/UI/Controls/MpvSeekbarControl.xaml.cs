using System;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using StreamHub.Windows.Core;

namespace StreamHub.Windows.UI.Controls;

/// <summary>
/// High-precision Android MpvSeekbar parity control for WinUI 3:
/// - Thick: 14px chunky rounded pill segments with 8px gap around a vertical white pill thumb.
/// - Standard: 6px rounded pill segments with 6px gap and 5x18 white pill thumb.
/// - Wavy: Full-width continuous sinusoidal wave across Played / Buffered / Unplayed with wave-locked circular thumb.
/// </summary>
public sealed partial class MpvSeekbarControl : UserControl
{
    private readonly Rectangle _unplayedRect = new();
    private readonly Rectangle _bufferedRect = new();
    private readonly Rectangle _playedRect = new();
    private readonly Rectangle _pillThumb = new();

    private readonly Microsoft.UI.Xaml.Shapes.Path _unplayedWave = new() { StrokeThickness = 4.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    private readonly Microsoft.UI.Xaml.Shapes.Path _bufferedWave = new() { StrokeThickness = 4.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    private readonly Microsoft.UI.Xaml.Shapes.Path _playedWave = new() { StrokeThickness = 4.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    private readonly Ellipse _waveThumb = new() { Width = 14, Height = 14, StrokeThickness = 2 };

    private double _positionSec;
    private double _durationSec;
    private bool _hasValidDuration;
    private double _bufferSec;
    private bool _isPaused;
    private bool _isScrubbing;
    private bool _invertRemaining;
    private string _styleMode = "Thick";
    private bool _showTimers = true;

    public bool ShowTimers
    {
        get => _showTimers;
        set
        {
            _showTimers = value;
            var vis = value ? Visibility.Visible : Visibility.Collapsed;
            if (ElapsedText is not null) ElapsedText.Visibility = vis;
            if (RemainingBtn is not null) RemainingBtn.Visibility = vis;
        }
    }
    private double _wavePhase;
    private double _waveAmp = 5.5;
    private DateTime _lastTickUtc = DateTime.UtcNow;
    private bool _waveHooked;

    private SolidColorBrush _accentBrush = new(global::Windows.UI.Color.FromArgb(255, 229, 9, 20));
    private static readonly SolidColorBrush UnplayedBrush = new(global::Windows.UI.Color.FromArgb(56, 255, 255, 255));
    private static readonly SolidColorBrush BufferedBrush = new(global::Windows.UI.Color.FromArgb(110, 255, 255, 255));
    private static readonly SolidColorBrush WhiteBrush = new(Colors.White);
    private static readonly SolidColorBrush DarkStrokeBrush = new(global::Windows.UI.Color.FromArgb(220, 10, 12, 18));
    private long _visibilityCallbackToken;
    private bool _hostVisible = true;

    public bool IsScrubbing => _isScrubbing;

    public event Action<double>? SeekCommitted;
    public event Action<bool, double, double>? ScrubHoverChanged;

    public MpvSeekbarControl()
    {
        InitializeComponent();

        _unplayedRect.Fill = UnplayedBrush;
        _bufferedRect.Fill = BufferedBrush;
        _playedRect.Fill = _accentBrush;
        _pillThumb.Fill = WhiteBrush;

        _unplayedWave.Stroke = UnplayedBrush;
        _bufferedWave.Stroke = BufferedBrush;
        _playedWave.Stroke = _accentBrush;
        _waveThumb.Fill = WhiteBrush;
        _waveThumb.Stroke = _accentBrush;

        SeekCanvas.Children.Add(_unplayedRect);
        SeekCanvas.Children.Add(_bufferedRect);
        SeekCanvas.Children.Add(_playedRect);
        SeekCanvas.Children.Add(_pillThumb);

        SeekCanvas.Children.Add(_unplayedWave);
        SeekCanvas.Children.Add(_bufferedWave);
        SeekCanvas.Children.Add(_playedWave);
        SeekCanvas.Children.Add(_waveThumb);

        TrackHost.PointerCaptureLost += OnTrackPointerCanceled;

        Loaded += (_, _) =>
        {
            ShowTimers = _showTimers;
            if (_visibilityCallbackToken == 0)
                _visibilityCallbackToken = RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => UpdateWaveAnimationState());
            SyncThemeAndStyle();
            AppServices.Current.StorageAndPrefs.AppearancePrefsChanged += OnPrefsChanged;
            AppServices.Current.Theme.ThemeChanged += OnPrefsChanged;
        };
        Unloaded += (_, _) =>
        {
            if (_isScrubbing)
            {
                _isScrubbing = false;
                ScrubHoverChanged?.Invoke(false, _positionSec, _durationSec);
            }
            if (_visibilityCallbackToken != 0)
            {
                UnregisterPropertyChangedCallback(VisibilityProperty, _visibilityCallbackToken);
                _visibilityCallbackToken = 0;
            }
            DetachWaveAnimation();
            AppServices.Current.StorageAndPrefs.AppearancePrefsChanged -= OnPrefsChanged;
            AppServices.Current.Theme.ThemeChanged -= OnPrefsChanged;
        };
    }

    private void OnPrefsChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        if (!IsLoaded) return;
        SyncThemeAndStyle();
    });

    public void SyncThemeAndStyle()
    {
        if (!IsLoaded) return;
        _styleMode = AppServices.Current.StorageAndPrefs.SeekbarStyle;
        var accent = AppServices.Current.Theme.CurrentAccent.Primary;
        _accentBrush = new SolidColorBrush(accent);
        _playedRect.Fill = _accentBrush;
        _playedWave.Stroke = _accentBrush;

        bool isLightAccent = accent.R > 210 && accent.G > 210 && accent.B > 210;
        _waveThumb.Stroke = isLightAccent ? DarkStrokeBrush : _accentBrush;
        _pillThumb.Stroke = isLightAccent ? DarkStrokeBrush : null;
        _pillThumb.StrokeThickness = isLightAccent ? 1.0 : 0.0;

        UpdateWaveAnimationState();
        Redraw();
    }

    public void SetHostVisible(bool visible)
    {
        _hostVisible = visible;
        UpdateWaveAnimationState();
    }

    private void UpdateWaveAnimationState()
    {
        if (IsLoaded && _hostVisible && Visibility == Visibility.Visible &&
            _styleMode.Equals("Wavy", StringComparison.OrdinalIgnoreCase))
            AttachWaveAnimation();
        else
            DetachWaveAnimation();
    }

    public void UpdateTelemetry(double positionSec, double durationSec, double bufferAheadSec, bool isPaused)
    {
        _hasValidDuration = durationSec > 1.5;
        _durationSec = _hasValidDuration ? durationSec : 1.0;
        if (!_isScrubbing)
            _positionSec = _hasValidDuration ? Math.Clamp(positionSec, 0, _durationSec) : 0;
        _bufferSec = _hasValidDuration ? Math.Clamp(_positionSec + Math.Max(0, bufferAheadSec), 0, _durationSec) : 0;
        _isPaused = isPaused;
        Redraw();
    }

    private void AttachWaveAnimation()
    {
        if (_waveHooked) return;
        _waveHooked = true;
        _lastTickUtc = DateTime.UtcNow;
        CompositionTarget.Rendering += OnCompositionRendering;
    }

    private void DetachWaveAnimation()
    {
        if (!_waveHooked) return;
        _waveHooked = false;
        CompositionTarget.Rendering -= OnCompositionRendering;
    }

    private void OnCompositionRendering(object? sender, object e)
    {
        if (!IsLoaded || !_hostVisible || Visibility != Visibility.Visible)
        {
            DetachWaveAnimation();
            return;
        }
        var now = DateTime.UtcNow;
        var dt = Math.Clamp((now - _lastTickUtc).TotalSeconds, 0.004, 0.05);
        _lastTickUtc = now;

        var targetAmp = (_isPaused || _isScrubbing) ? 0.0 : 5.5;
        _waveAmp += (targetAmp - _waveAmp) * Math.Min(1.0, dt * 10.0);
        if (!_isPaused && !_isScrubbing) _wavePhase += dt * 4.2;

        if (_waveAmp > 0.05 || !_isPaused) Redraw();
    }

    private void OnTrackSizeChanged(object sender, SizeChangedEventArgs e) => Redraw();

    private void Redraw()
    {
        var w = TrackHost.ActualWidth;
        var h = Math.Max(28.0, TrackHost.ActualHeight);
        if (w < 8) return;

        var frac = _hasValidDuration ? Math.Clamp(_positionSec / _durationSec, 0.0, 1.0) : 0.0;
        var bufFrac = _hasValidDuration ? Math.Clamp(_bufferSec / _durationSec, frac, 1.0) : 0.0;
        var playedPx = w * frac;
        var bufferPx = w * bufFrac;
        var cy = h / 2.0;

        bool isWavy = _styleMode.Equals("Wavy", StringComparison.OrdinalIgnoreCase);
        var pillVis = isWavy ? Visibility.Collapsed : Visibility.Visible;
        var waveVis = isWavy ? Visibility.Visible : Visibility.Collapsed;

        _unplayedRect.Visibility = _bufferedRect.Visibility = _playedRect.Visibility = _pillThumb.Visibility = pillVis;
        _unplayedWave.Visibility = _bufferedWave.Visibility = _playedWave.Visibility = _waveThumb.Visibility = waveVis;

        if (isWavy)
        {
            DrawWaveSpan(_playedWave, 0, playedPx, w, cy, playedPx);
            DrawWaveSpan(_bufferedWave, playedPx, bufferPx, w, cy, playedPx);
            DrawWaveSpan(_unplayedWave, bufferPx, w, w, cy, playedPx);

            var wy = WaveYAt(playedPx, cy, w, playedPx);
            Canvas.SetLeft(_waveThumb, Math.Clamp(playedPx - 7, 0, Math.Max(0, w - 14)));
            Canvas.SetTop(_waveThumb, wy - 7);
        }
        else
        {
            bool isThick = _styleMode.Equals("Thick", StringComparison.OrdinalIgnoreCase);
            double trackH = isThick ? 14.0 : 6.0;
            double radius = isThick ? 7.0 : 3.0;
            double thumbW = isThick ? 6.0 : 5.0;
            double thumbH = isThick ? 22.0 : 18.0;
            double gapHalf = isThick ? 8.0 : 6.0;

            double gapStart = Math.Max(0, playedPx - gapHalf);
            double gapEnd = Math.Min(w, playedPx + gapHalf);
            double trackTop = cy - trackH / 2.0;

            PositionRect(_playedRect, 0, trackTop, gapStart, trackH, radius);
            PositionRect(_bufferedRect, gapEnd, trackTop, Math.Max(0, bufferPx - gapEnd), trackH, radius);
            PositionRect(_unplayedRect, Math.Max(gapEnd, bufferPx), trackTop, Math.Max(0, w - Math.Max(gapEnd, bufferPx)), trackH, radius);

            _pillThumb.Width = thumbW;
            _pillThumb.Height = thumbH;
            _pillThumb.RadiusX = thumbW / 2.0;
            _pillThumb.RadiusY = thumbW / 2.0;
            Canvas.SetLeft(_pillThumb, Math.Clamp(playedPx - thumbW / 2.0, 0, Math.Max(0, w - thumbW)));
            Canvas.SetTop(_pillThumb, cy - thumbH / 2.0);
        }

        ElapsedText.Text = FormatTime(_positionSec);
        if (!_hasValidDuration)
        {
            RightTimeText.Text = "--:--";
        }
        else
        {
            RightTimeText.Text = _invertRemaining
                ? $"-{FormatTime(Math.Max(0, _durationSec - _positionSec))}"
                : FormatTime(_durationSec);
        }
    }

    private static void PositionRect(Rectangle r, double left, double top, double width, double height, double radius)
    {
        if (width < 1.0)
        {
            r.Visibility = Visibility.Collapsed;
            return;
        }
        r.Visibility = Visibility.Visible;
        r.Width = width;
        r.Height = height;
        r.RadiusX = radius;
        r.RadiusY = radius;
        Canvas.SetLeft(r, left);
        Canvas.SetTop(r, top);
    }

    private double WaveYAt(double x, double cy, double totalW, double playedPx)
    {
        double edgeTaper = Math.Min(1.0, Math.Min(x / 10.0, Math.Max(0.0, totalW - x) / 10.0));
        double thumbTaper = Math.Clamp(Math.Abs(x - playedPx) / 8.0, 0.35, 1.0);
        return cy + Math.Sin((x / 36.0 * Math.PI * 2.0) - _wavePhase) * (_waveAmp * edgeTaper * thumbTaper);
    }

    private void DrawWaveSpan(Microsoft.UI.Xaml.Shapes.Path path, double startX, double endX, double totalW, double cy, double playedPx)
    {
        if (endX - startX < 1.5)
        {
            path.Data = null;
            return;
        }
        var figure = new PathFigure { StartPoint = new global::Windows.Foundation.Point(startX, WaveYAt(startX, cy, totalW, playedPx)), IsClosed = false };
        var poly = new PolyLineSegment();
        for (double x = startX + 3.0; x < endX; x += 3.0)
            poly.Points.Add(new global::Windows.Foundation.Point(x, WaveYAt(x, cy, totalW, playedPx)));
        poly.Points.Add(new global::Windows.Foundation.Point(endX, WaveYAt(endX, cy, totalW, playedPx)));
        figure.Segments.Add(poly);

        var geom = new PathGeometry();
        geom.Figures.Add(figure);
        path.Data = geom;
    }

    private double PositionFromPointer(PointerRoutedEventArgs e)
    {
        var w = Math.Max(1.0, TrackHost.ActualWidth);
        var x = Math.Clamp(e.GetCurrentPoint(TrackHost).Position.X, 0.0, w);
        return (x / w) * _durationSec;
    }

    private void OnTrackPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_hasValidDuration) return;
        var pt = e.GetCurrentPoint(TrackHost);
        if (pt.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse && !pt.Properties.IsLeftButtonPressed)
            return;
        TrackHost.CapturePointer(e.Pointer);
        _isScrubbing = true;
        _positionSec = PositionFromPointer(e);
        Redraw();
        ScrubHoverChanged?.Invoke(true, _positionSec, _durationSec);
    }

    private void OnTrackPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_hasValidDuration) return;
        var hoverSec = PositionFromPointer(e);
        if (_isScrubbing)
        {
            _positionSec = hoverSec;
            Redraw();
        }
        ScrubHoverChanged?.Invoke(true, hoverSec, _durationSec);
    }

    private void OnTrackPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isScrubbing) return;
        TrackHost.ReleasePointerCapture(e.Pointer);
        var target = PositionFromPointer(e);
        _isScrubbing = false;
        _positionSec = target;
        Redraw();
        ScrubHoverChanged?.Invoke(false, target, _durationSec);
        if (_hasValidDuration) SeekCommitted?.Invoke(target);
    }

    private void OnTrackPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        _isScrubbing = false;
        ScrubHoverChanged?.Invoke(false, _positionSec, _durationSec);
    }

    private void OnTrackPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_isScrubbing)
            ScrubHoverChanged?.Invoke(false, _positionSec, _durationSec);
    }

    private void OnToggleInvertRemaining(object sender, RoutedEventArgs e)
    {
        _invertRemaining = !_invertRemaining;
        Redraw();
    }

    public static string FormatTime(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0) return "00:00";
        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"mm\:ss");
    }
}
