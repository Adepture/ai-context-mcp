// Dependency-free unit tests: dotnet run --project tests/ContextMcp.Tests
using ContextMcp.Core;

var failures = 0;
void Check(bool cond, string what)
{
    Console.WriteLine((cond ? "  ok   " : "  FAIL ") + what);
    if (!cond) failures++;
}

var root = Path.Combine(Path.GetTempPath(), "cmtest-" + Guid.NewGuid().ToString("N")[..8]);
void W(string rel, string text) { var p = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); }

try
{
    Console.WriteLine("frontmatter");
    var d = MdDoc.Parse("---\ndescription: \"Hello: world\"\nroot: true\n---\n- a\n");
    Check(d.Description == "Hello: world" && d.Meta["root"] == "true" && d.Body == "- a\n", "parse");
    Check(MdDoc.Parse("no frontmatter").Body == "no frontmatter", "no frontmatter");
    Check(MdDoc.Parse("---\r\ndescription: x\r\n---\r\nbody").Description == "x", "CRLF");

    Console.WriteLine("variables");
    var v = Vars.Parse("---\ndescription: v\n---\na: 1\n- b: {a}/x\n# comment\nnot a var line here: no\n");
    Check(v["a"] == "1" && v["b"] == "{a}/x" && !v.ContainsKey("not a var line here"), "parse");
    var missing = new HashSet<string>();
    Check(Vars.Substitute("{b} {zz} { json }", new Dictionary<string, string> { ["a"] = "1", ["b"] = "{a}/x" }, missing) == "1/x {zz} { json }", "substitute nested, keep unknown");
    Check(missing.SetEquals(["zz"]), "missing reported");

    Console.WriteLine("scopes");
    W("scope.md", "---\nroot: true\ndescription: r\n---\n- root fact\n");
    W("Me/scope.md", "---\ndescription: me\n---\n");
    W("Me/preferences.md", "---\ndescription: p\n---\n- be direct\n");
    W("Biz/scope.md", "---\ndescription: biz\n---\n- biz fact\n");
    W("Biz/_shared/scope.md", "---\ndescription: shared\n---\n- shared fact [locked]\n");
    W("Biz/_shared/variables.md", "share: //server/share\n");
    W("Biz/variables.local.md", "share: F:/share\nout: {share}/out\n");
    W("Biz/Apps/App1/scope.md", "---\ndescription: app\n---\n- uses {out}\n- needs {nope}\n");
    W("Biz/Apps/App1/notes.private.md", "---\ndescription: Private app notes\n---\n- hidden\n");

    var s = new ContextStore(root);
    Check(s.Chain("Biz/Apps/App1").SequenceEqual(["", "Biz", "Biz/Apps/App1"]), "chain skips grouping folder");
    Check(s.AllScopes().SequenceEqual(["", "Biz", "Biz/Apps/App1", "Me"]), "all scopes, no _shared");
    Check(s.ScopeOf("Biz/Apps/App1/notes.private.md") == "Biz/Apps/App1" && s.ScopeOf("Biz/_shared/scope.md") == "Biz", "scope of file");

    var r = s.Resolve("Biz/Apps/App1");
    var iShared = r.Merged.IndexOf("shared fact"); var iBiz = r.Merged.IndexOf("biz fact"); var iApp = r.Merged.IndexOf("uses");
    Check(r.Merged.IndexOf("root fact") < iShared && iShared < iBiz && iBiz < iApp, "merge order root → shared → local → deeper");
    Check(r.Merged.Contains("uses F:/share/out"), "local variables override shared, nested");
    Check(r.MissingVariables.SequenceEqual(["nope"]), "missing variable");
    Check(r.Preferences == "- be direct", "preferences");
    Check(!r.Merged.Contains("hidden") && r.Index.Any(e => e.Private && e.Description == "Private app notes"), "private: indexed, not merged");
    Check(s.FullPath("../x") == null && s.FullPath("Biz/../../x") == null, "path traversal");

    var restricted = new ContextStore(root, ["Biz"]);
    Check(!restricted.BuildIndex().Any(e => e.Path.StartsWith("Me/")) && restricted.IsAllowed("Biz/Apps/App1/scope.md"), "allowlist");

    Console.WriteLine("generated");
    s.Reindex();
    var ctx = File.ReadAllText(Path.Combine(root, "CONTEXT.md"));
    Check(ctx.Contains("`Biz/Apps/App1/notes.private.md`") && !ctx.Contains("hidden"), "CONTEXT.md");
    Check(!File.ReadAllText(Path.Combine(root, "EXPORT.md")).Contains("hidden"), "EXPORT.md excludes private");
    Check(!s.IndexIsStale(), "fresh index not stale");
    Thread.Sleep(20);
    W("Biz/scope.md", "---\ndescription: biz2\n---\n");
    File.SetLastWriteTimeUtc(Path.Combine(root, "Biz/scope.md"), DateTime.UtcNow.AddSeconds(5));
    Check(s.IndexIsStale(), "hand edit makes index stale");

    Console.WriteLine("saver (no git)");
    var saver = new Saver(s, "test");
    Check(saver.Save(new SaveRequest { Scope = "Biz", Text = "new fact" }).Ok, "save");
    Check(!saver.Save(new SaveRequest { Scope = "Biz/Apps", Text = "x" }).Ok, "grouping folder rejected");
    Check(!saver.Save(new SaveRequest { Scope = "Biz/_shared", Text = "x" }).Ok, "_shared rejected");
    Check(!saver.Save(new SaveRequest { Scope = "Biz", File = "../evil", Text = "x", Description = "d" }).Ok, "file traversal rejected");
    Check(saver.Save(new SaveRequest { Scope = "Biz", Replaces = "new fact", Text = "" }).Message.Contains("removed"), "remove line");

    Console.WriteLine("entries");
    Check(Saver.FormatEntry("decision", "- Mako: Vue", " not React ") == "- [decision] Mako: Vue — not React", "format entry");
    Check(Saver.Clean("- [rule] No inline SQL") == "No inline SQL" && Saver.Clean("- [x y] keep") == "[x y] keep", "clean strips kind tag only");
    Check(!saver.Save(new SaveRequest { Scope = "Biz", Kind = "opinion", Text = "x" }).Ok, "unknown kind rejected");
    var longText = new string('a', 200);
    var lr = saver.Save(new SaveRequest { Scope = "Biz", Text = longText });
    Check(lr.Ok && lr.Message.Contains("Note:"), "over the soft limit still saves, with a note");
}
finally
{
    try { Directory.Delete(root, true); } catch { }
}

Console.WriteLine(failures == 0 ? "\nPASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;
