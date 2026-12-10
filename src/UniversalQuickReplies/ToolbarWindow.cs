using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using UniversalQuickReplies.Core;

namespace UniversalQuickReplies;

/// <summary>
/// Floating always-on-top toolbar. It uses WS_EX_NOACTIVATE and swallows WM_MOUSEACTIVATE so that
/// clicking it never takes keyboard focus away from the chat app.
/// </summary>
internal sealed class ToolbarWindow : Window
{
    private static readonly Brush Panel = Frozen(0xF2, 0x1E, 0x1F, 0x22);
    private static readonly Brush PanelBorder = Frozen(0xFF, 0x4A, 0x4D, 0x55);
    private static readonly Brush Chip = Frozen(0xFF, 0x34, 0x37, 0x3D);
    private static readonly Brush ChipHover = Frozen(0xFF, 0x4B, 0x50, 0x5A);
    private static readonly Brush Accent = Frozen(0xFF, 0x3D, 0x7E, 0xFF);
    private static readonly Brush AccentHover = Frozen(0xFF, 0x62, 0x9A, 0xFF);
    private static readonly Brush TextBrush = Frozen(0xFF, 0xF2, 0xF3, 0xF5);
    private static readonly Brush Dim = Frozen(0xFF, 0x9A, 0x9E, 0xA8);
    private static readonly Brush Ok = Frozen(0xFF, 0x7B, 0xD8, 0x8F);
    private static readonly Brush Err = Frozen(0xFF, 0xFF, 0x8A, 0x80);

    private readonly Border _frame = new();
    private readonly TextBlock _status = new();
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private bool _busy;
    private bool _collapsed;
    private bool _clickSends = true;
    private IReadOnlyList<QuickReply> _replies = Array.Empty<QuickReply>();

    public event Action<QuickReply, bool>? ReplyInvoked;
    public event Action? ManageRequested;
    public event Action<bool>? CollapsedChanged;
    public event Action<double, double>? MovedByUser;

    public bool Collapsed => _collapsed;

    /// <summary>The app window this toolbar belongs to.</summary>
    public TargetState? Target { get; set; }
    /// <summary>Where this toolbar sits relative to its app window (null = use the default spot).</summary>
    public ToolbarOffset? Offset { get; set; }
    private NativeMethods.RECT _lastRect;
    private bool _placedOnce;
    private bool _dragging;

    /// <summary>True = sit in the title-bar strip of the app window (covers no chat content).</summary>
    public DockMode Mode { get; set; } = DockMode.AboveComposer;
    public bool Docked => Mode != DockMode.Free;
    /// <summary>Message-box rectangle in screen pixels (from UI Automation), or null if not known yet.</summary>
    public NativeMethods.RECT? ComposerRect { get; set; }
    private NativeMethods.RECT? _lastComposer;

    public void ResetPlacement() { Offset = null; _placedOnce = false; }
    public void ForceReplace() { _placedOnce = false; }

    /// <summary>Keeps the toolbar attached to its window: re-positions when the window moves or resizes.</summary>
    public void Follow()
    {
        if (_dragging || Target == null) return;
        if (!NativeMethods.GetWindowRect(Target.Hwnd, out var rc)) return;
        var comp = ComposerRect;
        bool compChanged = Mode == DockMode.AboveComposer &&
            (comp.HasValue != _lastComposer.HasValue ||
             (comp.HasValue && (comp.Value.Top != _lastComposer!.Value.Top || comp.Value.Left != _lastComposer.Value.Left || comp.Value.Right != _lastComposer.Value.Right)));
        bool changed = compChanged || !_placedOnce || rc.Left != _lastRect.Left || rc.Top != _lastRect.Top ||
                       rc.Right != _lastRect.Right || rc.Bottom != _lastRect.Bottom;
        if (!changed) return;
        _lastRect = rc; _lastComposer = comp;
        if (Docked)
        {
            PlaceDocked(Target.Hwnd, Offset?.RelLeft);
            _placedOnce = true;
            return;
        }
        if (!(Offset != null && PlaceRelative(Target.Hwnd, Offset.RelLeft, Offset.RelFromBottom)))
        {
            PlaceNear(Target.Hwnd);
            if (OffsetIn(Target.Hwnd) is { } o) Offset = new ToolbarOffset { RelLeft = o.RelLeft, RelFromBottom = o.RelFromBottom };
        }
        _placedOnce = true;
    }

