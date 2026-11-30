using System.Text;

namespace ContextMcp.Core;

public sealed record SaveRequest
{
    public string Scope { get; init; } = "";
    /// <summary>fact | preference | decision | variable</summary>
    public string Kind { get; init; } = "fact";
    /// <summary>The fact text, decision title, or variable value. Empty with Replaces = remove.</summary>
    public string Text { get; init; } = "";
    /// <summary>Topic file name inside the scope (e.g. "vehicles"). Default: the scope file.</summary>
    public string? File { get; init; }
    /// <summary>Required when creating a new file.</summary>
    public string? Description { get; init; }
    /// <summary>Existing line text (or decision title / variable key) to replace.</summary>
    public string? Replaces { get; init; }
    public string? Key { get; init; }
    public string? Rationale { get; init; }
    public string? Alternatives { get; init; }
    public string Status { get; init; } = "approved";
}

public sealed record SaveResult(bool Ok, string Message, string? Path = null);

/// <summary>Safe writes: lock, pull, edit, atomic write, reindex, commit, push.</summary>
public sealed class Saver(ContextStore store, string client)
{
    private readonly ContextStore _store = store;
    private readonly string _client = client;

    public SaveResult Save(SaveRequest req)
    {
        var scope = ContextStore.NormalizeScope(req.Scope);
        var kind = (req.Kind ?? "fact").Trim().ToLowerInvariant();
        if (kind is not ("fact" or "preference" or "decision" or "variable"))
            return new(false, $"Unknown kind '{req.Kind}'. Use fact, preference, decision or variable.");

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
        var edit = kind switch
        {
            "decision" => EditDecision(doc, req),
            "variable" => EditVariable(doc, req),
            _ => EditLine(doc, req),
        };
        if (!edit.Ok) return new(false, edit.Message, rel);
        if (edit.Message == "unchanged") return new(true, "Already saved; nothing changed.", rel);

        FileUtil.WriteAtomic(full, doc.Render());
        _store.Reindex();

        var summary = Shorten(string.IsNullOrWhiteSpace(req.Text) ? $"remove {req.Replaces}" : req.Text);
        var commit = git.Commit($"{(scope.Length == 0 ? "root" : scope)}: {summary}", _client,
            [rel, ContextStore.GeneratedContext]);
        var push = commit.Ok ? git.Push() : (false, "skipped");

        var msg = new StringBuilder($"Saved to {rel} ({edit.Message}).");
        if (!pull.Ok) msg.Append(" Warning: ").Append(pull.Message);
        if (!commit.Ok) msg.Append(" Warning: ").Append(commit.Message);
        else if (!push.Item1) msg.Append(" Warning: ").Append(push.Item2);
        return new(true, msg.ToString(), rel);
    }

    private static (bool Ok, string Message) EditLine(MdDoc doc, SaveRequest req)
    {
        var lines = doc.Body.Split('\n').ToList();
        var text = (req.Text ?? "").Trim();
        if (text.StartsWith("- ")) text = text[2..].Trim();
        if (text.Contains('\n')) return (false, "Save one fact per call (no line breaks).");

        if (!string.IsNullOrWhiteSpace(req.Replaces))
        {
            var target = Clean(req.Replaces);
            var idx = lines.FindIndex(l => Clean(l).Equals(target, StringComparison.Ordinal));
            if (idx < 0) idx = lines.FindIndex(l => Clean(l).Equals(target, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return (false, $"Line to replace not found: \"{req.Replaces}\". The file may have changed; read it again.");
            if (text.Length == 0) { lines.RemoveAt(idx); doc.Body = string.Join('\n', lines); return (true, "removed"); }
            lines[idx] = "- " + text;
            doc.Body = string.Join('\n', lines);
            return (true, "replaced");
        }

        if (text.Length == 0) return (false, "Nothing to save.");
        if (lines.Any(l => Clean(l).Equals(text, StringComparison.OrdinalIgnoreCase))) return (true, "unchanged");

        doc.Body = AppendLine(doc.Body, "- " + text);
        return (true, "added");
    }

    private (bool Ok, string Message) EditDecision(MdDoc doc, SaveRequest req)
    {
        var title = (req.Text ?? "").Trim();
        if (title.Length == 0) return (false, "A decision needs a title (text).");

        var block = new StringBuilder($"## Decision: {title}\n- status: {req.Status}\n");
        if (!string.IsNullOrWhiteSpace(req.Rationale)) block.Append("- rationale: ").Append(req.Rationale.Trim()).Append('\n');
        if (!string.IsNullOrWhiteSpace(req.Alternatives)) block.Append("- alternatives: ").Append(req.Alternatives.Trim()).Append('\n');
        block.Append("- source: ").Append(_client).Append(", approved by user").Append('\n');
        block.Append("- date: ").Append(DateTime.Now.ToString("yyyy-MM-dd")).Append('\n');

        var lines = doc.Body.Split('\n').ToList();
        var find = string.IsNullOrWhiteSpace(req.Replaces) ? title : req.Replaces.Trim();
        var start = lines.FindIndex(l => l.Trim().Equals("## Decision: " + find, StringComparison.OrdinalIgnoreCase));
        if (start >= 0)
        {
            var end = start + 1;
            while (end < lines.Count && !lines[end].StartsWith("## ")) end++;
            while (end > start + 1 && lines[end - 1].Trim().Length == 0) end--;
            lines.RemoveRange(start, end - start);
            lines.Insert(start, block.ToString().TrimEnd('\n'));
            doc.Body = string.Join('\n', lines);
            return (true, "decision updated");
        }
        if (!string.IsNullOrWhiteSpace(req.Replaces)) return (false, $"Decision \"{req.Replaces}\" not found.");

        var body = doc.Body.TrimEnd('\n');
        doc.Body = (body.Length > 0 ? body + "\n\n" : "") + block;
        return (true, "decision added");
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

    private static string Clean(string line)
    {
        var t = line.Trim();
        if (t.StartsWith("- ")) t = t[2..].Trim();
        return t;
    }

    private static string Shorten(string s)
    {
        s = s.Replace('\n', ' ').Trim();
        return s.Length <= 72 ? s : s[..69] + "...";
    }
}
