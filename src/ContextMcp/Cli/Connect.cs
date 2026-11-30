using System.Text.Json;
using System.Text.Json.Nodes;
using ContextMcp.Core;

namespace ContextMcp.Cli;

/// <summary>Adds/removes the "context" MCP server in each AI app's own config.</summary>
public static class Connect
{
    public const string ServerName = "context";
    private const string BlockStart = "<!-- contextmcp:start -->";
    private const string BlockEnd = "<!-- contextmcp:end -->";
    private const string TomlStart = "# contextmcp:start";
    private const string TomlEnd = "# contextmcp:end";

    public static readonly string[] Apps = ["claude-desktop", "claude-code", "cursor", "vscode", "grok"];

    private static readonly JsonDocumentOptions ReadOpts = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private static string Binary()
    {
        var cfg = MachineConfig.Load();
        if (cfg?.Binary is { } b && File.Exists(b)) return b;
        return Setup.Install(quiet: true);
    }

    private static List<string> ServerArgs(string app, string? scopes)
    {
        var args = new List<string> { "serve", "--client", app };
        if (!string.IsNullOrWhiteSpace(scopes)) { args.Add("--scopes"); args.Add(scopes); }
        return args;
    }

    public static int Print(string? scopes)
    {
        var o = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                [ServerName] = new JsonObject
                {
                    ["command"] = Binary(),
                    ["args"] = ToArray(ServerArgs("your-app-name", scopes)),
                },
            },
        };
        Console.WriteLine(o.ToJsonString(Json.Pretty));
        return 0;
    }

    public static int Run(string app, string? scopes)
    {
        app = app.Trim().ToLowerInvariant();
        var bin = Binary();
        var args = ServerArgs(app, scopes);
        string result;
        try
        {
            result = app switch
            {
                "claude-desktop" => JsonApp(ClaudeDesktopConfig() ?? throw new PlatformNotSupportedException("Claude Desktop isn't available on this OS."), "mcpServers", bin, args, typed: false),
                "cursor" => JsonApp(Path.Combine(Os.Home, ".cursor", "mcp.json"), "mcpServers", bin, args, typed: false),
                "vscode" => JsonApp(VsCodeConfig(), "servers", bin, args, typed: true),
                "claude-code" => ClaudeCode(bin, args),
                "grok" => Grok(bin, args),
                _ => throw new ArgumentException($"Unknown app '{app}'. Known: {string.Join(", ", Apps)}. For others: contextmcp connect --print"),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Could not connect {app}: {ex.Message}");
            return 1;
        }

        var cfg = MachineConfig.Load() ?? new MachineConfig();
        if (!cfg.ConnectedApps.Contains(app)) cfg.ConnectedApps.Add(app);
        cfg.Save();

        Console.WriteLine(result);
        Console.WriteLine($"Restart {app} to load the server. Then add the bootstrap prompt (contextmcp bootstrap) to its global instructions"
            + (app == "claude-code" ? " (already done for Claude Code)." : "."));
        return 0;
    }

    public static void RemoveAll()
    {
        foreach (var (path, key) in new[]
                 {
                     (ClaudeDesktopConfig(), "mcpServers"),
                     (Path.Combine(Os.Home, ".cursor", "mcp.json"), "mcpServers"),
                     (VsCodeConfig(), "servers"),
                 })
        {
            if (path == null || !File.Exists(path)) continue;
            try
            {
                var root = JsonNode.Parse(File.ReadAllText(path), documentOptions: ReadOpts)?.AsObject();
                if (root?[key] is JsonObject servers && servers.Remove(ServerName))
                {
                    Backup(path);
                    FileUtil.WriteAtomic(path, root.ToJsonString(Json.Pretty));
                    Console.WriteLine($"Removed from {path}");
                }
            }
            catch (Exception ex) { Console.Error.WriteLine($"Skipped {path}: {ex.Message}"); }
        }

        if (Proc.Exists("claude")) Proc.Run("claude", ["mcp", "remove", ServerName, "--scope", "user"]);
        RemoveBlock(Path.Combine(Os.Home, ".claude", "CLAUDE.md"), BlockStart, BlockEnd);
        RemoveBlock(Path.Combine(Os.Home, ".grok", "config.toml"), TomlStart, TomlEnd);
    }

    // ---------- per-app ----------

    private static string? ClaudeDesktopConfig() =>
        Os.IsWindows ? Path.Combine(Os.ConfigDir, "Claude", "claude_desktop_config.json")
        : Os.IsMac ? Path.Combine(Os.ConfigDir, "Claude", "claude_desktop_config.json")
        : null;

    private static string VsCodeConfig() => Path.Combine(Os.ConfigDir, "Code", "User", "mcp.json");

    private static string JsonApp(string path, string key, string bin, List<string> args, bool typed)
    {
        JsonObject root;
        if (File.Exists(path))
        {
            Backup(path);
            var text = File.ReadAllText(path);
            root = text.Trim().Length == 0 ? new JsonObject()
                : JsonNode.Parse(text, documentOptions: ReadOpts)?.AsObject() ?? new JsonObject();
        }
        else root = new JsonObject();

        if (root[key] is not JsonObject servers)
        {
            servers = new JsonObject();
            root[key] = servers;
        }
        var entry = new JsonObject();
        if (typed) entry["type"] = "stdio";
        entry["command"] = bin;
        entry["args"] = ToArray(args);
        servers[ServerName] = entry;

        FileUtil.WriteAtomic(path, root.ToJsonString(Json.Pretty));
        return $"Added \"{ServerName}\" to {path}";
    }

    private static string ClaudeCode(string bin, List<string> args)
    {
        if (!Proc.Exists("claude"))
            throw new InvalidOperationException("The `claude` CLI wasn't found. Install Claude Code first, or run: claude mcp add --scope user context -- \""
                + bin + "\" " + string.Join(' ', args));

        Proc.Run("claude", ["mcp", "remove", ServerName, "--scope", "user"]);
        var r = Proc.Run("claude", ["mcp", "add", "--scope", "user", ServerName, "--", bin, .. args]);
        if (!r.Ok) throw new InvalidOperationException("claude mcp add failed: " + (r.StdErr + r.StdOut).Trim());

        var claudeMd = Path.Combine(Os.Home, ".claude", "CLAUDE.md");
        UpsertBlock(claudeMd, BlockStart, BlockEnd, Bootstrap());
        return $"Added \"{ServerName}\" to Claude Code (user scope) and wrote the bootstrap prompt to {claudeMd}";
    }

    private static string Grok(string bin, List<string> args)
    {
        var path = Path.Combine(Os.Home, ".grok", "config.toml");
        var argList = string.Join(", ", args.Select(TomlString));
        var block = $"[mcp_servers.{ServerName}]\ncommand = {TomlString(bin)}\nargs = [{argList}]";
        UpsertBlock(path, TomlStart, TomlEnd, block);
        return $"Added \"{ServerName}\" to {path}";
    }

    // ---------- helpers ----------

    public static string Bootstrap()
    {
        var root = MachineConfig.Load()?.ContextRoot ?? Os.DefaultContextRoot;
        return Res.Get("bootstrap.md").Replace("{contextRoot}", root.Replace('\\', '/')).TrimEnd();
    }

    private static void UpsertBlock(string path, string start, string end, string content)
    {
        var text = File.Exists(path) ? FileUtil.Normalize(File.ReadAllText(path)) : "";
        if (File.Exists(path)) Backup(path);
        var block = $"{start}\n{content}\n{end}";
        var s = text.IndexOf(start, StringComparison.Ordinal);
        var e = text.IndexOf(end, StringComparison.Ordinal);
        text = s >= 0 && e > s
            ? text[..s] + block + text[(e + end.Length)..]
            : (text.TrimEnd().Length > 0 ? text.TrimEnd() + "\n\n" : "") + block + "\n";
        FileUtil.WriteAtomic(path, text);
    }

    private static void RemoveBlock(string path, string start, string end)
    {
        if (!File.Exists(path)) return;
        var text = FileUtil.Normalize(File.ReadAllText(path));
        var s = text.IndexOf(start, StringComparison.Ordinal);
        var e = text.IndexOf(end, StringComparison.Ordinal);
        if (s < 0 || e < s) return;
        Backup(path);
        FileUtil.WriteAtomic(path, (text[..s].TrimEnd() + "\n" + text[(e + end.Length)..].TrimStart('\n')).TrimStart('\n'));
        Console.WriteLine($"Removed from {path}");
    }

    private static void Backup(string path)
    {
        var bak = path + ".contextmcp-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".bak";
        if (!File.Exists(bak)) File.Copy(path, bak);
    }

    private static JsonArray ToArray(IEnumerable<string> items)
    {
        var a = new JsonArray();
        foreach (var i in items) a.Add((JsonNode?)JsonValue.Create(i));
        return a;
    }

    private static string TomlString(string s) => "'" + s.Replace("'", "") + "'";
}
