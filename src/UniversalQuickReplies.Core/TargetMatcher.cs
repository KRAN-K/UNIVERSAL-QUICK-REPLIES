namespace UniversalQuickReplies.Core;

public static class TargetMatcher
{
    /// <summary>Finds the enabled profile whose process list contains the given process name.</summary>
    public static TargetProfile? Match(IEnumerable<TargetProfile> targets, string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return null;
        var name = Strip(processName);
        foreach (var t in targets)
        {
            if (!t.Enabled) continue;
            foreach (var p in t.ProcessNames)
                if (string.Equals(Strip(p), name, StringComparison.OrdinalIgnoreCase)) return t;
        }
        return null;
    }

    public static string Strip(string s)
    {
        s = s.Trim();
        return s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s;
    }
}
