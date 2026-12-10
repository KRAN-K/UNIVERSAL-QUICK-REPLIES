namespace UniversalQuickReplies.Core;

/// <summary>One configurable quick reply.</summary>
public sealed class QuickReply
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Label { get; set; } = "";
    public string Text { get; set; } = "";
    public string Icon { get; set; } = "";
    public bool Enabled { get; set; } = true;

    public QuickReply Clone() => new()
    {
        Id = Id, Label = Label, Text = Text, Icon = Icon, Enabled = Enabled
    };
}

/// <summary>Describes a supported desktop app. Matching is by process name (no ".exe").</summary>
public sealed class TargetProfile
{
    public string Id { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public List<string> ProcessNames { get; set; } = new();
    public bool Enabled { get; set; } = true;
}

public sealed class ToolbarOffset
{
    public double RelLeft { get; set; }
    public double RelFromBottom { get; set; }
}

public sealed class ToolbarState
{
    /// <summary>Where the toolbar sits for each app (key = target id, e.g. "claude"), relative to that app's window.</summary>
    public Dictionary<string, ToolbarOffset> PerApp { get; set; } = new();
    public double? Left { get; set; }
    public double? Top { get; set; }
    public bool Collapsed { get; set; }
    /// <summary>Toolbar offset from the left edge of the app window it was last dragged on (DIPs).</summary>
    public double? RelLeft { get; set; }
    /// <summary>Distance from the toolbar's top edge up from the app window's bottom edge (DIPs).</summary>
    public double? RelFromBottom { get; set; }
}

public enum DockMode { Free = 0, TitleBar = 1, AboveComposer = 2 }

public sealed class BehaviorOptions
{
    /// <summary>If false (default), Send refuses when the composer already holds text.</summary>
    public bool AllowSendWithExistingDraft { get; set; }
    /// <summary>If true, Send refuses unless the pasted text can be read back from the composer.</summary>
    public bool RequireTextVerificationForSend { get; set; }
    /// <summary>If true (default), clicking a reply inserts AND sends it; the separate arrow is hidden.</summary>
    public bool ClickSends { get; set; } = true;
    /// <summary>Global hotkey Ctrl+Alt+Q shows/hides the toolbar.</summary>
    public bool HotkeyEnabled { get; set; } = true;
    /// <summary>If true (default), the toolbar is collapsed to the small button every time the app starts.</summary>
    public bool StartCollapsed { get; set; } = true;
    /// <summary>If true (default), registers the app to start with Windows (per-user) and keeps the entry pointing at the running exe.</summary>
    public bool LaunchAtStartup { get; set; } = true;
    /// <summary>If true, when focus is not in an edit box the app tries to focus the lowest edit box in the target window.</summary>
    public bool AutoFocusComposer { get; set; } = true;
    /// <summary>Where the toolbar sits: 0 = Free (drag anywhere), 1 = TitleBar strip, 2 = AboveComposer (default): just above the message box.</summary>
    public DockMode Dock { get; set; } = DockMode.AboveComposer;
    public int ClipboardRestoreDelayMs { get; set; } = 350;
}

public sealed class AppSettings
{
    public const int CurrentSchemaVersion = 2;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public List<QuickReply> Replies { get; set; } = new();
    public List<TargetProfile> Targets { get; set; } = new();
    public ToolbarState Toolbar { get; set; } = new();
    public BehaviorOptions Behavior { get; set; } = new();

    public static List<QuickReply> DefaultReplies() => new()
    {
        new() { Id = "default-keep-working", Label = "Keep working", Text = "Keep working", Icon = "▶" },
        new() { Id = "default-keep-going",   Label = "Keep going",   Text = "Keep going",   Icon = "⏩" },
        new() { Id = "default-how",          Label = "How's it going?", Text = "How's it going?", Icon = "💬" },
        new() { Id = "default-pause",        Label = "Pause",        Text = "Pause",        Icon = "⏸" },
        new() { Id = "default-question",     Label = "I have a question", Text = "I have a question", Icon = "❓" },
    };

    public static List<TargetProfile> DefaultTargets() => new()
    {
        new() { Id = "chatgpt", DisplayName = "ChatGPT", ProcessNames = { "ChatGPT", "ChatGPT Classic" } },
        new() { Id = "claude",  DisplayName = "Claude",  ProcessNames = { "claude" } },
    };

    public static AppSettings CreateDefaults() => new()
    {
        Replies = DefaultReplies(),
        Targets = DefaultTargets(),
    };

    /// <summary>Repairs missing/duplicate data so the rest of the app can trust it.</summary>
    public void Normalize()
    {
        SchemaVersion = CurrentSchemaVersion;
        Replies ??= new();
        Toolbar ??= new();
        Toolbar.PerApp ??= new();
        Behavior ??= new();
        if (Targets == null || Targets.Count == 0) Targets = DefaultTargets();

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in Replies)
        {
            r.Label = (r.Label ?? "").Trim();
            r.Text ??= "";
            r.Icon ??= "";
            if (string.IsNullOrWhiteSpace(r.Id) || !seen.Add(r.Id))
            {
                r.Id = Guid.NewGuid().ToString("N");
                seen.Add(r.Id);
            }
        }
        foreach (var t in Targets)
        {
            t.ProcessNames ??= new();
            t.Id ??= "";
            t.DisplayName = string.IsNullOrWhiteSpace(t.DisplayName) ? t.Id : t.DisplayName;
        }
        if (Behavior.ClipboardRestoreDelayMs < 100) Behavior.ClipboardRestoreDelayMs = 100;
        if (Behavior.ClipboardRestoreDelayMs > 3000) Behavior.ClipboardRestoreDelayMs = 3000;
    }
}
