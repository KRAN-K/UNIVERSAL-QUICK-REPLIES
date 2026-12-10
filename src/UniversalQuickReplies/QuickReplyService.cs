using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UniversalQuickReplies.Core;

namespace UniversalQuickReplies;

internal sealed record OpResult(bool Ok, string Message);

/// <summary>
/// Inserts (and optionally sends) a reply into the active, verified ChatGPT/Claude composer.
/// Every step re-checks the target; if anything is uncertain it stops without pressing Enter.
/// Call from the UI thread.
/// </summary>
internal sealed class QuickReplyService
{
    private readonly Func<AppSettings> _settings;
    private int _busy;

    public QuickReplyService(Func<AppSettings> settings) => _settings = settings;

    public async Task<OpResult> ExecuteAsync(QuickReply reply, bool send, TargetState target)
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1)
            return Fail("Still working on the previous action.");
        try
        {
            var r = await RunAsync(reply, send, target);
            Log.Info($"{(send ? "SEND" : "INSERT")} '{reply.Label}': {(r.Ok ? "OK" : "FAIL")} - {r.Message}");
            return r;
        }
        catch (Exception ex)
        {
            Log.Info($"{(send ? "SEND" : "INSERT")} '{reply.Label}' crashed: {ex}");
            return Fail("Unexpected error: " + ex.Message + " (nothing was sent)");
        }
        finally { Volatile.Write(ref _busy, 0); }
    }

    private static OpResult Fail(string m) => new(false, m);

    private static bool IsForeground(TargetState st)
    {
        var fg = ForegroundInfo.Get();
        return fg != null && fg.Hwnd == st.Hwnd && fg.Pid == st.Pid;
    }

    private static bool Contains(string haystack, string needle) =>
        haystack.Replace("\r\n", "\n").Replace(' ', ' ').Contains(needle.Replace("\r\n", "\n"), StringComparison.Ordinal);

    private static async Task<bool> BringToFront(TargetState st)
    {
        if (!NativeMethods.IsWindow(st.Hwnd) || NativeMethods.IsIconic(st.Hwnd)) return false;
        NativeMethods.ForceForeground(st.Hwnd);
        for (int i = 0; i < 12; i++)
        {
            await Task.Delay(50);
            if (IsForeground(st)) { await Task.Delay(200); return IsForeground(st); }
        }
        return false;
    }

    private async Task<OpResult> RunAsync(QuickReply reply, bool send, TargetState st)
    {
        var text = reply.Text ?? "";
        if (string.IsNullOrWhiteSpace(text)) return Fail("This reply has no message text.");
        var name = st.Profile.DisplayName;
        var opts = _settings().Behavior;

        if (!IsForeground(st) && !await BringToFront(st))
            return Fail($"Couldn't switch to {name}. Click on {name}, then try again.");

        var comp = await Task.Run(() => ComposerLocator.Find(st, opts.AutoFocusComposer));
        if (comp == null)
            return Fail($"Couldn't find the message box in {name}. Click inside it and try again. " +
                        "(If this keeps happening, see Diagnostics in the tray menu.)");

        string? before = await Task.Run(comp.ReadText);
        Log.Info($"  composer found (fallbackFocused={comp.FallbackFocused}); text before: {(before == null ? "UNREADABLE" : before.Length + " chars")}");
        // The user already clicked the main button: the box holds exactly this reply, so just send it (no second paste).
        bool alreadyThere = send && before != null && before.Trim() == text.Trim();
        if (send && !alreadyThere && !opts.AllowSendWithExistingDraft && before != null && before.Trim().Length > 0)
            return Fail("The message box already contains different text, so Send was blocked. Clear it or use the main button to insert instead.");

        string? after = before;
        bool verified = alreadyThere;

        // ---- INSERT (clipboard paste) ----
        if (!alreadyThere)
        {
        var clip = ClipboardGuard.Begin(text);
        if (!clip.Ok) return Fail("Couldn't access the clipboard. Nothing was inserted.");
        after = null;
        try
        {
            if (!IsForeground(st)) return Fail($"{name} lost focus before pasting. Nothing was inserted.");
            if (!Keyboard.CtrlV()) return Fail("Windows refused the paste keystroke (is the target running as administrator?).");

            await Task.Delay(120);
            for (int i = 0; i < 8; i++)
            {
                after = await Task.Run(comp.ReadText);
                if (after != null && Contains(after, text) && after != before) { verified = true; break; }
                if (after == null) break; // unreadable editor: can't verify, don't wait
                await Task.Delay(100);
            }
            await Task.Delay(opts.ClipboardRestoreDelayMs);
        }
        finally { clip.Restore(); }
        }

        if (!send)
        {
            if (verified) return new(true, "Inserted.");
            if (after == null) return new(true, "Inserted (couldn't confirm — check the message box).");
            return Fail("The text did not appear in the message box.");
        }

        Log.Info($"  after paste: {(after == null ? "UNREADABLE" : after.Length + " chars")}; verified={verified}; alreadyThere={alreadyThere}");
        // ---- SEND: all checks must pass before Enter ----
        if (after != null && !verified)
            return Fail("The text did not appear in the message box, so nothing was sent.");
        if (after == null && (comp.FallbackFocused || opts.RequireTextVerificationForSend))
            return Fail("Inserted, but I couldn't confirm the text landed in the message box, so it was NOT sent. Press Enter yourself.");
        bool fgOk = IsForeground(st), focusOk = comp.StillFocused();
        Log.Info($"  pre-Enter checks: foreground={fgOk}, composerStillFocused={focusOk}");
        if (!fgOk || !focusOk)
            return Fail($"Focus changed before sending (foreground={fgOk}, composer focused={focusOk}). The text was inserted but NOT sent.");

        if (!Keyboard.Enter()) return Fail("Windows refused the Enter keystroke. The text was inserted but NOT sent.");

        await Task.Delay(300);
        for (int i = 0; i < 10; i++)
        {
            var now = await Task.Run(comp.ReadText);
            if (now == null) break;
            if (!Contains(now, text)) return new(true, "Sent.");
            await Task.Delay(150);
        }
        var final = await Task.Run(comp.ReadText);
        if (final != null && Contains(final, text))
            return Fail($"Enter was pressed, but the message is still in the box. It may not have sent.");
        return new(true, "Sent (couldn't confirm — check the chat).");
    }
}
