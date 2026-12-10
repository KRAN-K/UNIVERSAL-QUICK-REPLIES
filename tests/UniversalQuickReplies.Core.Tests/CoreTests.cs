using UniversalQuickReplies.Core;
using Xunit;

public class CoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("uqr").FullName;
    private string P(string n) => Path.Combine(_dir, n);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Defaults_HaveFiveRepliesInOrder()
    {
        var s = AppSettings.CreateDefaults();
        Assert.Equal(new[] { "Keep working", "Keep going", "How's it going?", "Pause", "I have a question" },
            s.Replies.Select(r => r.Label));
        Assert.All(s.Replies, r => Assert.True(r.Enabled));
    }

    [Fact]
    public void MissingFile_YieldsDefaultsAndIsNew()
    {
        var r = new SettingsStore(P("a.json")).Load();
        Assert.True(r.IsNew); Assert.Equal(5, r.Settings.Replies.Count);
    }

    [Fact]
    public void SaveThenLoad_RoundTrips()
    {
        var store = new SettingsStore(P("sub/a.json"));
        var s = AppSettings.CreateDefaults();
        s.Replies[0].Text = "Custom text"; s.Replies[1].Enabled = false;
        s.Toolbar.Left = 12.5; s.Toolbar.Collapsed = true;
        store.Save(s);
        store.Save(s); // second save exercises File.Replace
        var l = store.Load();
        Assert.False(l.IsNew);
        Assert.Equal("Custom text", l.Settings.Replies[0].Text);
        Assert.False(l.Settings.Replies[1].Enabled);
        Assert.Equal(12.5, l.Settings.Toolbar.Left);
        Assert.True(l.Settings.Toolbar.Collapsed);
        Assert.Equal(AppSettings.CurrentSchemaVersion, l.Settings.SchemaVersion);
    }

    [Fact]
    public void V0File_IsMigrated()
    {
        File.WriteAllText(P("v0.json"), """{"replies":["Go","Stop",{"name":"Hi","message":"Hello there"}]}""");
        var l = new SettingsStore(P("v0.json")).Load();
        Assert.Null(l.Warning);
        Assert.Equal(3, l.Settings.Replies.Count);
        Assert.Equal("Hello there", l.Settings.Replies[2].Text);
        Assert.Equal("Hi", l.Settings.Replies[2].Label);
        Assert.Equal(3, l.Settings.Replies.Select(r => r.Id).Distinct().Count());
        Assert.NotEmpty(l.Settings.Targets);
    }

    [Fact]
    public void NewerSchema_IsReadOnlyAndNotOverwritten()
    {
        File.WriteAllText(P("n.json"), """{"schemaVersion":99,"replies":[]}""");
        var l = new SettingsStore(P("n.json")).Load();
        Assert.True(l.ReadOnly); Assert.NotNull(l.Warning);
    }

    [Fact]
    public void CorruptFile_FallsBackAndKeepsBackup()
    {
        File.WriteAllText(P("c.json"), "{ not json");
        var l = new SettingsStore(P("c.json")).Load();
        Assert.NotNull(l.Warning); Assert.Equal(5, l.Settings.Replies.Count);
        Assert.Single(Directory.GetFiles(_dir, "c.json.corrupt-*"));
    }

    [Fact]
    public void DuplicateIds_AreRepaired()
    {
        File.WriteAllText(P("d.json"),
            """{"schemaVersion":1,"replies":[{"id":"x","label":"A","text":"a"},{"id":"x","label":"B","text":"b"}]}""");
        var l = new SettingsStore(P("d.json")).Load();
        Assert.NotEqual(l.Settings.Replies[0].Id, l.Settings.Replies[1].Id);
    }

    [Fact]
    public void Export_ThenImport_KeepsReplies()
    {
        var s = AppSettings.CreateDefaults();
        SettingsStore.Export(P("e.json"), s);
        var back = SettingsStore.ImportReplies(P("e.json"));
        Assert.Equal(s.Replies.Select(r => r.Text), back.Select(r => r.Text));
    }

    [Fact]
    public void Import_AcceptsBareArray()
    {
        File.WriteAllText(P("arr.json"), """["One",{"label":"Two","text":"2","enabled":false}]""");
        var r = SettingsStore.ImportReplies(P("arr.json"));
        Assert.Equal(2, r.Count); Assert.False(r[1].Enabled); Assert.Equal("One", r[0].Text);
    }

    [Fact]
    public void Import_RejectsGarbage()
    {
        File.WriteAllText(P("g.json"), "42");
        Assert.ThrowsAny<Exception>(() => SettingsStore.ImportReplies(P("g.json")));
    }

    [Fact]
    public void V1File_GetsChatGptClassicProcessName()
    {
        File.WriteAllText(P("v1.json"),
            """{"schemaVersion":1,"replies":[],"targets":[{"id":"chatgpt","displayName":"ChatGPT","processNames":["ChatGPT"]},{"id":"claude","displayName":"Claude","processNames":["claude"]}]}""");
        var l = new SettingsStore(P("v1.json")).Load();
        Assert.Equal("chatgpt", TargetMatcher.Match(l.Settings.Targets, "ChatGPT Classic")?.Id);
        Assert.Equal("claude", TargetMatcher.Match(l.Settings.Targets, "claude")?.Id);
        Assert.Equal(2, l.Settings.SchemaVersion);
    }

    [Theory]
    [InlineData("ChatGPT Classic", "chatgpt")]
    [InlineData("ChatGPT", "chatgpt")]
    [InlineData("chatgpt.exe", "chatgpt")]
    [InlineData("Claude", "claude")]
    [InlineData("CLAUDE.EXE", "claude")]
    [InlineData("chrome", null)]
    [InlineData("", null)]
    public void TargetMatcher_Works(string proc, string? expected)
    {
        Assert.Equal(expected, TargetMatcher.Match(AppSettings.DefaultTargets(), proc)?.Id);
    }

    [Fact]
    public void TargetMatcher_SkipsDisabled()
    {
        var t = AppSettings.DefaultTargets(); t[1].Enabled = false;
        Assert.Null(TargetMatcher.Match(t, "claude"));
    }
}

