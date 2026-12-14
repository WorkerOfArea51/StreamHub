using System;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using WinRT.Interop;

namespace StreamHub.Windows.NativeOS;

/// <summary>
/// Configures native Windows 11 Mica/Acrylic glass backdrop, dark cinema titlebar,
/// fullscreen switching, and Win32 child HWND management for zero-copy Direct3D11 libmpv rendering.
/// </summary>
public static partial class WindowBackdropHelper
{
    private const int WsChild = 0x40000000;
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsVisible = 0x10000000;
    private const int WsClipsiblings = 0x04000000;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExTransparent = 0x00000020;
    private const uint SwpNosize = 0x0001;
    private const uint SwpNomove = 0x0002;
    private const uint SwpNoZorder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(
        int dwExStyle,
        string lpClassName,
        string lpWindowName,
        int dwStyle,
        int x, int y, int nWidth, int nHeight,
        nint hWndParent,
        nint hMenu,
        nint hInstance,
        nint lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveWindow(nint hWnd, int x, int y, int nWidth, int nHeight, [MarshalAs(UnmanagedType.Bool)] bool bRepaint);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint hWnd);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? lpModuleName);

    public static void ConfigureStreamHubWindow(Window window)
    {
        // Keep pure StreamHub Cinema Obsidian canvas (never let Mica bleed desktop wallpaper colors through)
        window.SystemBackdrop = null;

        window.ExtendsContentIntoTitleBar = true;
        var appWindow = GetAppWindow(window);
        TryApplyWindowIcon(appWindow);
        if (!AppWindowTitleBar.IsCustomizationSupported()) return;

        var titleBar = appWindow.TitleBar;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = global::Windows.UI.Color.FromArgb(255, 245, 245, 247);
        titleBar.ButtonHoverBackgroundColor = global::Windows.UI.Color.FromArgb(40, 255, 255, 255);
        titleBar.ButtonHoverForegroundColor = Colors.White;
    }

    public static bool IsMaximized(Window window)
    {
        var appWindow = GetAppWindow(window);
        return appWindow.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Maximized;
    }

    public static global::Windows.Graphics.RectInt32 GetWindowBounds(Window window)
    {
        var appWindow = GetAppWindow(window);
        return new global::Windows.Graphics.RectInt32(
            appWindow.Position.X,
            appWindow.Position.Y,
            appWindow.Size.Width,
            appWindow.Size.Height);
    }

    public static void SetFullscreen(Window window, bool fullscreen, bool restoreMaximized = false, global::Windows.Graphics.RectInt32? restoreBounds = null)
    {
        var appWindow = GetAppWindow(window);
        if (fullscreen)
        {
            if (appWindow.Presenter.Kind != AppWindowPresenterKind.FullScreen)
                appWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
            return;
        }

        if (appWindow.Presenter.Kind != AppWindowPresenterKind.Overlapped)
            appWindow.SetPresenter(AppWindowPresenterKind.Overlapped);

        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMinimizable = true;
            presenter.IsMaximizable = true;
            presenter.IsResizable = true;

            if (restoreBounds is { Width: > 400, Height: > 300 } b)
                appWindow.MoveAndResize(b);

            if (restoreMaximized)
            {
                presenter.Maximize();
                return;
            }
            if (presenter.State == OverlappedPresenterState.Maximized)
                presenter.Restore();
        }

        if (restoreBounds is { Width: > 400, Height: > 300 } b2 && appWindow.Presenter is not OverlappedPresenter)
        {
            appWindow.MoveAndResize(b2);
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    public static void MinimizeWindow(Window window)
    {
        var appWindow = GetAppWindow(window);
        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.Minimize();
            return;
        }
        ShowWindow(WindowNative.GetWindowHandle(window), 6); // SW_MINIMIZE works cleanly even in FullScreen presenter
    }

    public static void RestoreWindow(Window window)
    {
        var appWindow = GetAppWindow(window);
        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            if (presenter.State == OverlappedPresenterState.Minimized)
                presenter.Restore();
            return;
        }
        var hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd != IntPtr.Zero)
            ShowWindow(hwnd, 9); // SW_RESTORE works reliably in FullScreen presenter
    }

    public static void ConfigureWindowMode(
        Window window,
        bool isCompactGate,
        bool restoreMaximized = false,
        global::Windows.Graphics.RectInt32? restoreAppBounds = null)
    {
        var appWindow = GetAppWindow(window);
        if (appWindow.Presenter.Kind != AppWindowPresenterKind.Overlapped)
            appWindow.SetPresenter(AppWindowPresenterKind.Overlapped);

        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMinimizable = !isCompactGate;
            presenter.IsMaximizable = !isCompactGate;
            presenter.IsResizable = !isCompactGate;

            if (isCompactGate && presenter.State == OverlappedPresenterState.Maximized)
                presenter.Restore();
            else if (!isCompactGate && restoreMaximized)
            {
                presenter.Maximize();
                return;
            }
        }

        if (!isCompactGate && restoreAppBounds is { Width: > 400, Height: > 300 } saved)
        {
            appWindow.MoveAndResize(saved);
            return;
        }

        var targetWidth = isCompactGate ? 760 : 1280;
        var targetHeight = isCompactGate ? 445 : 800;

        // Scale logical DIP dimensions by monitor DPI so the window matches visually on 100%-200% scaling
        var hwnd = WindowNative.GetWindowHandle(window);
        var dpi = GetDpiForWindow(hwnd);
        var scale = dpi > 0 ? dpi / 96.0 : 1.0;
        var pxW = (int)Math.Round(targetWidth * scale);
        var pxH = (int)Math.Round(targetHeight * scale);

        var displayArea = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Nearest);
        var work = displayArea.WorkArea;
        var x = work.X + Math.Max(0, (work.Width - pxW) / 2);
        var y = work.Y + Math.Max(0, (work.Height - pxH) / 2);

        appWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(x, y, pxW, pxH));
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint hwnd, ref POINT lpPoint);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint hWnd);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("gdi32.dll")]
    private static extern nint CreateRoundRectRgn(int nLeftRect, int nTopRect, int nRightRect, int nBottomRect, int nWidthEllipse, int nHeightEllipse);

    [DllImport("gdi32.dll")]
    private static extern int CombineRgn(nint hrgnDest, nint hrgnSrc1, nint hrgnSrc2, int fnCombineMode);

    [DllImport("gdi32.dll")]
    private static extern nint CreateSolidBrush(int crColor);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint hObject);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(nint hWnd, nint hRgn, [MarshalAs(UnmanagedType.Bool)] bool bRedraw);

    public static void ClipWindowToSinglePill(Window window, int pxW, int pxH, int ellipsePx = -1)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd == IntPtr.Zero || pxW <= 0 || pxH <= 0) return;
        int e = ellipsePx > 0 ? ellipsePx : pxH;
        var rgn = CreateRoundRectRgn(0, 0, pxW + 1, pxH + 1, e, e);
        if (rgn != IntPtr.Zero && SetWindowRgn(hwnd, rgn, true) == 0)
            DeleteObject(rgn);
    }

    public static void ClipWindowToRoundedPills(Window window, System.Collections.Generic.IReadOnlyList<(double X, double Y, double W, double H, double Corner)> pillsDip, double scale)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd == IntPtr.Zero || pillsDip.Count == 0) return;

        nint combined = IntPtr.Zero;
        foreach (var (x, y, w, h, corner) in pillsDip)
        {
            if (w <= 2 || h <= 2) continue;
            int px = (int)Math.Floor(x * scale);
            int py = (int)Math.Floor(y * scale);
            int pw = (int)Math.Ceiling(w * scale);
            int ph = (int)Math.Ceiling(h * scale);
            int ell = Math.Max(4, (int)Math.Round(corner * 2.0 * scale));
            var part = CreateRoundRectRgn(px, py, px + pw + 1, py + ph + 1, ell, ell);
            if (part == IntPtr.Zero) continue;

            if (combined == IntPtr.Zero)
            {
                combined = part;
            }
            else
            {
                CombineRgn(combined, combined, part, 2); // RGN_OR
                DeleteObject(part);
            }
        }
        if (combined != IntPtr.Zero && SetWindowRgn(hwnd, combined, true) == 0)
            DeleteObject(combined);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    public static bool IsWindowMinimized(Window window)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        return hwnd != IntPtr.Zero && IsIconic(hwnd);
    }

    public static void SetOverlayOwner(Window overlay, nint ownerHwnd)
    {
        var overlayHwnd = WindowNative.GetWindowHandle(overlay);
        if (overlayHwnd != IntPtr.Zero && ownerHwnd != IntPtr.Zero)
            SetWindowLongPtr(overlayHwnd, -8, ownerHwnd); // GWLP_HWNDPARENT
    }

    public static void ConfigureFloatingOverlayWindow(Window overlay, Window owner, bool topMost = false, bool roundCorners = true, bool clickThrough = false)
        => ConfigureFloatingOverlayWindow(overlay, WindowNative.GetWindowHandle(owner), topMost, roundCorners, clickThrough);

    public static void ConfigureFloatingOverlayWindow(Window overlay, nint ownerHwnd, bool topMost = false, bool roundCorners = true, bool clickThrough = false)
    {
        var overlayHwnd = WindowNative.GetWindowHandle(overlay);
        if (overlayHwnd != IntPtr.Zero && ownerHwnd != IntPtr.Zero)
        {
            SetWindowLongPtr(overlayHwnd, -8, ownerHwnd); // GWLP_HWNDPARENT
        }

        var appWindow = GetAppWindow(overlay);
        try { appWindow.IsShownInSwitchers = false; } catch { }
        if (appWindow.Presenter.Kind != AppWindowPresenterKind.Overlapped)
            appWindow.SetPresenter(AppWindowPresenterKind.Overlapped);

        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsResizable = false;
            presenter.IsAlwaysOnTop = topMost;
            try { presenter.SetBorderAndTitleBar(false, false); } catch { }
        }

        if (overlayHwnd != IntPtr.Zero)
        {
            // Strip OS window borders/caption cleanly and mark as tool/no-activate popup
            long style = GetWindowLongPtr(overlayHwnd, -16).ToInt64();
            style = (style & ~0x00CF0000L) | unchecked((uint)WsPopup);
            SetWindowLongPtr(overlayHwnd, -16, (nint)style);

            long exStyle = GetWindowLongPtr(overlayHwnd, -20).ToInt64();
            exStyle = (exStyle & ~0x00000300L) | unchecked((uint)(WsExToolWindow | WsExNoActivate | (clickThrough ? WsExTransparent : 0)));
            SetWindowLongPtr(overlayHwnd, -20, (nint)exStyle);

            SetWindowPos(overlayHwnd, IntPtr.Zero, 0, 0, 0, 0, SwpNomove | SwpNosize | SwpNoZorder | SwpNoActivate | SwpFrameChanged);

            int borderColor = roundCorners ? 0x00463A36 : unchecked((int)0xFFFFFFFE); // Subtle slate border vs DWMWA_COLOR_NONE
            DwmSetWindowAttribute(overlayHwnd, 34, ref borderColor, sizeof(int));

            int pref = roundCorners ? 2 : 1; // 2=DWMWCP_ROUND, 1=DWMWCP_DONOTROUND
            DwmSetWindowAttribute(overlayHwnd, 33, ref pref, sizeof(int));
        }
    }

    private static void TryApplyWindowIcon(AppWindow appWindow)
    {
        try
        {
            var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "StreamHub.ico");
            if (System.IO.File.Exists(iconPath))
                appWindow.SetIcon(iconPath);
        }
        catch { }
    }

    public static void ConfigureIndependentMiniPlayerWindow(Window mini, bool topMost)
    {
        var appWindow = GetAppWindow(mini);
        TryApplyWindowIcon(appWindow);
        try { appWindow.IsShownInSwitchers = true; } catch { }
        if (appWindow.Presenter.Kind != AppWindowPresenterKind.Overlapped)
            appWindow.SetPresenter(AppWindowPresenterKind.Overlapped);

        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsResizable = true;
            presenter.IsAlwaysOnTop = topMost;
            try { presenter.SetBorderAndTitleBar(false, false); } catch { }
        }

        var hwnd = WindowNative.GetWindowHandle(mini);
        if (hwnd != IntPtr.Zero)
        {
            long exStyle = GetWindowLongPtr(hwnd, -20).ToInt64();
            exStyle |= unchecked((uint)WsExNoActivate);
            SetWindowLongPtr(hwnd, -20, (nint)exStyle);

            int borderNone = unchecked((int)0xFFFFFFFE);
            DwmSetWindowAttribute(hwnd, 34, ref borderNone, sizeof(int));
            int roundOn = 2;
            DwmSetWindowAttribute(hwnd, 33, ref roundOn, sizeof(int));
        }
    }

    public static void SetOverlayClickThrough(Window overlay, bool clickThrough)
    {
        var hwnd = WindowNative.GetWindowHandle(overlay);
        if (hwnd == IntPtr.Zero) return;
        long ex = GetWindowLongPtr(hwnd, -20).ToInt64();
        if (clickThrough) ex |= WsExTransparent;
        else ex &= ~WsExTransparent;
        SetWindowLongPtr(hwnd, -20, (nint)ex);
    }

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(nint hwnd, uint crKey, byte bAlpha, uint dwFlags);

    public static void ConfigureLayeredTintWindow(Window overlay, nint ownerHwnd, byte alpha)
    {
        var hwnd = WindowNative.GetWindowHandle(overlay);
        ConfigureFloatingOverlayWindow(overlay, ownerHwnd, topMost: false, roundCorners: false, clickThrough: true);
        if (hwnd == IntPtr.Zero) return;
        long ex = GetWindowLongPtr(hwnd, -20).ToInt64();
        ex |= 0x00080000L; // WS_EX_LAYERED
        SetWindowLongPtr(hwnd, -20, (nint)ex);
        SetLayeredWindowAttributes(hwnd, 0, alpha, 0x02); // LWA_ALPHA
    }

    public static global::Windows.Graphics.RectInt32 GetWorkAreaForWindow(Window window)
    {
        var appWindow = GetAppWindow(window);
        return DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
    }

    public static double GetRasterizationScale(Window window)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        var dpi = hwnd != IntPtr.Zero ? GetDpiForWindow(hwnd) : 96u;
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    public static void AttachKeyboardForwarder(Window window, StreamHub.Windows.Input.KeyboardShortcutRouter router, Func<bool>? canRoute = null)
    {
        if (window.Content is not UIElement root) return;
        root.AddHandler(UIElement.KeyDownEvent, new Microsoft.UI.Xaml.Input.KeyEventHandler((_, e) =>
        {
            if (canRoute is not null && !canRoute()) return;
            var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root.XamlRoot);
            bool typing = focused is Microsoft.UI.Xaml.Controls.TextBox or Microsoft.UI.Xaml.Controls.PasswordBox;
            router.HandleKeyDown(e, typing);
        }), true);
        root.AddHandler(UIElement.KeyUpEvent, new Microsoft.UI.Xaml.Input.KeyEventHandler((_, e) =>
        {
            if (canRoute is not null && !canRoute()) return;
            var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root.XamlRoot);
            bool typing = focused is Microsoft.UI.Xaml.Controls.TextBox or Microsoft.UI.Xaml.Controls.PasswordBox;
            router.HandleKeyUp(e, typing);
        }), true);
    }

    public static void SetWindowTopMost(Window window, bool topMost)
    {
        var appWindow = GetAppWindow(window);
        if (appWindow.Presenter is OverlappedPresenter p) p.IsAlwaysOnTop = topMost;
    }

    public static void ShowWindowNoActivate(Window window, bool visible)
    {
        try
        {
            var appWindow = GetAppWindow(window);
            if (visible)
            {
                if (!appWindow.IsVisible)
                    appWindow.Show(false);
            }
            else
            {
                if (appWindow.IsVisible)
                    appWindow.Hide();
            }
        }
        catch
        {
            SetHwndVisibilityNoActivate(WindowNative.GetWindowHandle(window), visible);
        }
    }

    public static void SetHwndVisibilityNoActivate(nint hwnd, bool visible)
    {
        if (hwnd == IntPtr.Zero) return;
        ShowWindow(hwnd, visible ? 4 : 0); // SW_SHOWNOACTIVATE = 4, SW_HIDE = 0
    }

    public static void PositionWindowPx(Window window, int x, int y, int width, int height)
    {
        var appWindow = GetAppWindow(window);
        appWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(x, y, Math.Max(40, width), Math.Max(28, height)));
    }

    public static (int X, int Y) ClientToScreenPx(Window window, int clientX, int clientY)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd == IntPtr.Zero) return (0, 0);
        var pt = new POINT { X = clientX, Y = clientY };
        ClientToScreen(hwnd, ref pt);
        return (pt.X, pt.Y);
    }

    public static void BeginDragMove(Window window)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd == IntPtr.Zero) return;
        foreach (var kv in _videoDragTrackers.Keys)
        {
            if (GetWindow(kv, 4) == hwnd)
                _videoDragTrackers.TryRemove(kv, out _);
        }
        if ((GetAsyncKeyState(0x01) & 0x8000) == 0) return;
        ReleaseCapture();
        SendMessage(hwnd, 0x00A1, (nint)2, 0); // WM_NCLBUTTONDOWN, HTCAPTION
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessage(nint hWnd, uint msg, nint wParam, nint lParam);

    public enum VideoHostInputKind { Move, LeftClick, LeftDoubleClick, RightClick, MiddleClick, DragDelta, MouseBack, Wheel }

    public readonly record struct VideoHostInputEvent(VideoHostInputKind Kind, int X, int Y, int WheelDelta, bool CtrlDown);

    private delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);
    private static readonly WndProcDelegate VideoHostWndProcDelegate = VideoHostWndProc;
    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
    private static extern nint CallWindowProc(nint lpPrevWndFunc, nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtrDelegate(nint hWnd, int nIndex, WndProcDelegate newProc);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public nint hIconSm;
    }

    [DllImport("user32.dll")]
    private static extern nint DefWindowProcW(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern nint LoadCursorW(nint hInstance, int lpCursorName);

    [DllImport("user32.dll")]
    private static extern nint SetCursor(nint hCursor);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private static readonly nint DefaultArrowCursor = LoadCursorW(IntPtr.Zero, 32512); // IDC_ARROW

    private sealed class VideoDragTracker { public int StartX, StartY, LastX, LastY; public bool Dragging; }
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<nint, Action<VideoHostInputEvent>> _videoHostCallbacks = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<nint, nint> _origVideoHostProcs = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<nint, bool> _videoHostHideCursor = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<nint, VideoDragTracker> _videoDragTrackers = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<nint, bool> _suppressNextLeftUp = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<nint, (int X, int Y)> _videoLastMousePos = new();
    private static bool _hostClassRegistered;
    private static readonly WndProcDelegate DefProcPin = DefWindowProcW;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    public static (int Width, int Height) GetClientSizePx(Window window)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd == IntPtr.Zero || !GetClientRect(hwnd, out var rc)) return (0, 0);
        return (Math.Max(1, rc.Right - rc.Left), Math.Max(1, rc.Bottom - rc.Top));
    }

    public static void SetWindowAlwaysOnTop(Window window, bool topMost)
    {
        var appWindow = GetAppWindow(window);
        if (appWindow.Presenter is OverlappedPresenter presenter)
            presenter.IsAlwaysOnTop = topMost;
    }

    public static void SetVideoHostCursorHidden(nint stageHwnd, bool hidden)
    {
        if (stageHwnd == IntPtr.Zero) return;
        _videoHostHideCursor[stageHwnd] = hidden;
        SetCursor(hidden ? IntPtr.Zero : DefaultArrowCursor);
    }

    public static nint CreateChildVideoHost(Window parentWindow, int x, int y, int width, int height, Action<VideoHostInputEvent>? onInput = null)
    {
        var parentHwnd = WindowNative.GetWindowHandle(parentWindow);
        var hInst = GetModuleHandleW(null);
        const string clsName = "StreamHubMpvHostClass";
        if (!_hostClassRegistered)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                style = 0x0008, // CS_DBLCLKS
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(DefProcPin),
                hInstance = hInst,
                hCursor = LoadCursorW(IntPtr.Zero, 32512), // IDC_ARROW
                hbrBackground = CreateSolidBrush(0x000A0605), // #05060A Cinema Obsidian (BGR COLORREF)
                lpszClassName = clsName
            };
            RegisterClassExW(ref wc);
            _hostClassRegistered = true;
        }

        // Owned WS_POPUP native video stage sits cleanly ABOVE WinUI's DesktopChildSiteBridge (zero XAML occlusion!)
        // while staying below HUD overlays whose GWLP_HWNDPARENT points to this stage HWND.
        var (sx, sy) = ClientToScreenPx(parentWindow, x, y);
        var stage = CreateWindowExW(
            WsExToolWindow | WsExNoActivate,
            clsName,
            "StreamHubMpvHost",
            WsPopup | WsClipsiblings,
            sx, sy, Math.Max(1, width), Math.Max(1, height),
            parentHwnd,
            IntPtr.Zero,
            hInst,
            IntPtr.Zero);

        if (stage != IntPtr.Zero)
        {
            int borderNone = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE
            DwmSetWindowAttribute(stage, 34, ref borderNone, sizeof(int));
            int roundOff = 1; // DWMWCP_DONOTROUND
            DwmSetWindowAttribute(stage, 33, ref roundOff, sizeof(int));

            if (onInput is not null)
            {
                _videoHostCallbacks[stage] = onInput;
                var prevProc = SetWindowLongPtrDelegate(stage, -4, VideoHostWndProcDelegate);
                if (prevProc != IntPtr.Zero) _origVideoHostProcs[stage] = prevProc;
            }
        }
        return stage;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint hWnd);

    private static nint VideoHostWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        int x = unchecked((short)((long)lParam & 0xFFFF));
        int y = unchecked((short)(((long)lParam >> 16) & 0xFFFF));
        try
        {
            if (_videoHostCallbacks.TryGetValue(hWnd, out var cb))
            {
                switch (msg)
                {
                    case 0x0020: // WM_SETCURSOR
                        if (((long)lParam & 0xFFFF) == 1 && _videoHostHideCursor.TryGetValue(hWnd, out var hide) && hide)
                        {
                            SetCursor(IntPtr.Zero);
                            return 1;
                        }
                        break;
                    case 0x0200: // WM_MOUSEMOVE
                        if (((long)wParam & 0x0001) != 0 && _videoDragTrackers.TryGetValue(hWnd, out var trkMove))
                        {
                            int dx = x - trkMove.LastX, dy = y - trkMove.LastY;
                            trkMove.LastX = x; trkMove.LastY = y;
                            if (trkMove.Dragging || Math.Abs(x - trkMove.StartX) > 5 || Math.Abs(y - trkMove.StartY) > 5)
                            {
                                trkMove.Dragging = true;
                                cb.Invoke(new VideoHostInputEvent(VideoHostInputKind.DragDelta, dx, dy, 0, false));
                                break;
                            }
                        }
                        if (_videoLastMousePos.TryGetValue(hWnd, out var prev) &&
                            Math.Abs(x - prev.X) < 2 && Math.Abs(y - prev.Y) < 2)
                            break;
                        _videoLastMousePos[hWnd] = (x, y);
                        cb.Invoke(new VideoHostInputEvent(VideoHostInputKind.Move, x, y, 0, false));
                        break;
                    case 0x0201: // WM_LBUTTONDOWN
                        {
                            var owner = GetWindow(hWnd, 4); // GW_OWNER
                            if (owner != IntPtr.Zero && GetForegroundWindow() != owner)
                                SetForegroundWindow(owner);
                        }
                        _suppressNextLeftUp.TryRemove(hWnd, out _);
                        _videoLastMousePos[hWnd] = (x, y);
                        _videoDragTrackers[hWnd] = new VideoDragTracker { StartX = x, StartY = y, LastX = x, LastY = y, Dragging = false };
                        break;
                    case 0x0202: // WM_LBUTTONUP
                        bool suppressUp = _suppressNextLeftUp.TryRemove(hWnd, out _);
                        bool wasDrag = _videoDragTrackers.TryRemove(hWnd, out var trkUp) && trkUp.Dragging;
                        if (!suppressUp && !wasDrag)
                            cb.Invoke(new VideoHostInputEvent(VideoHostInputKind.LeftClick, x, y, 0, false));
                        break;
                    case 0x0215: // WM_CAPTURECHANGED
                        _videoDragTrackers.TryRemove(hWnd, out _);
                        break;
                    case 0x0203: // WM_LBUTTONDBLCLK
                        {
                            var owner = GetWindow(hWnd, 4); // GW_OWNER
                            if (owner != IntPtr.Zero && GetForegroundWindow() != owner)
                                SetForegroundWindow(owner);
                        }
                        _videoDragTrackers.TryRemove(hWnd, out _);
                        _suppressNextLeftUp[hWnd] = true;
                        cb.Invoke(new VideoHostInputEvent(VideoHostInputKind.LeftDoubleClick, x, y, 0, false));
                        break;
                    case 0x0205: // WM_RBUTTONUP
                        cb.Invoke(new VideoHostInputEvent(VideoHostInputKind.RightClick, x, y, 0, false));
                        break;
                    case 0x0208: // WM_MBUTTONUP
                        cb.Invoke(new VideoHostInputEvent(VideoHostInputKind.MiddleClick, x, y, 0, false));
                        break;
                    case 0x020C: // WM_XBUTTONUP
                        int xBtn = (int)(((long)wParam >> 16) & 0xFFFF);
                        if (xBtn == 1)
                        {
                            cb.Invoke(new VideoHostInputEvent(VideoHostInputKind.MouseBack, x, y, 0, false));
                            return 1;
                        }
                        break;
                    case 0x0082: // WM_NCDESTROY
                        _videoHostCallbacks.TryRemove(hWnd, out _);
                        _origVideoHostProcs.TryRemove(hWnd, out _);
                        _videoHostHideCursor.TryRemove(hWnd, out _);
                        _videoDragTrackers.TryRemove(hWnd, out _);
                        _suppressNextLeftUp.TryRemove(hWnd, out _);
                        _videoLastMousePos.TryRemove(hWnd, out _);
                        return DefWindowProcW(hWnd, msg, wParam, lParam);
                    case 0x020A: // WM_MOUSEWHEEL
                        int delta = unchecked((short)(((long)wParam >> 16) & 0xFFFF));
                        bool ctrl = ((long)wParam & 0x0008) != 0; // MK_CONTROL
                        cb.Invoke(new VideoHostInputEvent(VideoHostInputKind.Wheel, x, y, delta, ctrl));
                        return 0;
                }
            }
        }
        catch (Exception ex)
        {
            Core.Diagnostics.SecureLogger.Warn("VideoHostWndProc", ex.Message);
        }
        return _origVideoHostProcs.TryGetValue(hWnd, out var orig) && orig != IntPtr.Zero
            ? CallWindowProc(orig, hWnd, msg, wParam, lParam)
            : DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    public static void MoveVideoStageToClientRect(nint stageHwnd, Window parentWindow, int clientX, int clientY, int width, int height)
    {
        if (stageHwnd == IntPtr.Zero) return;
        var (sx, sy) = ClientToScreenPx(parentWindow, clientX, clientY);
        SetWindowPos(stageHwnd, IntPtr.Zero, sx, sy, Math.Max(1, width), Math.Max(1, height), SwpNoZorder | SwpNoActivate);
    }

    public static void DestroyChildVideoHost(nint stageHwnd)
    {
        if (stageHwnd == IntPtr.Zero) return;
        // DestroyWindow dispatches WM_NCDESTROY synchronously while _origVideoHostProcs & callbacks are still intact;
        // only purge dictionaries if destruction succeeded or HWND is no longer a valid window.
        bool destroyed = DestroyWindow(stageHwnd) || !IsWindow(stageHwnd);
        if (!destroyed)
        {
            Core.Diagnostics.SecureLogger.Warn("VideoHost", "DestroyWindow failed on non-owning thread; keeping subclass entries intact.");
            return;
        }
        _videoHostCallbacks.TryRemove(stageHwnd, out _);
        _origVideoHostProcs.TryRemove(stageHwnd, out _);
        _videoHostHideCursor.TryRemove(stageHwnd, out _);
        _videoDragTrackers.TryRemove(stageHwnd, out _);
        _suppressNextLeftUp.TryRemove(stageHwnd, out _);
        _videoLastMousePos.TryRemove(stageHwnd, out _);
    }

    private static AppWindow GetAppWindow(Window window)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        return AppWindow.GetFromWindowId(windowId);
    }
}
