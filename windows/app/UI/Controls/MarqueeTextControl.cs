using System;
using System.Collections.Generic;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using Windows.UI.Text;

namespace StreamHub.Windows.UI.Controls;

/// <summary>
/// Smooth right-to-left continuous marquee control matching Android's MediaCard basicMarquee
/// and the StreamHub PC prototype. Uses an unconstrained Canvas clip host so overflowing text
/// is never layout-cropped mid-word, and loops seamlessly while idle.
/// </summary>
public sealed class MarqueeTextControl : UserControl
{
    private const double GapPx = 28.0;
    private const double SpeedPxPerSec = 32.0;

    private static readonly object ScrollLock = new();
    private static readonly List<WeakReference<MarqueeTextControl>> Instances = new();
    private static DispatcherQueueTimer? _globalSettleTimer;
    private static bool _isGlobalScrolling;

    private readonly Canvas _clipHost;
    private readonly StackPanel _trackPanel;
    private readonly TextBlock _primaryText;
    private readonly TextBlock _spacerText;
    private readonly TextBlock _dupText;
    private readonly TranslateTransform _translate;
    private Storyboard? _storyboard;
    private double _lastStepDistance = -1;
    private double _measuredTextWidth;

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(MarqueeTextControl),
        new PropertyMetadata(string.Empty, OnVisualPropertyChanged));

    public static readonly DependencyProperty TextBrushProperty = DependencyProperty.Register(
        nameof(TextBrush), typeof(Brush), typeof(MarqueeTextControl),
        new PropertyMetadata(new SolidColorBrush(Colors.White), OnVisualPropertyChanged));

    public static readonly DependencyProperty TextFontSizeProperty = DependencyProperty.Register(
        nameof(TextFontSize), typeof(double), typeof(MarqueeTextControl),
        new PropertyMetadata(13.0, OnVisualPropertyChanged));

    public static readonly DependencyProperty TextFontWeightProperty = DependencyProperty.Register(
        nameof(TextFontWeight), typeof(FontWeight), typeof(MarqueeTextControl),
        new PropertyMetadata(FontWeights.SemiBold, OnVisualPropertyChanged));

    public static readonly DependencyProperty InitialDelayMsProperty = DependencyProperty.Register(
        nameof(InitialDelayMs), typeof(int), typeof(MarqueeTextControl),
        new PropertyMetadata(1000, OnVisualPropertyChanged));

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public Brush TextBrush
    {
        get => (Brush)GetValue(TextBrushProperty);
        set => SetValue(TextBrushProperty, value);
    }

    public double TextFontSize
    {
        get => (double)GetValue(TextFontSizeProperty);
        set => SetValue(TextFontSizeProperty, value);
    }

    public FontWeight TextFontWeight
    {
        get => (FontWeight)GetValue(TextFontWeightProperty);
        set => SetValue(TextFontWeightProperty, value);
    }

    public int InitialDelayMs
    {
        get => (int)GetValue(InitialDelayMsProperty);
        set => SetValue(InitialDelayMsProperty, value);
    }

    public MarqueeTextControl()
    {
        _translate = new TranslateTransform();
        _primaryText = new TextBlock { TextWrapping = TextWrapping.NoWrap, MaxLines = 1 };
        _spacerText = new TextBlock { Width = GapPx, IsHitTestVisible = false, Opacity = 0 };
        _dupText = new TextBlock { TextWrapping = TextWrapping.NoWrap, MaxLines = 1, Opacity = 0 };

        // StackPanel inside Canvas always measures & arranges to full unconstrained width (zero mid-word crop)
        _trackPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            RenderTransform = _translate
        };
        _trackPanel.Children.Add(_primaryText);
        _trackPanel.Children.Add(_spacerText);
        _trackPanel.Children.Add(_dupText);

        _clipHost = new Canvas
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Clip = new RectangleGeometry()
        };
        _clipHost.Children.Add(_trackPanel);
        Content = _clipHost;

        SizeChanged += (_, e) => UpdateClipAndAnimation(e.NewSize.Width, e.NewSize.Height);
        Loaded += (_, _) =>
        {
            Register(this);
            SyncTextProperties();
            UpdateClipAndAnimation(ActualWidth, ActualHeight);
        };
        Unloaded += (_, _) =>
        {
            Unregister(this);
            StopAnimation();
        };
    }

    public static void NotifyScrollingActivity(DispatcherQueue? queue)
    {
        if (queue is null) return;
        bool wasScrolling;
        lock (ScrollLock)
        {
            wasScrolling = _isGlobalScrolling;
            _isGlobalScrolling = true;
            if (_globalSettleTimer is null)
            {
                _globalSettleTimer = queue.CreateTimer();
                _globalSettleTimer.Interval = TimeSpan.FromMilliseconds(900);
                _globalSettleTimer.IsRepeating = false;
                _globalSettleTimer.Tick += (_, _) =>
                {
                    _isGlobalScrolling = false;
                    BroadcastRefresh();
                };
            }
            _globalSettleTimer.Stop();
            _globalSettleTimer.Start();
        }
        if (!wasScrolling)
            BroadcastPause();
    }

    public static void Shutdown()
    {
        lock (ScrollLock)
        {
            _globalSettleTimer?.Stop();
            _globalSettleTimer = null;
            _isGlobalScrolling = false;
        }
    }

    private static void Register(MarqueeTextControl ctrl)
    {
        lock (ScrollLock)
        {
            for (int i = Instances.Count - 1; i >= 0; i--)
            {
                if (!Instances[i].TryGetTarget(out var target) || ReferenceEquals(target, ctrl))
                    Instances.RemoveAt(i);
            }
            Instances.Add(new WeakReference<MarqueeTextControl>(ctrl));
        }
    }

    private static void Unregister(MarqueeTextControl ctrl)
    {
        lock (ScrollLock)
        {
            for (int i = Instances.Count - 1; i >= 0; i--)
            {
                if (!Instances[i].TryGetTarget(out var target) || ReferenceEquals(target, ctrl))
                    Instances.RemoveAt(i);
            }
        }
    }

    private static void BroadcastPause()
    {
        List<MarqueeTextControl> active;
        lock (ScrollLock)
        {
            active = GatherAliveLocked();
        }
        foreach (var ctrl in active)
            ctrl.StopAnimation();
    }

    private static void BroadcastRefresh()
    {
        List<MarqueeTextControl> active;
        lock (ScrollLock)
        {
            active = GatherAliveLocked();
        }
        foreach (var ctrl in active)
        {
            if (ctrl.IsLoaded)
                ctrl.UpdateClipAndAnimation(ctrl.ActualWidth, ctrl.ActualHeight);
        }
    }

    private static List<MarqueeTextControl> GatherAliveLocked()
    {
        var list = new List<MarqueeTextControl>(Instances.Count);
        for (int i = Instances.Count - 1; i >= 0; i--)
        {
            if (Instances[i].TryGetTarget(out var target))
                list.Add(target);
            else
                Instances.RemoveAt(i);
        }
        return list;
    }

    private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not MarqueeTextControl ctrl) return;
        ctrl.SyncTextProperties();
        if (ctrl.IsLoaded)
            ctrl.UpdateClipAndAnimation(ctrl.ActualWidth, ctrl.ActualHeight);
    }

    private void SyncTextProperties()
    {
        var text = Text ?? string.Empty;
        _primaryText.Text = text;
        _primaryText.Foreground = TextBrush;
        _primaryText.FontSize = TextFontSize;
        _primaryText.FontWeight = TextFontWeight;

        _dupText.Text = text;
        _dupText.Foreground = TextBrush;
        _dupText.FontSize = TextFontSize;
        _dupText.FontWeight = TextFontWeight;

        var lineHeight = Math.Ceiling(TextFontSize * 1.42);
        Height = lineHeight;
        _clipHost.Height = lineHeight;
        _primaryText.Measure(new Size(double.PositiveInfinity, lineHeight));
        _measuredTextWidth = _primaryText.DesiredSize.Width;
        _lastStepDistance = -1;
    }

    private void UpdateClipAndAnimation(double width, double height)
    {
        if (width <= 0) return;
        var clipHeight = height > 0 ? height : Math.Ceiling(TextFontSize * 1.42);
        if (_clipHost.Clip is RectangleGeometry rg)
            rg.Rect = new Rect(0, 0, width, clipHeight);

        var overflow = _measuredTextWidth - width;
        if (overflow <= 2.0 || _isGlobalScrolling)
        {
            _dupText.Opacity = 0;
            StopAnimation();
            return;
        }

        _dupText.Opacity = 1;
        var stepDistance = _measuredTextWidth + GapPx;
        if (Math.Abs(stepDistance - _lastStepDistance) < 1.0 && _storyboard is not null)
            return;

        StartMarquee(stepDistance);
    }

    private void StartMarquee(double stepDistance)
    {
        StopAnimation();
        _lastStepDistance = stepDistance;

        var delaySec = Math.Max(0.4, InitialDelayMs / 1000.0);
        var slideSec = Math.Max(2.2, stepDistance / SpeedPxPerSec);

        // Matches prototype shMarqueeLoop & Android basicMarquee: hold at 0, glide left until duplicate meets 0, wrap seamlessly
        var anim = new DoubleAnimationUsingKeyFrames
        {
            RepeatBehavior = RepeatBehavior.Forever
        };
        anim.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 0 });
        anim.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromSeconds(delaySec), Value = 0 });
        anim.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromSeconds(delaySec + slideSec), Value = -stepDistance });
        anim.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.FromSeconds(delaySec + slideSec + 0.01), Value = 0 });

        Storyboard.SetTarget(anim, _translate);
        Storyboard.SetTargetProperty(anim, nameof(TranslateTransform.X));

        _storyboard = new Storyboard();
        _storyboard.Children.Add(anim);
        _storyboard.Begin();
    }

    private void StopAnimation()
    {
        if (_storyboard is not null)
        {
            _storyboard.Stop();
            _storyboard = null;
        }
        _translate.X = 0;
        _lastStepDistance = -1;
    }
}
