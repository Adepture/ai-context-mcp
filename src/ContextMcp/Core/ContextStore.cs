using System.Text;

namespace ContextMcp.Core;

public sealed record IndexEntry(string Path, string Scope, string Description, bool Private, bool Shared);

public sealed record ResolvedContext(
    string Scope,
    IReadOnlyList<string> Chain,
    string Preferences,
    string Profile,
    IReadOnlyList<IndexEntry> Index,
    string Merged,
    IReadOnlyDictionary<string, string> Variables,
    IReadOnlyCollection<string> MissingVariables);

/// <summary>Reads the context folder: scopes, resolution, index and generated files.</summary>
public sealed class ContextStore
{
    public const string ScopeFile = "scope.md";
    public const string SharedDir = "_shared";
    public const string GeneratedContext = "CONTEXT.md";
    public const string GeneratedExport = "EXPORT.md";
    public const string HowItWorks = "HOW-IT-WORKS.md";
    public const string LocalVars = "variables.local.md";
    public const string SharedVars = "variables.md";

    private static readonly HashSet<string> Generated = new(StringComparer.OrdinalIgnoreCase)
        { GeneratedContext, GeneratedExport, HowItWorks };

    public string Root { get; }

    /// <summary>Scope allowlist (null = everything). Root scope.md is always readable.</summary>
    public IReadOnlyList<string>? AllowedScopes { get; }

    public ContextStore(string root, IReadOnlyList<string>? allowedScopes = null)
    {
        Root = Path.GetFullPath(root);
        AllowedScopes = allowedScopes is { Count: > 0 }
            ? allowedScopes.Select(NormalizeScope).ToList()
            : null;
    }

    public static string NormalizeScope(string? scope) =>
        (scope ?? "").Replace('\\', '/').Trim().Trim('/');

    public static bool IsPrivate(string path) => path.EndsWith(".private.md", StringComparison.OrdinalIgnoreCase);

    public bool IsValidRoot() => File.Exists(Path.Combine(Root, ScopeFile));

    // ---------- access control ----------

