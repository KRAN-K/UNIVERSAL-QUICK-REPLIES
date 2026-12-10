using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace UniversalQuickReplies;

internal static class NativeMethods
{
    public const int GWL_EXSTYLE = -20;
    public const long WS_EX_NOACTIVATE = 0x08000000L;
    public const long WS_EX_TOOLWINDOW = 0x00000080L;
    public const int WM_MOUSEACTIVATE = 0x0021;
    public const int MA_NOACTIVATE = 3;
    public const uint GA_ROOT = 2;
    public const uint INPUT_KEYBOARD = 1;
    public const uint KEYEVENTF_KEYUP = 0x0002;
    public const ushort VK_CONTROL = 0x11, VK_RETURN = 0x0D, VK_V = 0x56;
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10;

    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr h, int index, IntPtr value);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    public delegate bool EnumWindowsProc(IntPtr h, IntPtr lParam);
    public const uint GW_OWNER = 4;
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int val, int size);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT val, int size);

    /// <summary>Visible window bounds (excludes the invisible resize border Windows adds).</summary>
    public static bool GetVisibleRect(IntPtr h, out RECT r)
    {
        if (DwmGetWindowAttribute(h, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out r, Marshal.SizeOf<RECT>()) == 0) return true;
        return GetWindowRect(h, out r);
    }

    /// <summary>True for windows hidden by Windows itself (e.g. on another virtual desktop).</summary>
    public static bool IsCloaked(IntPtr h) =>
        DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out int c, sizeof(int)) == 0 && c != 0;

    /// <summary>Brings a window to the foreground (the user just clicked our toolbar, so Windows normally allows it).</summary>
    public static bool ForceForeground(IntPtr h)
    {
        if (!IsWindow(h) || IsIconic(h)) return false;
        uint fgThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        uint me = GetCurrentThreadId();
        bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
        try { return SetForegroundWindow(h); }
        finally { if (attached) AttachThreadInput(me, fgThread, false); }
    }

    [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
    public const int WM_HOTKEY = 0x0312;
    public const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_NOREPEAT = 0x4000;
    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)] public struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint type; public InputUnion U; }

    /// <summary>Makes a WPF window click-through for focus: it never becomes the foreground window.</summary>
    public static void MakeNoActivate(IntPtr hwnd)
    {
        long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        ex |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
    }

    public const uint GW_HWNDNEXT = 2, GW_HWNDPREV = 3;
    public static readonly IntPtr HWND_TOP = IntPtr.Zero;
    public const long WS_EX_TOPMOST = 0x8;

    /// <summary>Keeps the bar directly above its own app window in the z-order, so any window in front of the app also covers the bar.</summary>
    public static void KeepDirectlyAbove(IntPtr bar, IntPtr target)
    {
        if (!IsWindow(target)) return;
        if (GetWindow(bar, GW_HWNDNEXT) == target) return;
        var prev = GetWindow(target, GW_HWNDPREV);
        bool prevTopmost = prev != IntPtr.Zero && (GetWindowLongPtr(prev, GWL_EXSTYLE).ToInt64() & WS_EX_TOPMOST) != 0;
        SetWindowPos(bar, prev == IntPtr.Zero || prevTopmost || prev == bar ? HWND_TOP : prev, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public static void BringToTopNoActivate(IntPtr hwnd) =>
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
}

internal sealed record ForegroundInfo(IntPtr Hwnd, int Pid, string ProcessName, string Title, string ClassName)
{
    private static readonly Dictionary<int, (string Name, DateTime At)> NameCache = new();

    public static string? ProcessNameOf(int pid)
    {
        lock (NameCache)
        {
            if (NameCache.TryGetValue(pid, out var e) && (DateTime.UtcNow - e.At).TotalSeconds < 60) return e.Name;
            try
            {
                using var p = Process.GetProcessById(pid);
                NameCache[pid] = (p.ProcessName, DateTime.UtcNow);
                return p.ProcessName;
            }
            catch { NameCache.Remove(pid); return null; }
        }
    }

    public static ForegroundInfo? Get()
    {
        var h = NativeMethods.GetForegroundWindow();
        if (h == IntPtr.Zero) return null;
        var root = NativeMethods.GetAncestor(h, NativeMethods.GA_ROOT);
        if (root == IntPtr.Zero) root = h;
        NativeMethods.GetWindowThreadProcessId(root, out uint pid);
        var name = ProcessNameOf((int)pid);
        if (name == null) return null;
        var t = new StringBuilder(256); NativeMethods.GetWindowText(root, t, t.Capacity);
        var c = new StringBuilder(128); NativeMethods.GetClassName(root, c, c.Capacity);
        return new ForegroundInfo(root, (int)pid, name, t.ToString(), c.ToString());
    }
}

internal static class Keyboard
{
    private static NativeMethods.INPUT Key(ushort vk, bool up) => new()
    {
        type = NativeMethods.INPUT_KEYBOARD,
        U = new NativeMethods.InputUnion
        {
            ki = new NativeMethods.KEYBDINPUT { wVk = vk, dwFlags = up ? NativeMethods.KEYEVENTF_KEYUP : 0 }
        }
    };

    private static bool Send(params NativeMethods.INPUT[] inputs) =>
        NativeMethods.SendInput((uint)inputs.Length, inputs, System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.INPUT>()) == inputs.Length;

    public static bool CtrlV() => Send(
        Key(NativeMethods.VK_CONTROL, false), Key(NativeMethods.VK_V, false),
        Key(NativeMethods.VK_V, true), Key(NativeMethods.VK_CONTROL, true));

    public static bool Enter() => Send(Key(NativeMethods.VK_RETURN, false), Key(NativeMethods.VK_RETURN, true));
}
