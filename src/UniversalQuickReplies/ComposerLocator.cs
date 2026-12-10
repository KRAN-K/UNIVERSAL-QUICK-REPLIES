using System;
using System.Linq;
using System.Threading;
using System.Windows.Automation;
using UniversalQuickReplies.Core;

namespace UniversalQuickReplies;

/// <summary>A verified reference to the chat composer (a UI Automation Edit control).</summary>
internal sealed class ComposerRef
{
    public AutomationElement Element { get; }
    public bool FallbackFocused { get; }
    private readonly int[] _runtimeId;

    public ComposerRef(AutomationElement e, bool fallback)
    {
        Element = e; FallbackFocused = fallback;
        _runtimeId = e.GetRuntimeId();
    }

    /// <summary>Returns null if the text can't be read (not an error: many web editors hide it).</summary>
    public string? ReadText()
    {
        try
        {
            if (Element.TryGetCurrentPattern(ValuePattern.Pattern, out var v))
                return ((ValuePattern)v).Current.Value ?? "";
            if (Element.TryGetCurrentPattern(TextPattern.Pattern, out var t))
                return ((TextPattern)t).DocumentRange.GetText(200_000) ?? "";
        }
        catch { }
        return null;
    }

    public bool StillFocused()
    {
        try
        {
            var f = AutomationElement.FocusedElement;
            return f != null && f.GetRuntimeId().SequenceEqual(_runtimeId);
        }
        catch { return false; }
    }
}

internal static class ComposerLocator
{
    public static ComposerRef? Find(TargetState st, bool autoFocus)
    {
        AutomationElement? focused = null;
        try { focused = AutomationElement.FocusedElement; } catch { }
        if (focused != null && IsComposer(focused, st)) return new ComposerRef(focused, false);
        if (!autoFocus) return null;

        // Fallback: focus the lowest enabled edit box in the target window (the composer sits at the bottom).
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                var root = AutomationElement.FromHandle(st.Hwnd);
                var cond = new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                    new PropertyCondition(AutomationElement.IsEnabledProperty, true),
                    new PropertyCondition(AutomationElement.IsKeyboardFocusableProperty, true),
                    new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
                    new PropertyCondition(AutomationElement.IsPasswordProperty, false));
                var best = root.FindAll(TreeScope.Descendants, cond)
                    .Cast<AutomationElement>()
                    .Where(e => { try { var r = e.Current.BoundingRectangle; return r.Width > 120 && r.Height > 10; } catch { return false; } })
                    .OrderByDescending(e => e.Current.BoundingRectangle.Bottom)
                    .FirstOrDefault();
                if (best != null)
                {
                    best.SetFocus();
                    Thread.Sleep(120);
                    var now = AutomationElement.FocusedElement;
                    if (now != null && now.GetRuntimeId().SequenceEqual(best.GetRuntimeId()) && IsComposer(now, st))
                        return new ComposerRef(now, true);
                }
            }
            catch (Exception ex) { Log.Info("Composer search failed: " + ex.Message); }
            Thread.Sleep(200); // Chromium builds its accessibility tree lazily on first UIA contact.
        }
        return null;
    }

    private static bool IsComposer(AutomationElement e, TargetState st)
    {
        try
        {
            var c = e.Current;
            if (c.ControlType != ControlType.Edit || c.IsPassword || !c.IsEnabled) return false;
            var name = ForegroundInfo.ProcessNameOf(c.ProcessId);
            return name != null && st.Profile.ProcessNames.Any(p =>
                string.Equals(TargetMatcher.Strip(p), name, StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }
    }

    public static string Describe(AutomationElement? e)
    {
        if (e == null) return "(none)";
        try
        {
            var c = e.Current;
            return $"type={c.ControlType.ProgrammaticName}, name='{c.Name}', class='{c.ClassName}', pid={c.ProcessId}, " +
                   $"focusable={c.IsKeyboardFocusable}, hasValuePattern={e.TryGetCurrentPattern(ValuePattern.Pattern, out _)}, " +
                   $"hasTextPattern={e.TryGetCurrentPattern(TextPattern.Pattern, out _)}";
        }
        catch (Exception ex) { return "(unreadable: " + ex.Message + ")"; }
    }
}