public class BehaviorTests
{
    [Fact]
    public void OldSettingsFile_WithoutClickSends_DefaultsToOneClickSend()
    {
        var dir = Directory.CreateTempSubdirectory("uqr2").FullName;
        var p = Path.Combine(dir, "s.json");
        File.WriteAllText(p, """{"schemaVersion":1,"replies":[],"behavior":{"autoFocusComposer":true}}""");
        Assert.True(new SettingsStore(p).Load().Settings.Behavior.ClickSends);
    }
}

public class ToolbarOffsetTests
{
    [Fact]
    public void PerAppOffsets_RoundTrip()
    {
        var dir = Directory.CreateTempSubdirectory("uqr3").FullName;
        var store = new SettingsStore(Path.Combine(dir, "s.json"));
        var s = AppSettings.CreateDefaults();
        s.Toolbar.PerApp["claude"] = new ToolbarOffset { RelLeft = 40, RelFromBottom = 120 };
        s.Toolbar.PerApp["chatgpt"] = new ToolbarOffset { RelLeft = 300, RelFromBottom = 90 };
        store.Save(s);
        var l = store.Load().Settings;
        Assert.Equal(120, l.Toolbar.PerApp["claude"].RelFromBottom);
        Assert.Equal(300, l.Toolbar.PerApp["chatgpt"].RelLeft);
    }

    [Fact]
    public void OldFile_WithoutPerApp_Loads()
    {
        var dir = Directory.CreateTempSubdirectory("uqr4").FullName;
        var p = Path.Combine(dir, "s.json");
        File.WriteAllText(p, """{"schemaVersion":2,"replies":[],"toolbar":{"collapsed":true}}""");
        Assert.NotNull(new SettingsStore(p).Load().Settings.Toolbar.PerApp);
    }
}
