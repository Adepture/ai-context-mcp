using System.Text.Json.Nodes;

namespace ContextMcp.Core;

/// <summary>Per-machine config at a fixed OS location, so every app finds the same install.</summary>
public sealed class MachineConfig
{
    public string? ContextRoot { get; set; }
    public string? Binary { get; set; }
    public string? Version { get; set; }
    public List<string> ConnectedApps { get; set; } = new();

    public static string Dir => Environment.GetEnvironmentVariable("CONTEXTMCP_CONFIG_DIR") is { Length: > 0 } d
        ? d : Path.Combine(Os.ConfigDir, Os.IsWindows || Os.IsMac ? "ContextMcp" : "contextmcp");

    public static string FilePath => Path.Combine(Dir, "config.json");

    public static string InstallDir => Environment.GetEnvironmentVariable("CONTEXTMCP_INSTALL_DIR") is { Length: > 0 } d
        ? d : Path.Combine(Os.DataDir, Os.IsWindows || Os.IsMac ? "ContextMcp" : "contextmcp");

    public static MachineConfig? Load()
    {
        if (!File.Exists(FilePath)) return null;
        try
        {
            var o = JsonNode.Parse(File.ReadAllText(FilePath))!.AsObject();
            return new MachineConfig
            {
                ContextRoot = o["contextRoot"]?.GetValue<string>(),
                Binary = o["binary"]?.GetValue<string>(),
                Version = o["version"]?.GetValue<string>(),
                ConnectedApps = o["connectedApps"]?.AsArray().Select(n => n!.GetValue<string>()).ToList() ?? new(),
            };
        }
        catch { return null; }
    }

    public void Save()
    {
        var arr = new JsonArray();
        foreach (var a in ConnectedApps.Distinct()) arr.Add((JsonNode?)JsonValue.Create(a));
        var o = new JsonObject
        {
            ["contextRoot"] = ContextRoot,
            ["binary"] = Binary,
            ["version"] = Version,
            ["connectedApps"] = arr,
        };
        FileUtil.WriteAtomic(FilePath, o.ToJsonString(Json.Pretty));
    }
}

public static class Json
{
    public static readonly System.Text.Json.JsonSerializerOptions Pretty = new() { WriteIndented = true };
}
