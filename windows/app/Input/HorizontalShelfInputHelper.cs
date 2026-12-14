using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace StreamHub.Windows.Input;

/// <summary>
/// Provides smooth horizontal drag-to-scroll, clean pointer/touch/pen click handling (with WinUI
/// ScrollViewer capture-loss resilience via TappedEvent fallback), arrow button auto-visibility,
/// and proper vertical mouse-wheel propagation on horizontal media rails.
/// </summary>
public sealed class HorizontalShelfInputHelper
{
    private const double DragThresholdPx = 14.0;

    private readonly ScrollViewer _scrollViewer;
    private readonly UIElement _contentTarget;
    private readonly Action<object>? _onItemActivated;
    private Button? _prevButton;
    private Button? _nextButton;

    private bool _pointerDown;
    private bool _isTouchPointer;
    private bool _isDragging;
    private bool _verticalScrollDetected;
    private global::Windows.Foundation.Point _pressPos;
    private double _startOffset;
    private object? _pendingPayload;
    private long _lastDragEndTick;
    private long _lastActivatedTick;

    private WeakReference<ScrollViewer>? _lastVertScroller;
    private double _pendingVertTarget;
    private long _lastVertWheelTick;

    public bool IsDragging => _isDragging;

    public bool ShouldSuppressSurfaceClick()
    {
        var now = Environment.TickCount64;
        return _isDragging || (now - _lastDragEndTick) < 250 || (now - _lastActivatedTick) < 250;
    }

    public void MarkActivated() => _lastActivatedTick = Environment.TickCount64;

