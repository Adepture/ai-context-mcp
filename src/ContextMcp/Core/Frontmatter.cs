namespace ContextMcp.Core;

/// <summary>Minimal frontmatter: a leading "---" block of "key: value" lines.</summary>
public sealed class MdDoc
{
    public Dictionary<string, string> Meta { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string Body { get; set; } = "";

    public string? Description => Meta.TryGetValue("description", out var d) ? d : null;

    public static MdDoc Parse(string text)
    {
        var doc = new MdDoc();
        text = FileUtil.Normalize(text);
        if (!text.StartsWith("---\n")) { doc.Body = text; return doc; }

        var end = text.IndexOf("\n---", 4, StringComparison.Ordinal);
        if (end < 0) { doc.Body = text; return doc; }

        foreach (var line in text[4..end].Split('\n'))
        {
            var i = line.IndexOf(':');
            if (i <= 0) continue;
            doc.Meta[line[..i].Trim()] = Unquote(line[(i + 1)..].Trim());
        }

        var after = end + 4;
        if (after < text.Length && text[after] == '\n') after++;
        doc.Body = after < text.Length ? text[after..] : "";
        return doc;
    }

    public string Render()
    {
        if (Meta.Count == 0) return Body;
        var lines = Meta.Select(kv => $"{kv.Key}: {kv.Value}");
        return "---\n" + string.Join("\n", lines) + "\n---\n" + Body;
    }

    private static string Unquote(string v) =>
        v.Length >= 2 && ((v[0] == '"' && v[^1] == '"') || (v[0] == '\'' && v[^1] == '\'')) ? v[1..^1] : v;
}

public static class Vars
{
    /// <summary>Parse "key: value" or "- key: value" lines, ignoring frontmatter and comments.</summary>
    public static Dictionary<string, string> Parse(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in MdDoc.Parse(text).Body.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("- ")) line = line[2..].Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var i = line.IndexOf(':');
            if (i <= 0) continue;
            var key = line[..i].Trim();
            if (key.Contains(' ')) continue;
            result[key] = line[(i + 1)..].Trim();
        }
        return result;
    }

    /// <summary>Replace {key} with values (a few passes for nested refs). Returns unresolved keys.</summary>
    public static string Substitute(string text, IReadOnlyDictionary<string, string> vars, ISet<string>? missing = null)
    {
        for (var pass = 0; pass < 5; pass++)
        {
            var changed = false;
            var sb = new System.Text.StringBuilder();
            var i = 0;
            while (i < text.Length)
            {
                var open = text.IndexOf('{', i);
                if (open < 0) { sb.Append(text, i, text.Length - i); break; }
                var close = text.IndexOf('}', open + 1);
                if (close < 0) { sb.Append(text, i, text.Length - i); break; }
                var key = text[(open + 1)..close];
                sb.Append(text, i, open - i);
                if (IsVarName(key) && vars.TryGetValue(key, out var val))
                {
                    sb.Append(val);
                    changed = true;
                }
                else
                {
                    if (IsVarName(key)) missing?.Add(key);
                    sb.Append(text, open, close - open + 1);
                }
                i = close + 1;
            }
            text = sb.ToString();
            if (!changed) break;
        }
        if (missing != null)
            foreach (var k in missing.ToList())
                if (vars.ContainsKey(k)) missing.Remove(k);
        return text;
    }

    private static bool IsVarName(string s) =>
        s.Length is > 0 and < 64 && s.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.');
}