    private static Brush Frozen(byte a, byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromArgb(a, r, g, b)); br.Freeze(); return br;
    }

    public ToolbarWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = false; // z-order is managed per app window (KeepAbove), so other windows can cover the bar
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Focusable = false;
        Title = "Universal Quick Replies";

        _frame.CornerRadius = new CornerRadius(12);
        _frame.Background = Panel;
        _frame.BorderBrush = PanelBorder;
        _frame.BorderThickness = new Thickness(1);
        _frame.Margin = new Thickness(0);
        Content = _frame;

        _status.FontSize = 11.5; _status.Margin = new Thickness(10, 0, 10, 6);
        _status.TextWrapping = TextWrapping.Wrap; _status.MaxWidth = 520;
        _statusTimer.Tick += (_, _) => { _statusTimer.Stop(); _status.Text = ""; _status.Visibility = Visibility.Collapsed; _placedOnce = false; };

        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            NativeMethods.MakeNoActivate(h);
            HwndSource.FromHwnd(h)?.AddHook(WndProc);
        };
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(NativeMethods.MA_NOACTIVATE);
        }
        return IntPtr.Zero;
    }

    public void SetReplies(IReadOnlyList<QuickReply> replies, bool collapsed, bool clickSends)
    {
        _replies = replies; _collapsed = collapsed; _clickSends = clickSends; Rebuild();
    }

    public void SetBusy(bool busy) { _busy = busy; Opacity = busy ? 0.65 : 1.0; }

    public void ShowStatus(string message, bool isError)
    {
        _status.Text = message;
        _status.Foreground = isError ? Err : Ok;
        _status.Visibility = Visibility.Visible;
        _statusTimer.Interval = TimeSpan.FromSeconds(isError ? 14 : 5);
        _statusTimer.Stop(); _statusTimer.Start();
        _placedOnce = false;
    }

    /// <summary>Shows without activating, and re-asserts topmost.</summary>
    public void ShowNoActivate()
    {
        if (!IsVisible) Show();
        KeepAbove();
    }

    public void KeepAbove()
    {
        if (Target != null) NativeMethods.KeepDirectlyAbove(new WindowInteropHelper(this).Handle, Target.Hwnd);
    }

    public void HideBar() { if (IsVisible) Hide(); }

    public bool PlaceFromSettings(ToolbarState t)
    {
        if (t.Left is double l && t.Top is double tp)
        {
            var r = new Rect(l, tp, 60, 30);
            if (r.IntersectsWith(new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                    SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight)))
            { Left = l; Top = tp; return true; }
        }
        return false;
    }

    /// <summary>Default position: bottom-centre of the target window, above where the composer usually is.</summary>
    public void PlaceNear(IntPtr targetHwnd)
    {
        if (!NativeMethods.GetWindowRect(targetHwnd, out var rc)) return;
        Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var dpi = VisualTreeHelper.GetDpi(this);
        double sx = dpi.DpiScaleX, sy = dpi.DpiScaleY;
        double w = rc.Right / sx - rc.Left / sx;
        Left = rc.Left / sx + Math.Max(0, (w - DesiredSize.Width) / 2);
        Top = Math.Max(0, rc.Bottom / sy - DesiredSize.Height - 170);
    }

    /// <summary>Docks into the app's title-bar strip: top edge of the visible window, horizontally centred unless the user slid it.</summary>
    public void PlaceDocked(IntPtr hwnd, double? relLeft)
    {
        var r = TargetRectDip(hwnd, visibleFrame: true);
        if (r == null) return;
        Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double w = DesiredSize.Width, h = DesiredSize.Height;
        var dpi = VisualTreeHelper.GetDpi(this);
        double sx = dpi.DpiScaleX, sy = dpi.DpiScaleY;

        double areaLeft = r.Value.Left, areaWidth = r.Value.Width;
        double top = r.Value.Top + 2;
        if (Mode == DockMode.AboveComposer)
        {
            if (ComposerRect is { } c)
            {
                // Centre over the message box and sit right on top of it (the gap between chat and box).
                areaLeft = c.Left / sx; areaWidth = (c.Right - c.Left) / sx;
                top = c.Top / sy - h - 4;
            }
            else top = Math.Max(r.Value.Top, r.Value.Bottom - h - 150); // composer not found yet: old default spot
        }
        double maxLeft = Math.Max(0, areaWidth - w);
        double rl = relLeft ?? maxLeft / 2;
        // A remembered offset is measured from the window's left edge; convert for the composer case.
        double left = relLeft is double rel ? r.Value.Left + rel : areaLeft + rl;
        left = Math.Max(r.Value.Left, Math.Min(r.Value.Right - w, left));
        Left = left;
        Top = Math.Max(r.Value.Top, top);
    }

    /// <summary>Window rectangle in this window's DIP coordinates.</summary>
    public Rect? TargetRectDip(IntPtr hwnd, bool visibleFrame = false)
    {
        NativeMethods.RECT rc;
        if (visibleFrame ? !NativeMethods.GetVisibleRect(hwnd, out rc) : !NativeMethods.GetWindowRect(hwnd, out rc)) return null;
        var dpi = VisualTreeHelper.GetDpi(this);
        return new Rect(rc.Left / dpi.DpiScaleX, rc.Top / dpi.DpiScaleY,
            (rc.Right - rc.Left) / dpi.DpiScaleX, (rc.Bottom - rc.Top) / dpi.DpiScaleY);
    }

    /// <summary>Places the toolbar at a remembered offset inside the given app window. False if that would be off-screen.</summary>
    public bool PlaceRelative(IntPtr hwnd, double relLeft, double relFromBottom)
    {
        var r = TargetRectDip(hwnd);
        if (r == null) return false;
        double l = r.Value.Left + relLeft, t = r.Value.Bottom - relFromBottom;
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (!new Rect(l, t, 60, 30).IntersectsWith(screen)) return false;
        Left = l; Top = t;
        return true;
    }

    /// <summary>Offset of the toolbar from the given window (for remembering where the user put it).</summary>
    public (double RelLeft, double RelFromBottom)? OffsetIn(IntPtr hwnd)
    {
        var r = TargetRectDip(hwnd);
        return r == null ? null : (Left - r.Value.Left, r.Value.Bottom - Top);
    }

    // ---------- UI construction ----------

    private void Rebuild()
    {
        if (_status.Parent is Panel oldParent) oldParent.Children.Remove(_status); // re-parenting guard
        var root = new StackPanel { Orientation = Orientation.Vertical };
        _frame.Child = root;
        _placedOnce = false; // size changed: let Follow() re-place (re-centres when docked)

        if (_collapsed)
        {
            _frame.CornerRadius = new CornerRadius(18);
            var dot = MakeChip("💬", null, 18, new Thickness(9, 5, 9, 5), Accent, AccentHover);
            dot.ToolTip = "Quick Replies (click to expand, drag to move)";
            WireDragAndClick(dot, () => SetCollapsed(false));
            root.Children.Add(dot);
            return;
        }

        _frame.CornerRadius = new CornerRadius(Docked ? 8 : 12);
        Panel row = Docked
            ? new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(3, 2, 3, 2) }
            : new WrapPanel { Orientation = Orientation.Horizontal, MaxWidth = 700, Margin = new Thickness(6, 6, 6, 6) };

        var grip = MakeChip("⋮⋮", null, 13, new Thickness(4, 4, 4, 4), Brushes.Transparent, ChipHover);
        grip.ToolTip = "Drag to move";
        grip.Cursor = Cursors.SizeAll;
        grip.MouseLeftButtonDown += (_, e) => { DragAndReport(); e.Handled = true; };
        row.Children.Add(grip);

        foreach (var r in _replies)
        {
            if (!r.Enabled) continue;
            row.Children.Add(MakePair(r));
        }

        var gear = MakeChip("⚙", () => ManageRequested?.Invoke(), 14, new Thickness(7, 4, 7, 4), Chip, ChipHover);
        gear.ToolTip = "Manage replies";
        gear.Margin = new Thickness(4, 2, 2, 2);
        row.Children.Add(gear);

        var min = MakeChip("–", () => SetCollapsed(true), 14, new Thickness(8, 4, 8, 4), Chip, ChipHover);
        min.ToolTip = "Collapse";
        min.Margin = new Thickness(2);
        row.Children.Add(min);

        root.Children.Add(row);
        root.Children.Add(_status);
        if (string.IsNullOrEmpty(_status.Text)) _status.Visibility = Visibility.Collapsed;
    }

    private FrameworkElement MakePair(QuickReply r)
    {
        var pair = new Border
        {
            CornerRadius = new CornerRadius(8), Background = Chip, Margin = new Thickness(3, 2, 3, 2),
            Child = null
        };
        var sp = new StackPanel { Orientation = Orientation.Horizontal };

        string label = string.IsNullOrWhiteSpace(r.Icon) ? r.Label : r.Icon + "  " + r.Label;
        if (_clickSends)
        {
            var one = MakeChip(label, () => Invoke(r, true), 13, new Thickness(12, 5, 12, 5), Brushes.Transparent, AccentHover);
            one.ToolTip = "Insert and SEND: " + Preview(r.Text);
            one.CornerRadius = new CornerRadius(8);
            pair.Child = one;
            return pair;
        }
        var main = MakeChip(label, () => Invoke(r, false), 13, new Thickness(10, 5, 8, 5), Brushes.Transparent, ChipHover);
        main.ToolTip = "Insert (don't send): " + Preview(r.Text);
        main.CornerRadius = new CornerRadius(8, 0, 0, 8);

        var send = MakeChip("➤", () => Invoke(r, true), 13, new Thickness(8, 5, 9, 5), Accent, AccentHover);
        send.ToolTip = "Insert and SEND: " + Preview(r.Text);
        send.CornerRadius = new CornerRadius(0, 8, 8, 0);

        sp.Children.Add(main); sp.Children.Add(send);
        pair.Child = sp;
        return pair;
    }

    private static string Preview(string s) => s.Length > 120 ? s[..120] + "…" : s;

    private void Invoke(QuickReply r, bool send)
    {
        if (_busy) return;
        ReplyInvoked?.Invoke(r, send);
    }

    private void SetCollapsed(bool c)
    {
        _collapsed = c; Rebuild(); CollapsedChanged?.Invoke(c);
    }

    private void DragAndReport()
    {
        _dragging = true;
        try { DragMove(); } catch { _dragging = false; return; }
        _dragging = false;
        if (Docked && Target != null && TargetRectDip(Target.Hwnd, true) is { } vr)
        {
            Offset = new ToolbarOffset { RelLeft = Math.Max(0, Left - vr.Left), RelFromBottom = 0 };
            PlaceDocked(Target.Hwnd, Offset.RelLeft);
            if (NativeMethods.GetWindowRect(Target.Hwnd, out var rc0)) _lastRect = rc0;
            _placedOnce = true;
            MovedByUser?.Invoke(Left, Top);
            return;
        }
        if (Target != null && OffsetIn(Target.Hwnd) is { } o)
        {
            Offset = new ToolbarOffset { RelLeft = o.RelLeft, RelFromBottom = o.RelFromBottom };
            if (NativeMethods.GetWindowRect(Target.Hwnd, out var rc)) _lastRect = rc;
            _placedOnce = true;
        }
        MovedByUser?.Invoke(Left, Top);
    }

    private void WireDragAndClick(Border b, Action click)
    {
        b.MouseLeftButtonDown += (_, e) =>
        {
            double l = Left, t = Top;
            DragAndReport();
            if (Math.Abs(Left - l) < 3 && Math.Abs(Top - t) < 3) click();
            e.Handled = true;
        };
    }

    private Border MakeChip(string text, Action? onClick, double size, Thickness pad, Brush bg, Brush hover)
    {
        var tb = new TextBlock
        {
            Text = text, Foreground = TextBrush, FontSize = size,
            FontFamily = new FontFamily("Segoe UI, Segoe UI Emoji"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var b = new Border { Child = tb, Padding = pad, Background = bg, CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand };
        b.MouseEnter += (_, _) => { if (!_busy) b.Background = hover; };
        b.MouseLeave += (_, _) => b.Background = bg;
        if (onClick != null)
        {
            b.MouseLeftButtonDown += (_, e) => { b.CaptureMouse(); e.Handled = true; };
            b.MouseLeftButtonUp += (_, e) =>
            {
                if (b.IsMouseCaptured) b.ReleaseMouseCapture();
                if (b.IsMouseOver) onClick();
                e.Handled = true;
            };
        }
        return b;
    }
}
