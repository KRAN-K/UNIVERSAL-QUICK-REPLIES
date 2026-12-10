using System;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;
using UniversalQuickReplies.Core;

namespace UniversalQuickReplies;

internal sealed class AppController
{
    public const string Version = "0.1.11";

    private readonly Application _app;
    private readonly SettingsStore _store = new(SettingsStore.DefaultPath());
    private AppSettings _settings;
    private readonly bool _readOnly;
    private readonly TargetMonitor _monitor;
    private readonly System.Collections.Generic.Dictionary<IntPtr, ToolbarWindow> _bars = new();
    private readonly QuickReplyService _service;
    private readonly System.Windows.Forms.NotifyIcon _tray;
    private ManagerWindow? _manager;
    private bool _manuallyHidden;
    private System.Windows.Forms.ToolStripMenuItem _toggleItem = null!;
    private System.Windows.Forms.ToolStripMenuItem _clickSendsItem = null!;
    private System.Windows.Forms.ToolStripMenuItem _startupItem = null!;
    private System.Windows.Forms.ToolStripMenuItem _startCollapsedItem = null!;
    private System.Windows.Forms.ToolStripMenuItem[] _dockItems = Array.Empty<System.Windows.Forms.ToolStripMenuItem>();
    private readonly DispatcherTimer _followTimer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly DispatcherTimer _composerTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly System.Collections.Generic.Dictionary<IntPtr, AutomationElement> _composerCache = new();
    private bool _polling;
    private GlobalHotkey? _hotkey;

    public AppController(Application app)
    {
        _app = app;
        var load = _store.Load();
        _settings = load.Settings; _readOnly = load.ReadOnly;
        if (load.IsNew && !_readOnly) { try { _store.Save(_settings); } catch (Exception ex) { Log.Info("Initial save failed: " + ex.Message); } }

        _monitor = new TargetMonitor(() => _settings);
        _service = new QuickReplyService(() => _settings);

        if (_settings.Behavior.StartCollapsed) _settings.Toolbar.Collapsed = true;
        if (_settings.Behavior.StartCollapsed) _settings.Toolbar.Collapsed = true;
        if (_settings.Behavior.LaunchAtStartup && !_readOnly) Startup.Set(true);
        _tray = BuildTray();
        if (_settings.Behavior.HotkeyEnabled)
        {
            _hotkey = new GlobalHotkey();
            _hotkey.Pressed += ToggleHidden;
            if (!_hotkey.Registered)
                _tray.ShowBalloonTip(6000, "Quick Replies", "Ctrl+Alt+Q is taken by another program; use the tray menu to hide/show.", System.Windows.Forms.ToolTipIcon.Info);
        }
        _monitor.Changed += Reconcile;
        _followTimer.Tick += (_, _) => FollowWindows();
        _followTimer.Start();
        _composerTimer.Tick += (_, _) => PollComposers();
        _composerTimer.Start();
        _monitor.Start();
        Log.Info($"Universal Quick Replies {Version} started. Settings: {_store.Path}");

        if (load.Warning != null)
            _tray.ShowBalloonTip(8000, "Quick Replies", load.Warning, System.Windows.Forms.ToolTipIcon.Warning);
    }

    private System.Windows.Forms.NotifyIcon BuildTray()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        _toggleItem = new System.Windows.Forms.ToolStripMenuItem("Hide toolbar (Ctrl+Alt+Q)", null, (_, _) => ToggleHidden());
        menu.Items.Add(_toggleItem);
        _clickSendsItem = new System.Windows.Forms.ToolStripMenuItem("One click inserts AND sends", null, (_, _) => ToggleClickSends())
        { Checked = _settings.Behavior.ClickSends, CheckOnClick = false };
        menu.Items.Add(_clickSendsItem);
        _dockItems = new[]
        {
            MakeDockItem("Dock above the message box", DockMode.AboveComposer),
            MakeDockItem("Dock in title bar", DockMode.TitleBar),
            MakeDockItem("Free-floating (drag anywhere)", DockMode.Free),
        };
        foreach (var di in _dockItems) menu.Items.Add(di);
        menu.Items.Add("Reset toolbar position (to active window)", null, (_, _) => ResetPosition());
        _startupItem = new System.Windows.Forms.ToolStripMenuItem("Launch at Windows startup", null, (_, _) => ToggleStartup())
        { Checked = Startup.IsEnabled() };
        menu.Items.Add(_startupItem);
        _startCollapsedItem = new System.Windows.Forms.ToolStripMenuItem("Start collapsed", null, (_, _) =>
        {
            _settings.Behavior.StartCollapsed = !_settings.Behavior.StartCollapsed;
            _startCollapsedItem.Checked = _settings.Behavior.StartCollapsed;
            SaveQuietly();
        }) { Checked = _settings.Behavior.StartCollapsed };
        menu.Items.Add(_startCollapsedItem);
        menu.Items.Add("Manage replies…", null, (_, _) => ShowManager());
        menu.Items.Add("Diagnostics (captures the active window in 5 s)", null, (_, _) => RunDiagnostics());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Open settings folder", null, (_, _) => Open(Log.Dir));
        menu.Items.Add("Open log", null, (_, _) => Open(Log.FilePath));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add($"Universal Quick Replies {Version}").Enabled = false;
        menu.Items.Add("Exit", null, (_, _) => Exit());

