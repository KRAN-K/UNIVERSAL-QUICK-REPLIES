using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

namespace UniversalQuickReplies;

/// <summary>
/// Puts text on the clipboard for a paste and restores whatever was there before.
/// Must be used on the UI (STA) thread.
/// </summary>
internal sealed class ClipboardGuard
{
    private readonly List<(string Format, object Data)> _saved = new();
    private readonly string _ourText;
    private bool _captureIncomplete;
    private bool _restored;

    public bool Ok { get; private set; }
    public bool CaptureIncomplete => _captureIncomplete;

    private ClipboardGuard(string text) => _ourText = text;

    public static ClipboardGuard Begin(string text)
    {
        var g = new ClipboardGuard(text);
        try
        {
            g.Capture();
            var obj = new DataObject();
            obj.SetText(text, TextDataFormat.UnicodeText);
            // Ask Windows clipboard history / cloud sync not to record this temporary value.
            obj.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]));
            obj.SetData("CanIncludeInClipboardHistory", new MemoryStream(new byte[4]));
            obj.SetData("CanUploadToCloudClipboard", new MemoryStream(new byte[4]));
            Retry(() => { Clipboard.SetDataObject(obj, true); return true; });
            g.Ok = true;
        }
        catch (Exception ex) { Log.Info("Clipboard begin failed: " + ex.Message); }
        return g;
    }

    private void Capture()
    {
        var data = Retry(() => Clipboard.GetDataObject());
        if (data == null) return;
        foreach (var f in data.GetFormats(false))
        {
            try
            {
                var o = data.GetData(f, false);
                if (o == null) { _captureIncomplete = true; continue; }
                if (o is MemoryStream ms) o = ms.ToArray(); // streams are consumed once; keep bytes
                _saved.Add((f, o));
            }
            catch { _captureIncomplete = true; }
        }
    }

    /// <summary>Restores the previous clipboard unless the user copied something else in the meantime.</summary>
    public void Restore()
    {
        if (_restored || !Ok) return;
        _restored = true;
        try
        {
            string? current = null;
            try { current = Retry(() => Clipboard.ContainsText() ? Clipboard.GetText() : null); } catch { }
            if (current != _ourText) { Log.Info("Clipboard changed by someone else; not restoring."); return; }

            if (_saved.Count == 0) { Retry(() => { Clipboard.Clear(); return true; }); return; }
            var obj = new DataObject();
            foreach (var (fmt, data) in _saved)
            {
                try { obj.SetData(fmt, data is byte[] b ? new MemoryStream(b) : data); } catch { }
            }
            Retry(() => { Clipboard.SetDataObject(obj, true); return true; });
            if (_captureIncomplete) Log.Info("Clipboard restored, but some formats could not be captured.");
        }
        catch (Exception ex) { Log.Info("Clipboard restore failed: " + ex.Message); }
    }

    private static T Retry<T>(Func<T> f)
    {
        for (int i = 0; ; i++)
        {
            try { return f(); }
            catch (Exception ex) when (i < 10 && (ex is COMException || ex is ExternalException))
            { Thread.Sleep(30); }
        }
    }
}
