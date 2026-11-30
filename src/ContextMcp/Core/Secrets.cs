namespace ContextMcp.Core;

public sealed record SecretInfo(string Name, string Description);

public interface ISecretStore
{
    IReadOnlyList<SecretInfo> List(string scope);
    string Get(string scope, string name);
}

/// <summary>
/// KeePassXC via keepassxc-cli, key-file-only vaults (no master password on this machine).
/// The nearest variables.local.md in the scope chain gives `vault` and `vaultKeyFile`.
/// Vaults are only ever read.
/// </summary>
public sealed class KeePassXcStore(ContextStore store) : ISecretStore
{
    private readonly ContextStore _store = store;
    private readonly Dictionary<string, (DateTime At, List<SecretInfo> Items)> _cache = new();
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(60);

    public static string Cli => Environment.GetEnvironmentVariable("CONTEXTMCP_KEEPASSXC_CLI") is { Length: > 0 } c ? c : "keepassxc-cli";

    private (string Vault, string Key) Locate(string scope)
    {
        var vars = _store.Variables(scope);
        if (!vars.TryGetValue("vault", out var vault) || !vars.TryGetValue("vaultKeyFile", out var key))
            throw new InvalidOperationException(
                $"No vault configured for scope '{scope}'. Add 'vault:' and 'vaultKeyFile:' to {scope}/variables.local.md (or a parent scope's).");
        vault = Os.ExpandHome(vault);
        key = Os.ExpandHome(key);
        if (!File.Exists(vault)) throw new FileNotFoundException($"Vault not found: {vault}");
        if (!File.Exists(key)) throw new FileNotFoundException($"Key file not found: {key}");
        return (vault, key);
    }

    public IReadOnlyList<SecretInfo> List(string scope)
    {
        var (vault, key) = Locate(scope);
        if (_cache.TryGetValue(vault, out var hit) && DateTime.UtcNow - hit.At < CacheFor) return hit.Items;

        var items = new List<SecretInfo>();
        var export = Proc.Run(Cli, ["export", "-f", "csv", "--no-password", "-k", key, vault], timeoutMs: 30000);
        if (export.Ok)
        {
            var rows = Csv.Parse(export.StdOut);
            if (rows.Count > 0)
            {
                var header = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
                int gi = header.IndexOf("group"), ti = header.IndexOf("title"), ni = header.IndexOf("notes");
                foreach (var row in rows.Skip(1))
                {
                    if (ti < 0 || ti >= row.Count) continue;
                    var group = gi >= 0 && gi < row.Count ? StripRootGroup(row[gi]) : "";
                    var title = row[ti];
                    var notes = ni >= 0 && ni < row.Count ? row[ni].Replace("\r", "").Replace('\n', ' ').Trim() : "";
                    if (title.Length == 0) continue;
                    items.Add(new SecretInfo(group.Length > 0 ? group + "/" + title : title, notes));
                }
            }
            // drop the exported text (it contained values) as soon as possible
            export = null!;
        }
        else
        {
            // fallback: names only
            var ls = Proc.Run(Cli, ["ls", "-R", "-f", "--no-password", "-k", key, vault], timeoutMs: 30000);
            if (!ls.Ok) throw new InvalidOperationException("keepassxc-cli failed: " + ls.StdErr.Trim());
            foreach (var line in ls.StdOut.Split('\n'))
            {
                var t = line.Trim();
                if (t.Length == 0 || t.EndsWith('/') || t.StartsWith("[empty")) continue;
                items.Add(new SecretInfo(t, ""));
            }
        }

        items = items.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        _cache[vault] = (DateTime.UtcNow, items);
        return items;
    }

    public string Get(string scope, string name)
    {
        var (vault, key) = Locate(scope);
        var r = Proc.Run(Cli, ["show", "-s", "-a", "Password", "--no-password", "-k", key, vault, name], timeoutMs: 30000);
        if (!r.Ok) throw new InvalidOperationException($"Secret '{name}' not found or unreadable: {r.StdErr.Trim()}");
        return r.StdOut.TrimEnd('\r', '\n');
    }

    private static string StripRootGroup(string group)
    {
        var g = group.Replace('\\', '/').Trim('/');
        var i = g.IndexOf('/');
        return i < 0 ? "" : g[(i + 1)..];
    }
}

internal static class Csv
{
    public static List<List<string>> Parse(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new System.Text.StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (c == '"') inQuotes = false;
                else field.Append(c);
            }
            else if (c == '"') inQuotes = true;
            else if (c == ',') { row.Add(field.ToString()); field.Clear(); }
            else if (c == '\n')
            {
                row.Add(field.ToString()); field.Clear();
                if (row.Count > 1 || row[0].Length > 0) rows.Add(row);
                row = new List<string>();
            }
            else if (c != '\r') field.Append(c);
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows;
    }
}
