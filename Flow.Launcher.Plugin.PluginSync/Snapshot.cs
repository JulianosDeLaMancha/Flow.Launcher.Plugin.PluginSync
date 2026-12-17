using System.Text.Encodings.Web;
using System.Text.Json;

namespace Flow.Launcher.Plugin.PluginSync;

public record SyncedPlugin(string Id, string Name, string Version, string Website, List<string> ActionKeywords);

public record Snapshot(List<SyncedPlugin> Plugins)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    public static Snapshot FromJson(string json) =>
        JsonSerializer.Deserialize<Snapshot>(json, Options) is { Plugins: not null } snapshot
            ? snapshot
            : throw new JsonException("The gist does not contain a plugin list.");
}
