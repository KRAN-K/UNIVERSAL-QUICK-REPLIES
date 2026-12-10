using System;
using System.Windows.Interop;
using Microsoft.Win32;

namespace UniversalQuickReplies;

/// <summary>Global hotkey (Ctrl+Alt+Q) via a hidden message-only window.</summary>
internal sealed class GlobalHotkey : IDisposable
{
    private const int Id = 0x5152;
    private readonly HwndSource _src;
    public bool Registered { get; }
    public event Action? Pressed;

    public GlobalHotkey()
    {
        var p = new HwndSourceParameters("UQRHotkeyWindow") { ParentWindow = new IntPtr(-3), Width = 0, Height = 0 }; // HWND_MESSAGE
        _src = new HwndSource(p);
        _src.AddHook(Hook);
        Registered = NativeMethods.RegisterHotKey(_src.Handle, Id,
            NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, 0x51 /* Q */);
        if (!Registered) Log.Info("Could not register Ctrl+Alt+Q (already in use?).");
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && w.ToInt32() == Id) { handled = true; Pressed?.Invoke(); }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (Registered) NativeMethods.UnregisterHotKey(_src.Handle, Id);
        _src.Dispose();
    }
}

/// <summary>Per-user "launch at Windows startup" (HKCU Run key; no admin rights needed).</summary>
internal static class Startup
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "UniversalQuickReplies";

    public static bool IsEnabled()
    {
        try { using var k = Registry.CurrentUser.OpenSubKey(KeyPath); return k?.GetValue(ValueName) != null; }
        catch { return false; }
    }

    public static bool Set(bool enabled)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(KeyPath);
            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return false;
                k.SetValue(ValueName, "\"" + exe + "\"");
            }
            else k.DeleteValue(ValueName, false);
            return true;
        }
        catch (Exception ex) { Log.Info("Startup toggle failed: " + ex.Message); return false; }
    }
}