    public bool IsAllowed(string relPath)
    {
        relPath = NormalizeScope(relPath);
        if (AllowedScopes == null) return true;
        if (!relPath.Contains('/')) return true; // root-level files (scope.md, CONTEXT.md, HOW-IT-WORKS.md)
        return AllowedScopes.Any(s => relPath.Equals(s, StringComparison.OrdinalIgnoreCase)
            || relPath.StartsWith(s + "/", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Resolve a relative path inside the root; null if it escapes the root.</summary>
    public string? FullPath(string relPath)
    {
        var full = Path.GetFullPath(Path.Combine(Root, NormalizeScope(relPath)));
        var rootWithSep = Root.EndsWith(Path.DirectorySeparatorChar) ? Root : Root + Path.DirectorySeparatorChar;
        return full.StartsWith(rootWithSep, Os.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) || full == Root
            ? full : null;
    }

    // ---------- scopes ----------

    public bool IsScope(string scope)
    {
        var full = FullPath(scope);
        return full != null && File.Exists(Path.Combine(full, ScopeFile));
    }

    /// <summary>All scopes (folders with scope.md), excluding _shared and dot folders.</summary>
    public List<string> AllScopes()
    {
        var result = new List<string>();
        foreach (var file in EnumerateMarkdown())
        {
            if (!Path.GetFileName(file).Equals(ScopeFile, StringComparison.OrdinalIgnoreCase)) continue;
            var rel = FileUtil.Rel(Root, Path.GetDirectoryName(file)!);
            if (rel == ".") rel = "";
            if (rel.Split('/').Contains(SharedDir)) continue;
            result.Add(rel);
        }
        return result.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Scopes from root to the given scope, skipping grouping folders.</summary>
    public List<string> Chain(string scope)
    {
        scope = NormalizeScope(scope);
        var chain = new List<string> { "" };
        if (scope.Length == 0) return chain;
        var parts = scope.Split('/');
        for (var i = 1; i <= parts.Length; i++)
        {
            var s = string.Join('/', parts[..i]);
            if (IsScope(s)) chain.Add(s);
        }
        return chain;
    }

    // ---------- files ----------

    public IEnumerable<string> EnumerateMarkdown()
    {
        if (!Directory.Exists(Root)) yield break;
        var stack = new Stack<string>();
        stack.Push(Root);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                var name = Path.GetFileName(sub);
                if (name.StartsWith('.') || name is "node_modules" or "bin" or "obj") continue;
                stack.Push(sub);
            }
            foreach (var f in Directory.EnumerateFiles(dir, "*.md")) yield return f;
        }
    }

    public string ReadText(string relPath)
    {
        var full = FullPath(relPath) ?? throw new ArgumentException("Path is outside the context root.");
        return File.Exists(full) ? FileUtil.Normalize(File.ReadAllText(full)) : "";
    }

    /// <summary>Owning scope of a file: nearest ancestor folder with scope.md (outside _shared).</summary>
    public string ScopeOf(string relPath)
    {
        var parts = NormalizeScope(relPath).Split('/').ToList();
        parts.RemoveAt(parts.Count - 1);
        while (parts.Count > 0 && parts[^1].Equals(SharedDir, StringComparison.OrdinalIgnoreCase)) parts.RemoveAt(parts.Count - 1);
        while (parts.Count > 0)
        {
            var s = string.Join('/', parts);
            if (IsScope(s)) return s;
            parts.RemoveAt(parts.Count - 1);
        }
        return "";
    }

    // ---------- index ----------

    public List<IndexEntry> BuildIndex()
    {
        var entries = new List<IndexEntry>();
        foreach (var file in EnumerateMarkdown())
        {
            var rel = FileUtil.Rel(Root, file);
            var name = Path.GetFileName(file);
            if (!rel.Contains('/') && Generated.Contains(name)) continue;
            if (name.Equals(LocalVars, StringComparison.OrdinalIgnoreCase)) continue;
            if (!IsAllowed(rel)) continue;

            var priv = IsPrivate(rel);
            string desc;
            try { desc = MdDoc.Parse(File.ReadAllText(file)).Description ?? ""; }
            catch { desc = ""; }
            if (priv && desc.Length == 0) desc = "Private notes";

            var shared = rel.Split('/').Contains(SharedDir);
            entries.Add(new IndexEntry(rel, ScopeOf(rel), desc, priv, shared));
        }
        return entries.OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ---------- variables ----------

    public Dictionary<string, string> Variables(string scope)
    {
        var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["contextRoot"] = Root.Replace('\\', '/'),
        };
        foreach (var s in Chain(scope))
        {
            var prefix = s.Length == 0 ? "" : s + "/";
            foreach (var kv in Vars.Parse(ReadText(prefix + SharedDir + "/" + SharedVars))) vars[kv.Key] = kv.Value;
            foreach (var kv in Vars.Parse(ReadText(prefix + LocalVars))) vars[kv.Key] = kv.Value;
        }
        // resolve values that reference other values
        foreach (var k in vars.Keys.ToList()) vars[k] = Vars.Substitute(vars[k], vars);
        return vars;
    }

    // ---------- resolution ----------

    public ResolvedContext Resolve(string? scope)
    {
        var s = NormalizeScope(scope);
        if (s.Length > 0 && !IsScope(s))
            throw new ArgumentException($"'{s}' is not a scope (no {ScopeFile}). Known scopes: {string.Join(", ", AllScopes().Where(x => x.Length > 0))}");
        if (s.Length > 0 && !IsAllowed(s + "/" + ScopeFile))
            throw new UnauthorizedAccessException($"This app is not allowed to access scope '{s}'.");

        var chain = Chain(s);
        var vars = Variables(s);
        var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var sb = new StringBuilder();
        foreach (var c in chain)
        {
            var prefix = c.Length == 0 ? "" : c + "/";
            foreach (var rel in new[] { prefix + SharedDir + "/" + ScopeFile, prefix + ScopeFile })
            {
                if (!IsAllowed(rel)) continue;
                var text = ReadText(rel);
                if (text.Length == 0) continue;
                var body = MdDoc.Parse(text).Body.Trim();
                if (body.Length == 0) continue;
                sb.Append("## ").Append(rel).Append('\n').Append(Vars.Substitute(body, vars, missing)).Append("\n\n");
            }
        }

        var prefs = IsAllowed("Me/preferences.md") ? MdDoc.Parse(ReadText("Me/preferences.md")).Body.Trim() : "";
        var profile = IsAllowed("Me/profile.md") ? MdDoc.Parse(ReadText("Me/profile.md")).Body.Trim() : "";

        return new ResolvedContext(s, chain, prefs, profile, BuildIndex(), sb.ToString().Trim(), vars, missing);
    }

    // ---------- generated files ----------

    public string RenderContextMd()
    {
        var full = new ContextStore(Root); // generated file always covers everything
        var r = full.Resolve("");
        var sb = new StringBuilder();
        sb.Append("<!-- Generated by ContextMcp. Edit the source files, then run `contextmcp reindex`. -->\n");
        sb.Append("# Context\n\nRead `HOW-IT-WORKS.md` for the rules. Read files from the index when a topic comes up.\n\n");
        sb.Append("## Preferences\n\n").Append(r.Preferences.Length > 0 ? r.Preferences : "_None yet._").Append("\n\n");
        sb.Append("## Profile\n\n").Append(r.Profile.Length > 0 ? r.Profile : "_None yet._").Append("\n\n");
        sb.Append("## Index\n\n");
        foreach (var e in r.Index)
        {
            var tags = new List<string>();
            if (e.Private) tags.Add("private: ask before reading");
            if (e.Shared) tags.Add("shared: read-only");
            var tag = tags.Count > 0 ? $" _({string.Join("; ", tags)})_" : "";
            sb.Append("- `").Append(e.Path).Append("` — ").Append(e.Description.Length > 0 ? e.Description : "(no description)").Append(tag).Append('\n');
        }
        return sb.ToString();
    }

    public string RenderExport()
    {
        var sb = new StringBuilder();
        sb.Append("# Everything I've saved about myself and my work\n\n");
        sb.Append("<!-- Generated by ContextMcp. A single-file copy of all non-private context, for pasting into any AI app. -->\n\n");
        foreach (var file in EnumerateMarkdown().OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var rel = FileUtil.Rel(Root, file);
            var name = Path.GetFileName(file);
            if (!rel.Contains('/') && Generated.Contains(name)) continue;
            if (IsPrivate(rel) || name.Equals(LocalVars, StringComparison.OrdinalIgnoreCase)) continue;
            var doc = MdDoc.Parse(File.ReadAllText(file));
            var body = doc.Body.Trim();
            if (body.Length == 0) continue;
            sb.Append("## ").Append(rel);
            if (doc.Description is { Length: > 0 } d) sb.Append(" — ").Append(d);
            sb.Append("\n\n").Append(body).Append("\n\n");
        }
        return sb.ToString();
    }

    /// <summary>Regenerate CONTEXT.md and EXPORT.md. Returns true if CONTEXT.md changed.</summary>
    public bool Reindex()
    {
        var ctxPath = Path.Combine(Root, GeneratedContext);
        var newCtx = RenderContextMd();
        var changed = !File.Exists(ctxPath) || FileUtil.Normalize(File.ReadAllText(ctxPath)) != newCtx;
        if (changed) FileUtil.WriteAtomic(ctxPath, newCtx);
        FileUtil.WriteAtomic(Path.Combine(Root, GeneratedExport), RenderExport());
        return changed;
    }

    /// <summary>True if any source file is newer than CONTEXT.md (someone edited by hand).</summary>
    public bool IndexIsStale()
    {
        var ctxPath = Path.Combine(Root, GeneratedContext);
        if (!File.Exists(ctxPath)) return true;
        var stamp = File.GetLastWriteTimeUtc(ctxPath);
        return EnumerateMarkdown().Any(f =>
            !Generated.Contains(Path.GetFileName(f)) && File.GetLastWriteTimeUtc(f) > stamp);
    }
}
