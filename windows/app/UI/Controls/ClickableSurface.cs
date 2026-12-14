using System;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace StreamHub.Windows.UI.Controls;

/// <summary>
/// Interactive Grid container (unsealed Panel with native Background, BorderBrush, CornerRadius, and Padding)
/// that sets the native Windows Hand cursor, applies hover border/background states, exposes UIA Invoke support,
/// and fires <see cref="Clicked"/> reliably across mouse, touchpad, pen, and touch taps.
/// </summary>
public sealed class ClickableSurface : Grid
{
    public static readonly DependencyProperty HoverBorderBrushProperty = DependencyProperty.Register(
        nameof(HoverBorderBrush),
        typeof(Brush),
        typeof(ClickableSurface),
        new PropertyMetadata(new SolidColorBrush(ColorHelper.FromArgb(190, 255, 255, 255))));

    public static readonly DependencyProperty HoverBackgroundProperty = DependencyProperty.Register(
        nameof(HoverBackground),
        typeof(Brush),
        typeof(ClickableSurface),
        new PropertyMetadata(null));

    public Brush? HoverBorderBrush
    {
        get => (Brush?)GetValue(HoverBorderBrushProperty);
        set => SetValue(HoverBorderBrushProperty, value);
    }

    public Brush? HoverBackground
    {
        get => (Brush?)GetValue(HoverBackgroundProperty);
        set => SetValue(HoverBackgroundProperty, value);
    }

    private Brush? _restBorderBrush;
    private Brush? _restBackground;
    private bool _isPointerOver;

    public event Action<ClickableSurface>? Clicked;

    public ClickableSurface()
    {
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);
        Background ??= new SolidColorBrush(Colors.Transparent);
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        PointerEntered += OnSurfacePointerEntered;
        PointerExited += OnSurfacePointerExited;
        PointerCanceled += OnSurfacePointerExited;
        PointerCaptureLost += OnSurfacePointerExited;
        Unloaded += (_, _) => ResetHoverState();
        Tapped += OnSurfaceTapped;
        KeyDown += OnSurfaceKeyDown;
    }

    internal void RaiseInvokeClick() => Clicked?.Invoke(this);

    protected override AutomationPeer OnCreateAutomationPeer() => new ClickableSurfaceAutomationPeer(this);

    public void ResetHoverState()
    {
        if (!_isPointerOver) return;
        _isPointerOver = false;
        if (_restBorderBrush is not null && (HoverBorderBrush is null || ReferenceEquals(BorderBrush, HoverBorderBrush)))
            BorderBrush = _restBorderBrush;
        if (_restBackground is not null && (HoverBackground is null || ReferenceEquals(Background, HoverBackground)))
            Background = _restBackground;
        _restBorderBrush = null;
        _restBackground = null;
    }

    private void OnSurfacePointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (!_isPointerOver)
        {
            _restBorderBrush = BorderBrush;
            _restBackground = Background;
        }
        _isPointerOver = true;
        if (HoverBorderBrush is not null)
            BorderBrush = HoverBorderBrush;
        if (HoverBackground is not null)
            Background = HoverBackground;
    }

    private void OnSurfacePointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isPointerOver = false;
        if (_restBorderBrush is not null && (HoverBorderBrush is null || ReferenceEquals(BorderBrush, HoverBorderBrush)))
            BorderBrush = _restBorderBrush;
        if (_restBackground is not null && (HoverBackground is null || ReferenceEquals(Background, HoverBackground)))
            Background = _restBackground;
        _restBorderBrush = null;
        _restBackground = null;
    }

    private void OnSurfaceTapped(object sender, TappedRoutedEventArgs e)
    {
        if (e.Handled || IsInsideChildButton(e.OriginalSource as DependencyObject, this))
            return;
        Clicked?.Invoke(this);
    }

    private void OnSurfaceKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled || IsInsideChildButton(e.OriginalSource as DependencyObject, this))
            return;
        if (e.Key is global::Windows.System.VirtualKey.Enter
            or global::Windows.System.VirtualKey.Space
            or global::Windows.System.VirtualKey.GamepadA)
        {
            e.Handled = true;
            Clicked?.Invoke(this);
        }
    }

    private static bool IsInsideChildButton(DependencyObject? node, DependencyObject stopAt)
    {
        while (node is not null && node != stopAt)
        {
            if (node is Button) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }
}

public sealed class ClickableSurfaceAutomationPeer : FrameworkElementAutomationPeer, IInvokeProvider
{
    private readonly ClickableSurface _owner;

    public ClickableSurfaceAutomationPeer(ClickableSurface owner) : base(owner) => _owner = owner;

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;

    protected override string GetClassNameCore() => nameof(ClickableSurface);

    protected override object? GetPatternCore(PatternInterface patternInterface) =>
        patternInterface == PatternInterface.Invoke ? this : base.GetPatternCore(patternInterface);

    public void Invoke() => _owner.RaiseInvokeClick();
}
