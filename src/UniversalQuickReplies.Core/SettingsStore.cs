using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace UniversalQuickReplies.Core;

public sealed record LoadResult(AppSettings Settings, string? Warning, bool ReadOnly, bool IsNew);

/// <summary>Loads, migrates, saves, imports and exports the shared quick-replies JSON.</summary>
public sealed class SettingsStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public string Path { get; }

    public SettingsStore(string path) => Path = path;

    public static string DefaultPath() => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "UniversalQuickReplies", "quick-replies.json");

    public LoadResult Load()
    {
        if (!File.Exists(Path))
            return new(AppSettings.CreateDefaults(), null, false, true);

        try
        {
            var node = JsonNode.Parse(File.ReadAllText(Path), documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true
            }) as JsonObject ?? throw new InvalidDataException("Root is not a JSON object.");

            int version = node["schemaVersion"]?.GetValue<int>() ?? 0;
            if (version > AppSettings.CurrentSchemaVersion)
            {
                return new(AppSettings.CreateDefaults(),
                    $"The settings file was written by a newer version (schema {version}). " +
                    "Using defaults and NOT overwriting it.", true, false);
            }

            node = Migrate(node, version);
            var s = node.Deserialize<AppSettings>(JsonOptions) ?? throw new InvalidDataException("Empty settings.");
            s.Normalize();
            return new(s, null, false, false);
        }
        catch (Exception ex)
        {
            string? backup = null;
            try
            {
                backup = Path + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Copy(Path, backup, true);
            }
            catch { backup = null; }
            return new(AppSettings.CreateDefaults(),
                $"Settings file could not be read ({ex.Message}). Using defaults." +
                (backup != null ? $" A copy was kept at {backup}." : ""), false, false);
        }
    }

    /// <summary>Upgrades older documents to the current schema, step by step.</summary>
    public static JsonObject Migrate(JsonObject node, int fromVersion)
    {
        if (fromVersion < 1)
        {
            // v0 (pre-release / hand written): replies without ids or "enabled", maybe "name"/"message" keys.
            if (node["replies"] is JsonArray arr)
            {
                var fixedArr = new JsonArray();
                foreach (var item in arr)
                    fixedArr.Add(ReplyNodeFrom(item));
                node["replies"] = fixedArr;
            }
            node["schemaVersion"] = 1;
        }
        if (fromVersion < 2)
        {
            // v2: the Windows ChatGPT app's process is "ChatGPT Classic" (verified via Diagnostics on a real PC).
            if (node["targets"] is JsonArray targets)
            {
                foreach (var t in targets.OfType<JsonObject>())
                {
                    if (t["id"]?.ToString() != "chatgpt") continue;
                    var names = t["processNames"] as JsonArray ?? new JsonArray();
                    if (!names.Any(n => string.Equals(n?.ToString(), "ChatGPT Classic", StringComparison.OrdinalIgnoreCase)))
                        names.Add("ChatGPT Classic");
                    t["processNames"] = names;
                }
            }
            node["schemaVersion"] = 2;
        }
        return node;
    }

    private static JsonNode? ReplyNodeFrom(JsonNode? item)
    {
        if (item is JsonValue v && v.TryGetValue<string>(out var str))
            return new JsonObject { ["label"] = str, ["text"] = str, ["enabled"] = true };
        if (item is JsonObject o)
        {
            var label = o["label"]?.ToString() ?? o["name"]?.ToString() ?? o["title"]?.ToString() ?? "";
            var text = o["text"]?.ToString() ?? o["message"]?.ToString() ?? label;
            var res = new JsonObject
            {
                ["label"] = label,
                ["text"] = text,
                ["icon"] = o["icon"]?.ToString() ?? "",
                ["enabled"] = o["enabled"] is JsonValue ev && ev.TryGetValue<bool>(out var b) ? b : true,
            };
            if (o["id"] != null) res["id"] = o["id"]!.ToString();
            return res;
        }
        return null;
    }

    /// <summary>Atomic save (write temp, then replace).</summary>
    public void Save(AppSettings settings)
    {
        settings.Normalize();
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var tmp = Path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOptions));
        if (File.Exists(Path)) File.Replace(tmp, Path, null);
        else File.Move(tmp, Path);
    }

    public static void Export(string path, AppSettings settings)
    {
        settings.Normalize();
        File.WriteAllText(path, JsonSerializer.Serialize(settings, JsonOptions));
    }

    /// <summary>Reads replies from a settings file, a {"replies":[...]} object, or a bare array.</summary>
    public static List<QuickReply> ImportReplies(string path)
    {
        var root = JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true
        });
        JsonArray arr;
        if (root is JsonArray a) arr = a;
        else if (root is JsonObject o)
        {
            int v = o["schemaVersion"]?.GetValue<int>() ?? 0;
            if (v > AppSettings.CurrentSchemaVersion)
                throw new InvalidDataException($"File uses newer schema version {v}.");
            arr = o["replies"] as JsonArray ?? throw new InvalidDataException("No \"replies\" array found.");
        }
        else throw new InvalidDataException("Unrecognised file format.");

        var shell = new JsonObject { ["replies"] = new JsonArray(arr.Select(ReplyNodeFrom).Where(n => n != null).ToArray()) };
        var s = shell.Deserialize<AppSettings>(JsonOptions)!;
        s.Targets = AppSettings.DefaultTargets();
        s.Normalize();
        return s.Replies;
    }
}