    private HorizontalShelfInputHelper(ScrollViewer scrollViewer, UIElement contentTarget, Action<object>? onItemActivated)
    {
        _scrollViewer = scrollViewer;
        _contentTarget = contentTarget;
        _onItemActivated = onItemActivated;

        // Intercept PointerWheelChanged BEFORE ScrollViewer's native handler so vertical mouse/touchpad scroll never leaks horizontally
        _contentTarget.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(OnPointerWheelChanged), false);
        _scrollViewer.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(OnPointerWheelChanged), false);
        _contentTarget.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnPointerPressed), true);
        _contentTarget.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnPointerMoved), true);
        _contentTarget.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnPointerReleased), true);
        _contentTarget.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(OnPointerCaptureLost), true);
        _contentTarget.AddHandler(UIElement.TappedEvent, new TappedEventHandler(OnTapped), true);

        _scrollViewer.ViewChanged += (_, _) =>
        {
            UpdateArrowVisibility();
            StreamHub.Windows.UI.Controls.MarqueeTextControl.NotifyScrollingActivity(_scrollViewer.DispatcherQueue);
        };
        _scrollViewer.SizeChanged += (_, _) => UpdateArrowVisibility();
        if (_contentTarget is FrameworkElement fe)
            fe.SizeChanged += (_, _) => UpdateArrowVisibility();
    }

    public static HorizontalShelfInputHelper Attach(ScrollViewer scrollViewer, UIElement contentTarget, Action<object>? onItemActivated = null)
        => new(scrollViewer, contentTarget, onItemActivated);

    public void BindArrows(Button? prevButton, Button? nextButton)
    {
        _prevButton = prevButton;
        _nextButton = nextButton;
        UpdateArrowVisibility();
    }

    public void UpdateArrowVisibility()
    {
        if (_prevButton is null && _nextButton is null) return;
        double max = _scrollViewer.ScrollableWidth;
        double offset = _scrollViewer.HorizontalOffset;
        bool hasOverflow = max > 4.0;
        if (_prevButton is not null)
        {
            _prevButton.Visibility = hasOverflow ? Visibility.Visible : Visibility.Collapsed;
            _prevButton.IsEnabled = hasOverflow && offset > 2.0;
            _prevButton.Opacity = 1.0;
        }
        if (_nextButton is not null)
        {
            _nextButton.Visibility = hasOverflow ? Visibility.Visible : Visibility.Collapsed;
            _nextButton.IsEnabled = hasOverflow && offset < max - 2.0;
            _nextButton.Opacity = 1.0;
        }
    }

    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (e.Handled) return;

        var point = e.GetCurrentPoint(_scrollViewer);
        var props = point.Properties;
        var now = Environment.TickCount64;

        var shiftDown = Microsoft.UI.Input.InputKeyboardSource
            .GetKeyStateForCurrentThread(global::Windows.System.VirtualKey.Shift)
            .HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);

        if (shiftDown && _scrollViewer.ScrollableWidth > 0)
        {
            var hTarget = Math.Clamp(_scrollViewer.HorizontalOffset - props.MouseWheelDelta * 1.15, 0, _scrollViewer.ScrollableWidth);
            _scrollViewer.ChangeView(hTarget, null, null, disableAnimation: false);
            e.Handled = true;
            return;
        }

        // Only scroll horizontally on explicit hardware tilt wheel when not actively vertical-scrolling
        if (props.IsHorizontalMouseWheel && Math.Abs(props.MouseWheelDelta) >= 20 && (now - _lastVertWheelTick) > 280)
        {
            if (_scrollViewer.ScrollableWidth > 0)
            {
                var hTarget = Math.Clamp(_scrollViewer.HorizontalOffset + props.MouseWheelDelta, 0, _scrollViewer.ScrollableWidth);
                _scrollViewer.ChangeView(hTarget, null, null, disableAnimation: false);
            }
            e.Handled = true;
            return;
        }

        // Route vertical mouse wheel & touchpad vertical scroll cleanly to parent page without moving horizontal shelf
        var parentVert = FindAncestorVerticalScrollViewer(_scrollViewer);
        if (parentVert is not null)
        {
            var sameScroller = _lastVertScroller is not null &&
                               _lastVertScroller.TryGetTarget(out var prev) &&
                               ReferenceEquals(prev, parentVert) &&
                               (now - _lastVertWheelTick) < 180 &&
                               Math.Abs(_pendingVertTarget - parentVert.VerticalOffset) <= 180;

            var baseY = sameScroller
                ? _pendingVertTarget
                : parentVert.VerticalOffset;
            var vTarget = Math.Clamp(baseY - props.MouseWheelDelta * 1.15, 0, parentVert.ScrollableHeight);
            _lastVertScroller = new WeakReference<ScrollViewer>(parentVert);
            _pendingVertTarget = vTarget;
            _lastVertWheelTick = now;
            parentVert.ChangeView(null, vTarget, null, disableAnimation: false);
            e.Handled = true;
        }
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(_scrollViewer);
        if (point.Properties.IsRightButtonPressed || point.Properties.IsMiddleButtonPressed)
            return;
        if (point.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed)
            return;

        if (IsInsideButton(e.OriginalSource as DependencyObject, _contentTarget))
            return;

        _pointerDown = true;
        _isTouchPointer = point.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch;
        _isDragging = false;
        _verticalScrollDetected = false;
        _pressPos = point.Position;
        _startOffset = _scrollViewer.HorizontalOffset;
        _pendingPayload = FindTaggedPayload(e.OriginalSource as DependencyObject, _contentTarget);
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_pointerDown) return;

        var point = e.GetCurrentPoint(_scrollViewer);
        if (point.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed)
        {
            EndDrag(e.Pointer, triggerClick: false);
            return;
        }

        var dx = point.Position.X - _pressPos.X;
        var dy = point.Position.Y - _pressPos.Y;

        if (!_isDragging && Math.Abs(dy) >= 16.0 && Math.Abs(dy) > Math.Abs(dx))
        {
            _verticalScrollDetected = true;
            _pendingPayload = null;
            return;
        }

        // For touch input, let native OS DirectManipulation handle horizontal swipe cleanly without stealing capture
        if (_isTouchPointer)
        {
            if (Math.Abs(dx) >= DragThresholdPx)
            {
                _isDragging = true;
                _pendingPayload = null;
            }
            return;
        }

        if (!_isDragging && !_verticalScrollDetected && Math.Abs(dx) >= DragThresholdPx && _scrollViewer.ScrollableWidth > 0)
        {
            if (!_contentTarget.CapturePointer(e.Pointer))
            {
                _pointerDown = false;
                _pendingPayload = null;
                return;
            }
            _isDragging = true;
            _pendingPayload = null;
        }

        if (_isDragging)
        {
            var target = Math.Clamp(_startOffset - dx, 0, _scrollViewer.ScrollableWidth);
            _scrollViewer.ChangeView(target, null, null, disableAnimation: true);
            e.Handled = true;
        }
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_pointerDown) return;
        var point = e.GetCurrentPoint(_scrollViewer);
        var movedTooFar = Math.Abs(point.Position.X - _pressPos.X) >= DragThresholdPx ||
                          Math.Abs(point.Position.Y - _pressPos.Y) >= DragThresholdPx;
        var wasDragging = _isDragging;
        EndDrag(e.Pointer, triggerClick: !_isDragging && !_verticalScrollDetected && !movedTooFar);
        if (wasDragging) e.Handled = true;
    }

    private void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        // Only treat capture loss as cancelled drag if we actually started dragging
        if (_pointerDown) EndDrag(null, triggerClick: false);
    }

    private void OnTapped(object sender, TappedRoutedEventArgs e)
    {
        if (e.Handled || IsInsideButton(e.OriginalSource as DependencyObject, _contentTarget))
            return;

        var now = Environment.TickCount64;
        if (_isDragging || (now - _lastDragEndTick) < 250 || (now - _lastActivatedTick) < 250)
            return;

        var payload = FindTaggedPayload(e.OriginalSource as DependencyObject, _contentTarget);
        if (payload is null) return;

        _lastActivatedTick = now;
        e.Handled = true;
        _onItemActivated?.Invoke(payload);
    }

    private void EndDrag(Pointer? pointer, bool triggerClick)
    {
        var payload = _pendingPayload;
        var wasDragging = _isDragging;
        _pointerDown = false;
        _isTouchPointer = false;
        _isDragging = false;
        _verticalScrollDetected = false;
        _pendingPayload = null;

        if (wasDragging)
        {
            _lastDragEndTick = Environment.TickCount64;
            if (pointer is not null)
            {
                try { _contentTarget.ReleasePointerCapture(pointer); } catch { }
            }
        }

        if (triggerClick && !wasDragging && payload is not null)
        {
            var now = Environment.TickCount64;
            if ((now - _lastActivatedTick) >= 250)
            {
                _lastActivatedTick = now;
                _onItemActivated?.Invoke(payload);
            }
        }
    }

    private static ScrollViewer? FindAncestorVerticalScrollViewer(DependencyObject start)
    {
        var current = VisualTreeHelper.GetParent(start);
        while (current is not null)
        {
            if (current is ScrollViewer sv && sv.VerticalScrollMode != ScrollMode.Disabled)
                return sv;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private static object? FindTaggedPayload(DependencyObject? node, DependencyObject stopAt)
    {
        while (node is not null && node != stopAt)
        {
            if (node is FrameworkElement fe && fe.Tag is not null)
                return fe.Tag;
            node = VisualTreeHelper.GetParent(node);
        }
        return null;
    }

    private static bool IsInsideButton(DependencyObject? node, DependencyObject stopAt)
    {
        while (node is not null && node != stopAt)
        {
            if (node is Button) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }
}