        var n = new System.Windows.Forms.NotifyIcon
        {
            Icon = MakeIcon(), Text = "Universal Quick Replies", Visible = true, ContextMenuStrip = menu
        };
        n.DoubleClick += (_, _) => ShowManager();
        return n;
    }

    private static System.Drawing.Icon MakeIcon()
    {
        using var bmp = new System.Drawing.Bitmap(32, 32);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(System.Drawing.Color.Transparent);
            using var b = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(61, 126, 255));
            g.FillEllipse(b, 1, 1, 30, 30);
            using var f = new System.Drawing.Font("Segoe UI", 15, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel);
            g.DrawString("Q", f, System.Drawing.Brushes.White, 8, 6);
        }
        return System.Drawing.Icon.FromHandle(bmp.GetHicon());
    }

    private static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch (Exception ex) { Log.Info("Open failed: " + ex.Message); }
    }

    private void ResetPosition()
    {
        _settings.Toolbar.RelLeft = null; _settings.Toolbar.RelFromBottom = null;
        _settings.Toolbar.PerApp.Clear();
        _settings.Toolbar.Left = null; _settings.Toolbar.Top = null;
        SaveQuietly();
        foreach (var bar in _bars.Values) bar.ResetPlacement();
        FollowWindows();
    }

    private System.Windows.Forms.ToolStripMenuItem MakeDockItem(string text, DockMode mode) =>
        new(text, null, (_, _) => SetDock(mode)) { Checked = _settings.Behavior.Dock == mode };

    private void SetDock(DockMode mode)
    {
        _settings.Behavior.Dock = mode;
        _dockItems[0].Checked = mode == DockMode.AboveComposer;
        _dockItems[1].Checked = mode == DockMode.TitleBar;
        _dockItems[2].Checked = mode == DockMode.Free;
        foreach (var bar in _bars.Values)
        {
            bar.Mode = mode;
            bar.Offset = null;
            if (_bars.Count > 0 && bar.Target != null && _settings.Toolbar.PerApp.TryGetValue(OffsetKey(bar.Target.Profile.Id), out var o))
                bar.Offset = new ToolbarOffset { RelLeft = o.RelLeft, RelFromBottom = o.RelFromBottom };
            bar.SetReplies(_settings.Replies, _settings.Toolbar.Collapsed, _settings.Behavior.ClickSends);
        }
        SaveQuietly();
        FollowWindows();
    }

    private void ToggleClickSends()
    {
        _settings.Behavior.ClickSends = !_settings.Behavior.ClickSends;
        _clickSendsItem.Checked = _settings.Behavior.ClickSends;
        RefreshBars();
        SaveQuietly();
    }

    private void ToggleStartup()
    {
        bool want = !Startup.IsEnabled();
        _settings.Behavior.LaunchAtStartup = want;
        SaveQuietly();
        if (!Startup.Set(want))
            _tray.ShowBalloonTip(5000, "Quick Replies", "Couldn't change the startup setting.", System.Windows.Forms.ToolTipIcon.Warning);
        _startupItem.Checked = Startup.IsEnabled();
    }

    private void ToggleHidden()
    {
        _manuallyHidden = !_manuallyHidden;
        _toggleItem.Text = _manuallyHidden ? "Show toolbar (Ctrl+Alt+Q)" : "Hide toolbar (Ctrl+Alt+Q)";
        Reconcile();
    }

    private void RefreshBars()
    {
        foreach (var bar in _bars.Values)
            bar.SetReplies(_settings.Replies, _settings.Toolbar.Collapsed, _settings.Behavior.ClickSends);
    }

    private string OffsetKey(string id) => _settings.Behavior.Dock switch { DockMode.TitleBar => "dock:" + id, DockMode.AboveComposer => "above:" + id, _ => id };

    private ToolbarWindow CreateBar(TargetState st)
    {
        var bar = new ToolbarWindow { Target = st, Mode = _settings.Behavior.Dock };
        bar.SetReplies(_settings.Replies, _settings.Toolbar.Collapsed, _settings.Behavior.ClickSends);
        // This exact window keeps its own offset inside the bar; a new window of a known app starts at that app's saved spot.
        if (_settings.Toolbar.PerApp.TryGetValue(OffsetKey(st.Profile.Id), out var saved))
            bar.Offset = new ToolbarOffset { RelLeft = saved.RelLeft, RelFromBottom = saved.RelFromBottom };
        else if (_settings.Behavior.Dock == DockMode.Free && _settings.Toolbar.RelLeft is double l && _settings.Toolbar.RelFromBottom is double b)
            bar.Offset = new ToolbarOffset { RelLeft = l, RelFromBottom = b };
        bar.ReplyInvoked += (reply, send) => OnReplyInvoked(bar, reply, send);
        bar.ManageRequested += ShowManager;
        bar.CollapsedChanged += c =>
        {
            _settings.Toolbar.Collapsed = c; SaveQuietly();
            foreach (var other in _bars.Values) if (other != bar) other.SetReplies(_settings.Replies, c, _settings.Behavior.ClickSends);
        };
        bar.MovedByUser += (_, _) =>
        {
            if (bar.Offset == null || bar.Target == null) return;
            _settings.Toolbar.PerApp[OffsetKey(bar.Target.Profile.Id)] = new ToolbarOffset { RelLeft = bar.Offset.RelLeft, RelFromBottom = bar.Offset.RelFromBottom };
            SaveQuietly();
        };
        return bar;
    }

    /// <summary>One toolbar per supported window; shown while a supported app is active, hidden otherwise.</summary>
    private void Reconcile()
    {
        var wins = _manuallyHidden ? new System.Collections.Generic.List<TargetState>() : _monitor.Windows.ToList();
        var keep = wins.Select(w => w.Hwnd).ToHashSet();

        foreach (var h in _bars.Keys.ToList())
        {
            if (!NativeMethods.IsWindow(h)) { _bars[h].Close(); _bars.Remove(h); }
            else if (!keep.Contains(h)) _bars[h].HideBar();
        }
        foreach (var w in wins)
        {
            if (!_bars.TryGetValue(w.Hwnd, out var bar)) { bar = CreateBar(w); _bars[w.Hwnd] = bar; }
            bar.Target = w;
            bar.Follow();
            bar.ShowNoActivate();
        }
    }

    /// <summary>Finds each visible window's message box with UI Automation (off the UI thread) so the toolbar can sit right above it.</summary>
    private void PollComposers()
    {
        if (_polling || _settings.Behavior.Dock != DockMode.AboveComposer) return;
        var work = _bars.Values.Where(b => b.IsVisible && b.Target != null).Select(b => (Bar: b, Hwnd: b.Target!.Hwnd)).ToList();
        if (work.Count == 0) return;
        _polling = true;
        Task.Run(() =>
        {
            var results = new System.Collections.Generic.List<(ToolbarWindow Bar, NativeMethods.RECT? Rect)>();
            foreach (var (bar, hwnd) in work)
            {
                NativeMethods.RECT? rect = null;
                try
                {
                    AutomationElement? el;
                    lock (_composerCache) _composerCache.TryGetValue(hwnd, out el);
                    if (el != null)
                    {
                        try
                        {
                            var br = el.Current.BoundingRectangle;
                            if (!el.Current.IsOffscreen && br.Width > 120 && br.Height > 10) rect = ToRect(br);
                            else el = null;
                        }
                        catch { el = null; }
                    }
                    if (rect == null)
                    {
                        var root = AutomationElement.FromHandle(hwnd);
                        var cond = new AndCondition(
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                            new PropertyCondition(AutomationElement.IsOffscreenProperty, false));
                        var best = root.FindAll(TreeScope.Descendants, cond).Cast<AutomationElement>()
                            .Select(e => { try { return (E: e, R: e.Current.BoundingRectangle); } catch { return (E: e, R: System.Windows.Rect.Empty); } })
                            .Where(x => !x.R.IsEmpty && x.R.Width > 120 && x.R.Height > 10)
                            .OrderByDescending(x => x.R.Bottom).Cast<(AutomationElement E, System.Windows.Rect R)?>().FirstOrDefault();
                        if (best != null) { rect = ToRect(best.Value.R); lock (_composerCache) _composerCache[hwnd] = best.Value.E; }
                        else lock (_composerCache) _composerCache.Remove(hwnd);
                    }
                }
                catch (Exception ex) { Log.Info("Composer poll failed: " + ex.Message); }
                results.Add((bar, rect));
            }
            _app.Dispatcher.BeginInvoke(() =>
            {
                foreach (var (bar, rect) in results) bar.ComposerRect = rect ?? bar.ComposerRect;
                _polling = false;
            });
        });
    }

    private static NativeMethods.RECT ToRect(System.Windows.Rect r) =>
        new() { Left = (int)r.Left, Top = (int)r.Top, Right = (int)r.Right, Bottom = (int)r.Bottom };

    private void FollowWindows()
    {
        foreach (var bar in _bars.Values) if (bar.IsVisible) { bar.Follow(); bar.KeepAbove(); }
    }

    private async void OnReplyInvoked(ToolbarWindow bar, QuickReply reply, bool send)
    {
        var target = bar.Target;
        if (target == null) return;
        bar.SetBusy(true);
        OpResult res;
        try { res = await _service.ExecuteAsync(reply, send, target); }
        catch (Exception ex) { res = new OpResult(false, "Unexpected error: " + ex.Message); }
        bar.SetBusy(false);
        bar.ShowStatus(res.Message, !res.Ok);
    }

    private void SaveQuietly()
    {
        if (_readOnly) return;
        try { _store.Save(_settings); } catch (Exception ex) { Log.Info("Save failed: " + ex.Message); }
    }

    private void ShowManager()
    {
        if (_manager != null) { _manager.Activate(); return; }
        _manager = new ManagerWindow(_settings.Replies);
        _manager.SaveRequested = replies =>
        {
            if (_readOnly)
            {
                MessageBox.Show(_manager, "The settings file was written by a newer version, so saving is disabled to protect it.",
                    "Quick Replies", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            try
            {
                _settings.Replies = replies;
                _store.Save(_settings);
                RefreshBars();
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(_manager, "Couldn't save: " + ex.Message, "Quick Replies", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        };
        _manager.Closed += (_, _) => _manager = null;
        _manager.Show();
        _manager.Activate();
    }

    private void RunDiagnostics()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _tray.ShowBalloonTip(4000, "Quick Replies diagnostics", "Click into the ChatGPT/Claude message box now. Capturing in 5 seconds…",
            System.Windows.Forms.ToolTipIcon.Info);
        t.Tick += async (_, _) =>
        {
            t.Stop();
            var fg = ForegroundInfo.Get();
            var match = fg == null ? null : TargetMatcher.Match(_settings.Targets, fg.ProcessName);
            string focus = await Task.Run(() =>
            {
                try { return ComposerLocator.Describe(AutomationElement.FocusedElement); } catch (Exception ex) { return "(error: " + ex.Message + ")"; }
            });
            var sb = new StringBuilder();
            sb.AppendLine($"Universal Quick Replies {Version} diagnostics");
            sb.AppendLine($"Foreground process: {fg?.ProcessName ?? "(unknown)"} (pid {fg?.Pid})");
            sb.AppendLine($"Window class: {fg?.ClassName}");
            sb.AppendLine($"Window title: {fg?.Title}");
            sb.AppendLine($"Matched profile: {match?.DisplayName ?? "NONE — add this process name to \"targets\" in quick-replies.json"}");
            sb.AppendLine($"Focused UI element: {focus}");
            sb.AppendLine("A usable composer is an element of type ControlType.Edit in the same app.");
            Log.Info(sb.ToString());
            try { Clipboard.SetText(sb.ToString()); } catch { }
            MessageBox.Show(sb.ToString() + "\n(Copied to the clipboard and written to the log.)", "Quick Replies diagnostics");
        };
        t.Start();
    }

    private void Exit()
    {
        _monitor.Stop(); _followTimer.Stop(); _composerTimer.Stop();
        _hotkey?.Dispose();
        _tray.Visible = false; _tray.Dispose();
        foreach (var bar in _bars.Values) bar.Close();
        _manager?.Close();
        _app.Shutdown();
    }
}
