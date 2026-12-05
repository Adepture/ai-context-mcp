using System.Text;

namespace ContextMcp.Core;

public sealed record SaveRequest
{
    public string Scope { get; init; } = "";
    /// <summary>decision | rule | fact | preference | variable</summary>
    public string Kind { get; init; } = "fact";
    /// <summary>One line: the decision, rule, fact or preference (or a variable's value). Empty with Replaces = remove.</summary>
    public string Text { get; init; } = "";
    /// <summary>Optional short reason / rejected alternatives, appended after " — ".</summary>
    public string? Why { get; init; }
    /// <summary>Topic file name inside the scope (e.g. "vehicles"). Default: the scope file.</summary>
    public string? File { get; init; }
    /// <summary>Required when creating a new file.</summary>
    public string? Description { get; init; }
    /// <summary>Existing line text (or decision title / variable key) to replace.</summary>
    public string? Replaces { get; init; }
    public string? Key { get; init; }
}

public sealed record SaveResult(bool Ok, string Message, string? Path = null);

/// <summary>Safe writes: lock, pull, edit, atomic write, reindex, commit, push.</summary>
public sealed class Saver(ContextStore store, string client)
{
    public static readonly string[] Kinds = ["decision", "rule", "fact", "preference", "variable"];

    /// <summary>Entries longer than this still save; the result just includes a note.</summary>
    public const int SoftLimit = 150;

    private readonly ContextStore _store = store;
    private readonly string _client = client;

    public SaveResult Save(SaveRequest req)
    {
        var scope = ContextStore.NormalizeScope(req.Scope);
        var kind = (req.Kind ?? "fact").Trim().ToLowerInvariant();
        if (!Kinds.Contains(kind))
            return new(false, $"Unknown kind '{req.Kind}'. Use {string.Join(", ", Kinds)}.");

        if (kind == "preference" && scope.Length == 0) scope = "Me";

        using var _ = StoreLock.Acquire(_store.Root);
        var git = new Git(_store.Root);
        var pull = git.Pull();

        // ---- validate scope (exact, never guessed) ----
        if (scope.Length > 0 && !_store.IsScope(scope))
            return new(false, $"'{scope}' is not an existing scope. Ask the user which scope to use. Known: {string.Join(", ", _store.AllScopes().Where(s => s.Length > 0))}");
        if (scope.Split('/').Contains(ContextStore.SharedDir, StringComparer.OrdinalIgnoreCase))
            return new(false, "_shared content is read-only. Save a suggestion to proposals.md in the scope instead.");

        // ---- pick target file ----
        string fileName;
        if (kind == "variable") fileName = ContextStore.LocalVars;
        else if (kind == "preference" && string.IsNullOrWhiteSpace(req.File)) fileName = "preferences.md";
        else if (string.IsNullOrWhiteSpace(req.File)) fileName = ContextStore.ScopeFile;
        else
        {
            fileName = req.File.Trim();
            if (fileName.IndexOfAny(['/', '\\']) >= 0 || fileName.Contains(".."))
                return new(false, "file must be a plain file name inside the scope (e.g. \"vehicles\"). Use scope for folders.");
            if (!fileName.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) fileName += ".md";
        }
        if (scope.Length == 0 && fileName is ContextStore.GeneratedContext or ContextStore.GeneratedExport or ContextStore.HowItWorks)
            return new(false, $"{fileName} is generated. Save to a scope file instead.");

        var rel = (scope.Length == 0 ? "" : scope + "/") + fileName;
        if (!_store.IsAllowed(rel)) return new(false, $"This app is not allowed to write to '{rel}'.");
        var full = _store.FullPath(rel)!;

        // ---- load or create ----
        MdDoc doc;
        var isNew = !File.Exists(full);
        if (isNew)
        {
            if (kind != "variable" && string.IsNullOrWhiteSpace(req.Description))
                return new(false, $"'{rel}' doesn't exist yet. Pass a one-line description to create it.");
            doc = new MdDoc();
            doc.Meta["description"] = kind == "variable" ? "Machine-specific values for this scope" : req.Description!.Trim();
            doc.Body = "\n";
        }
        else
        {
            doc = MdDoc.Parse(File.ReadAllText(full));
            if (!string.IsNullOrWhiteSpace(req.Description)) doc.Meta["description"] = req.Description.Trim();
        }

        // ---- edit ----
        var edit = kind == "variable" ? EditVariable(doc, req) : EditLine(doc, req, kind);
        if (!edit.Ok) return new(false, edit.Message, rel);
        if (edit.Message == "unchanged") return new(true, "Already saved; nothing changed.", rel);

        FileUtil.WriteAtomic(full, doc.Render());
        _store.Reindex();

        var summary = Shorten(string.IsNullOrWhiteSpace(req.Text) ? $"remove {req.Replaces}" : req.Text);
        var commit = git.Commit($"{(scope.Length == 0 ? "root" : scope)}: {summary}", _client,
            [rel, ContextStore.GeneratedContext]);
        var push = commit.Ok ? git.Push() : (false, "skipped");

        var msg = new StringBuilder($"Saved to {rel} ({edit.Message}).");
        var length = (req.Text ?? "").Trim().Length + (string.IsNullOrWhiteSpace(req.Why) ? 0 : req.Why.Trim().Length + 3);
        if (kind != "variable" && length > SoftLimit)
            msg.Append($" Note: {length} characters. Saved anyway; keep entries short when you can.");
        if (!pull.Ok) msg.Append(" Warning: ").Append(pull.Message);
        if (!commit.Ok) msg.Append(" Warning: ").Append(commit.Message);
        else if (!push.Item1) msg.Append(" Warning: ").Append(push.Item2);
        return new(true, msg.ToString(), rel);
    }

