using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows.Threading;
using UniversalQuickReplies.Core;

namespace UniversalQuickReplies;

internal sealed record TargetState(TargetProfile Profile, IntPtr Hwnd, int Pid, string ProcessName, string Title);

/// <summary>
/// Polls Windows. While a supported app is the active window, reports ALL visible windows of
/// supported apps (so each can have its own toolbar). When neither is active, reports none.
/// </summary>
internal sealed class TargetMonitor
{
    private readonly Func<AppSettings> _settings;
    private readonly DispatcherTimer _timer;
    public IReadOnlyList<TargetState> Windows { get; private set; } = Array.Empty<TargetState>();
    public bool Active { get; private set; }
    private long _lastEnumAt;
    private IntPtr _lastEnumFg;
    public event Action? Changed;
    public event Action? Ticked;

    public TargetMonitor(Func<AppSettings> settings)
    {
        _settings = settings;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => Tick();
    }

    public void Start() { _timer.Start(); Tick(); }
    public void Stop() => _timer.Stop();

    private void Tick()
    {
        try
        {
            var fg = ForegroundInfo.Get();
            bool active = Active;
            TargetState? fgTarget = null;
            if (fg == null) active = false;
            else if (fg.Pid != Environment.ProcessId) // our own windows (tray menu, manager) keep the previous state
            {
                var profile = TargetMatcher.Match(_settings().Targets, fg.ProcessName);
                active = profile != null && NativeMethods.IsWindowVisible(fg.Hwnd) && !NativeMethods.IsIconic(fg.Hwnd);
                if (active) fgTarget = new TargetState(profile!, fg.Hwnd, fg.Pid, fg.ProcessName, fg.Title);
            }

            // Full window enumeration is the expensive part: only redo it when focus moved to another window or once a second.
            long now = Environment.TickCount64;
            List<TargetState> wins;
            if (!active) { wins = new List<TargetState>(); _lastEnumFg = IntPtr.Zero; }
            else if (fgTarget != null && fgTarget.Hwnd == _lastEnumFg && now - _lastEnumAt < 1000 && Active)
                wins = Windows.ToList();
            else { wins = Enumerate(); _lastEnumAt = now; _lastEnumFg = fgTarget?.Hwnd ?? _lastEnumFg; }
            if (fgTarget != null && wins.All(w => w.Hwnd != fgTarget.Hwnd)) wins.Add(fgTarget);

            bool same = active == Active && wins.Count == Windows.Count &&
                        wins.Select(w => w.Hwnd).OrderBy(h => h.ToInt64()).SequenceEqual(Windows.Select(w => w.Hwnd).OrderBy(h => h.ToInt64()));
            Active = active; Windows = wins;
            if (!same)
            {
                Log.Info(wins.Count == 0 ? "Targets: none"
                    : "Targets: " + string.Join("; ", wins.Select(w => $"{w.Profile.DisplayName} (pid {w.Pid}, hwnd {w.Hwnd})")));
                Changed?.Invoke();
            }
            Ticked?.Invoke();
        }
        catch (Exception ex) { Log.Info("Monitor tick failed: " + ex.Message); }
    }

    private List<TargetState> Enumerate()
    {
        var list = new List<TargetState>();
        var targets = _settings().Targets;
        NativeMethods.EnumWindows((h, _) =>
        {
            if (!NativeMethods.IsWindowVisible(h) || NativeMethods.IsIconic(h)) return true;
            if ((NativeMethods.GetWindowLongPtr(h, NativeMethods.GWL_EXSTYLE).ToInt64() & NativeMethods.WS_EX_TOOLWINDOW) != 0) return true;
            if (NativeMethods.GetWindow(h, NativeMethods.GW_OWNER) != IntPtr.Zero) return true;
            if (!NativeMethods.GetWindowRect(h, out var r) || r.Right - r.Left < 300 || r.Bottom - r.Top < 250) return true;
            if (NativeMethods.IsCloaked(h)) return true;
            NativeMethods.GetWindowThreadProcessId(h, out uint pid);
            if (pid == (uint)Environment.ProcessId) return true;
            var name = ForegroundInfo.ProcessNameOf((int)pid);
            var profile = TargetMatcher.Match(targets, name);
            if (profile == null) return true;
            var t = new StringBuilder(256); NativeMethods.GetWindowText(h, t, t.Capacity);
            if (t.Length == 0) return true;
            list.Add(new TargetState(profile, h, (int)pid, name!, t.ToString()));
            return true;
        }, IntPtr.Zero);
        return list;
    }
}
