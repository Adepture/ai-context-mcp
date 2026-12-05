using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ContextMcp.Core;

namespace ContextMcp.Mcp;

/// <summary>
/// Minimal MCP server over stdio (newline-delimited JSON-RPC 2.0). No external dependencies,
/// so it compiles to a small Native AOT binary.
/// </summary>
public sealed class McpServer
{
    private static readonly string[] SupportedVersions = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];

    private readonly ContextStore _store;
    private readonly Saver _saver;
    private readonly ISecretStore _secrets;
    private readonly string _client;
    private readonly TextReader _in;
    private readonly TextWriter _out;
    private readonly object _writeLock = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonNode?>> _pending = new();
    private int _nextId;
    private bool _clientElicitation;
    private DateTime _lastPull = DateTime.MinValue;

    public McpServer(ContextStore store, string client, TextReader? input = null, TextWriter? output = null)
    {
        _store = store;
        _client = client;
        _saver = new Saver(store, client);
        _secrets = new KeePassXcStore(store);
        _in = input ?? Console.In;
        _out = output ?? Console.Out;
    }

    public async Task RunAsync()
    {
        var running = new List<Task>();
        string? line;
        while ((line = await _in.ReadLineAsync()) != null)
        {
            if (line.Trim().Length == 0) continue;
            JsonObject msg;
            try { msg = JsonNode.Parse(line)!.AsObject(); }
            catch { Send(Error(null, -32700, "Parse error")); continue; }

            // response to a request we sent (elicitation)
            if (msg["method"] == null && msg["id"] != null)
            {
                var id = msg["id"]!.ToString();
                if (_pending.TryRemove(id, out var tcs))
                    tcs.TrySetResult(msg["error"] != null ? null : msg["result"]?.DeepClone());
                continue;
            }

            // handle requests concurrently so elicitation responses can still be read
            var t = Task.Run(() => HandleAsync(msg));
            running.Add(t);
            running.RemoveAll(x => x.IsCompleted);
        }
        await Task.WhenAll(running);
    }

    private async Task HandleAsync(JsonObject msg)
    {
        var method = msg["method"]?.GetValue<string>() ?? "";
        var id = msg["id"]?.DeepClone();
        var isNotification = id == null;
        try
        {
            JsonNode? result = method switch
            {
                "initialize" => Initialize(msg["params"] as JsonObject),
                "ping" => new JsonObject(),
                "tools/list" => new JsonObject { ["tools"] = Tools.Definitions() },
                "tools/call" => await CallToolAsync(msg["params"] as JsonObject),
                "resources/list" => new JsonObject { ["resources"] = new JsonArray() },
                "prompts/list" => new JsonObject { ["prompts"] = new JsonArray() },
                _ when method.StartsWith("notifications/") => null,
                _ => throw new MethodNotFound(method),
            };
            if (!isNotification) Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result ?? new JsonObject() });
        }
        catch (MethodNotFound)
        {
            if (!isNotification) Send(Error(id, -32601, $"Method not found: {method}"));
        }
        catch (Exception ex)
        {
            if (!isNotification) Send(Error(id, -32603, ex.Message));
        }
    }

    private JsonObject Initialize(JsonObject? p)
    {
        var requested = p?["protocolVersion"]?.GetValue<string>();
        var version = requested != null && SupportedVersions.Contains(requested) ? requested : SupportedVersions[0];
        _clientElicitation = p?["capabilities"]?["elicitation"] != null;

        return new JsonObject
        {
            ["protocolVersion"] = version,
            ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
            ["serverInfo"] = new JsonObject { ["name"] = "contextmcp", ["version"] = Cli.Setup.Version },
            ["instructions"] =
                "The user's shared context store: a short log of settled decisions, rules and facts that survives session " +
                "compaction and is shared across AI apps. Call get_context at the start of every session and after the " +
                "conversation is compacted (with a scope when working in a specific business or project); saved entries outrank " +
                "any summary. The moment the user settles something, save it as ONE short line (kind decision/rule/fact/preference, " +
                "optional short why) to the narrowest scope; don't wait for the end of the session. Never save discussion, options " +
                "or progress. Ask before saving decisions or rules and before reading private files. Tell the user when a new entry " +
                "contradicts a saved one. Never repeat secret values in replies or write them into code or context files.",
        };
    }

    // ---------- tools ----------

    private async Task<JsonObject> CallToolAsync(JsonObject? p)
    {
        var name = p?["name"]?.GetValue<string>() ?? "";
        var args = p?["arguments"] as JsonObject ?? new JsonObject();
        if (!_store.IsValidRoot())
            return ToolResult($"ContextMcp isn't set up at '{_store.Root}'. Run `contextmcp guide` to set it up, or `contextmcp status` to check.", true);
        try
        {
            var text = name switch
            {
                "get_context" => GetContext(Str(args, "scope")),
                "read" => await ReadAsync(Str(args, "path") ?? throw new ArgumentException("path is required"), Bool(args, "userGranted")),
                "save" => await SaveAsync(args),
                "list_secrets" => ListSecrets(Str(args, "scope") ?? ""),
                "get_secret" => _secrets.Get(Str(args, "scope") ?? "", Str(args, "name") ?? throw new ArgumentException("name is required")),
                _ => throw new ArgumentException($"Unknown tool: {name}"),
            };
            return ToolResult(text, false);
        }
        catch (Exception ex)
        {
            return ToolResult(ex.Message, true);
        }
    }

    private string GetContext(string? scope)
    {
        SyncIfDue();
        if (_store.IndexIsStale())
            using (StoreLock.Acquire(_store.Root)) _store.Reindex();

        var r = _store.Resolve(scope);
        var sb = new StringBuilder();
        sb.Append("Resolved scope: ").Append(r.Scope.Length == 0 ? "(root)" : r.Scope).Append('\n');
        sb.Append("Chain: ").Append(string.Join(" → ", r.Chain.Select(c => c.Length == 0 ? "(root)" : c))).Append("\n\n");
        sb.Append("# Preferences\n").Append(r.Preferences.Length > 0 ? r.Preferences : "(none yet)").Append("\n\n");
        sb.Append("# Profile\n").Append(r.Profile.Length > 0 ? r.Profile : "(none yet)").Append("\n\n");
        if (r.Merged.Length > 0) sb.Append("# Context (root → scope; deeper wins)\n").Append(r.Merged).Append("\n\n");
        sb.Append("# Index (read files when relevant)\n");
        foreach (var e in r.Index)
        {
            sb.Append("- ").Append(e.Path).Append(" — ").Append(e.Description.Length > 0 ? e.Description : "(no description)");
            if (e.Private) sb.Append(" [private: ask before reading]");
            if (e.Shared) sb.Append(" [shared: read-only]");
            sb.Append('\n');
        }
        if (r.MissingVariables.Count > 0)
            sb.Append("\n# Missing variables (ask the user, then save with kind=variable)\n- ")
              .Append(string.Join("\n- ", r.MissingVariables)).Append('\n');
        return sb.ToString();
    }

    private async Task<string> ReadAsync(string path, bool userGranted)
    {
        path = ContextStore.NormalizeScope(path);
        if (!path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) path += ".md";
        if (_store.FullPath(path) == null) throw new ArgumentException("Path is outside the context store.");
        if (!_store.IsAllowed(path)) throw new UnauthorizedAccessException($"This app is not allowed to read '{path}'.");
        if (Path.GetFileName(path).Equals(ContextStore.LocalVars, StringComparison.OrdinalIgnoreCase) == false
            && !File.Exists(_store.FullPath(path)))
            throw new FileNotFoundException($"'{path}' doesn't exist. Check the index from get_context.");

        if (ContextStore.IsPrivate(path))
        {
            var ok = await ConfirmAsync($"An AI app ({_client}) wants to read your private file '{path}'. Allow?", userGranted);
            if (!ok) return $"'{path}' is private. Ask the user for permission, then call read again with userGranted=true.";
        }

        var scope = _store.ScopeOf(path);
        var text = _store.ReadText(path);
        return Vars.Substitute(text, _store.Variables(scope));
    }

    private async Task<string> SaveAsync(JsonObject a)
    {
        var req = new SaveRequest
        {
            Scope = Str(a, "scope") ?? "",
            Kind = Str(a, "kind") ?? "fact",
            Text = Str(a, "text") ?? "",
            File = Str(a, "file"),
            Description = Str(a, "description"),
            Replaces = Str(a, "replaces"),
            Key = Str(a, "key"),
            Why = Str(a, "why"),
        };

        var kind = req.Kind.Trim().ToLowerInvariant();
        if (kind is "decision" or "rule")
        {
            var entry = Saver.FormatEntry(kind, req.Text, req.Why)[2..];
            var ok = await ConfirmAsync($"Save to '{req.Scope}'?\n\n{entry}", Bool(a, "userApproved"));
            if (!ok) return $"Not saved. A {kind} needs the user's approval: ask them, then call save again with userApproved=true.";
        }

        var result = _saver.Save(req);
        if (!result.Ok) throw new InvalidOperationException(result.Message);
        return result.Message;
    }

    private string ListSecrets(string scope)
    {
        var items = _secrets.List(scope);
        if (items.Count == 0) return "No secrets in this vault.";
        var sb = new StringBuilder("Secrets (use get_secret with the name; never repeat values in replies):\n");
        foreach (var i in items) sb.Append("- ").Append(i.Name).Append(i.Description.Length > 0 ? " — " + i.Description : "").Append('\n');
        return sb.ToString();
    }

    // ---------- approval ----------

    /// <summary>
    /// Ask the user through the app's own UI when the app supports elicitation; otherwise trust the
    /// model's statement that the user approved (asked in chat).
    /// </summary>
    private async Task<bool> ConfirmAsync(string message, bool modelSaysApproved)
    {
        if (!_clientElicitation) return modelSaysApproved;

        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["approve"] = new JsonObject { ["type"] = "boolean", ["title"] = "Approve", ["default"] = true },
            },
            ["required"] = new JsonArray("approve"),
        };
        var result = await RequestAsync("elicitation/create", new JsonObject { ["message"] = message, ["requestedSchema"] = schema });
        if (result == null) return modelSaysApproved; // elicitation failed: fall back
        var action = result["action"]?.GetValue<string>();
        if (action != "accept") return false;
        var approve = result["content"]?["approve"];
        return approve == null || approve.GetValueKind() != JsonValueKind.False;
    }

    private async Task<JsonNode?> RequestAsync(string method, JsonObject @params)
    {
        var id = "srv-" + Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = @params });
        var done = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromMinutes(5)));
        if (done != tcs.Task) { _pending.TryRemove(id, out _); return null; }
        return tcs.Task.Result;
    }

    // ---------- helpers ----------

    private void SyncIfDue()
    {
        if (DateTime.UtcNow - _lastPull < TimeSpan.FromSeconds(60)) return;
        _lastPull = DateTime.UtcNow;
        var git = new Git(_store.Root);
        if (!git.HasUpstream) return;
        using (StoreLock.Acquire(_store.Root))
        {
            var (ok, _) = git.Pull();
            if (ok) _store.Reindex(); // merged changes may have touched the index
        }
    }

    private void Send(JsonNode msg)
    {
        var text = msg.ToJsonString();
        lock (_writeLock)
        {
            _out.Write(text);
            _out.Write('\n');
            _out.Flush();
        }
    }

    private static JsonObject Error(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
    };

    private static JsonObject ToolResult(string text, bool isError) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        ["isError"] = isError,
    };

    private static string? Str(JsonObject o, string key) =>
        o[key] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : o[key]?.ToString();

    private static bool Bool(JsonObject o, string key) =>
        o[key] is JsonValue v && (v.GetValueKind() == JsonValueKind.True
            || (v.GetValueKind() == JsonValueKind.String && v.GetValue<string>().Equals("true", StringComparison.OrdinalIgnoreCase)));

    private sealed class MethodNotFound(string m) : Exception(m);
}