    /// <summary>Format: "- [kind] text — why". Matching for replace/duplicates ignores the "- [kind] " prefix.</summary>
    public static string FormatEntry(string kind, string text, string? why)
    {
        text = Clean(text);
        var line = $"- [{kind}] {text}";
        if (!string.IsNullOrWhiteSpace(why)) line += " — " + why.Trim().Replace('\n', ' ');
        return line;
    }

    private static (bool Ok, string Message) EditLine(MdDoc doc, SaveRequest req, string kind)
    {
        var lines = doc.Body.Split('\n').ToList();
        var text = Clean(req.Text ?? "");
        if (text.Contains('\n')) return (false, "Save one entry per call, on one line.");

        if (!string.IsNullOrWhiteSpace(req.Replaces))
        {
            var target = Clean(req.Replaces);
            var idx = FindLine(lines, target);
            if (idx < 0) return (false, $"Line to replace not found: \"{req.Replaces}\". The file may have changed; read it again.");
            if (text.Length == 0) { lines.RemoveAt(idx); doc.Body = string.Join('\n', lines); return (true, "removed"); }
            lines[idx] = FormatEntry(kind, text, req.Why);
            doc.Body = string.Join('\n', lines);
            return (true, "replaced");
        }

        if (text.Length == 0) return (false, "Nothing to save.");
        var entry = FormatEntry(kind, text, req.Why);
        if (lines.Any(l => Clean(l).Equals(Clean(entry), StringComparison.OrdinalIgnoreCase))) return (true, "unchanged");

        doc.Body = AppendLine(doc.Body, entry);
        return (true, "added");
    }

    /// <summary>Find a line by full text, by text without its why, or by the start of its text.</summary>
    private static int FindLine(List<string> lines, string target)
    {
        int Find(Func<string, bool> match) => lines.FindIndex(l => l.TrimStart().StartsWith("- ") && match(Clean(l)));
        var i = Find(c => c.Equals(target, StringComparison.OrdinalIgnoreCase));
        if (i < 0) i = Find(c => WithoutWhy(c).Equals(target, StringComparison.OrdinalIgnoreCase));
        if (i < 0 && target.Length >= 12)
        {
            var hits = lines.Select((l, n) => (l, n)).Where(x => x.l.TrimStart().StartsWith("- ")
                && Clean(x.l).StartsWith(target, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 1) i = hits[0].n;
        }
        return i;
    }

    private static string WithoutWhy(string cleaned)
    {
        var i = cleaned.IndexOf(" — ", StringComparison.Ordinal);
        return i < 0 ? cleaned : cleaned[..i];
    }

    private static (bool Ok, string Message) EditVariable(MdDoc doc, SaveRequest req)
    {
        var key = (req.Key ?? req.Replaces ?? "").Trim();
        if (key.Length == 0 || key.Contains(' ')) return (false, "A variable needs a key without spaces.");
        var value = (req.Text ?? "").Trim();
        var lines = doc.Body.Split('\n').ToList();
        var idx = lines.FindIndex(l =>
        {
            var t = l.Trim();
            if (t.StartsWith("- ")) t = t[2..];
            return t.StartsWith(key + ":", StringComparison.OrdinalIgnoreCase);
        });
        if (idx >= 0)
        {
            if (value.Length == 0) lines.RemoveAt(idx);
            else lines[idx] = $"{key}: {value}";
            doc.Body = string.Join('\n', lines);
            return (true, value.Length == 0 ? "variable removed" : "variable updated");
        }
        if (value.Length == 0) return (false, $"Variable '{key}' not found.");
        doc.Body = AppendLine(doc.Body, $"{key}: {value}");
        return (true, "variable added");
    }

    private static string AppendLine(string body, string line)
    {
        var trimmed = body.TrimEnd('\n');
        return (trimmed.Length > 0 ? trimmed + "\n" : "") + line + "\n";
    }

    /// <summary>Strip leading "- " and a "[kind] " tag.</summary>
    public static string Clean(string line)
    {
        var t = line.Trim();
        if (t.StartsWith("- ")) t = t[2..].Trim();
        if (t.StartsWith('['))
        {
            var close = t.IndexOf("] ", StringComparison.Ordinal);
            if (close > 1 && close < 16 && t[1..close].All(char.IsLetter)) t = t[(close + 2)..].Trim();
        }
        return t;
    }

    private static string Shorten(string s)
    {
        s = s.Replace('\n', ' ').Trim();
        return s.Length <= 72 ? s : s[..69] + "...";
    }
}
