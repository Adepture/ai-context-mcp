namespace ContextMcp.Core;

/// <summary>Thin wrapper over the git CLI.</summary>
public sealed class Git(string root)
{
    public string Root { get; } = root;

    public ProcResult Run(params string[] args) => Proc.Run("git", args, Root, timeoutMs: 60000);

    public bool IsRepo => Directory.Exists(Path.Combine(Root, ".git"));

    public bool HasRemote => IsRepo && Run("remote").StdOut.Trim().Length > 0;

    public bool HasUpstream => IsRepo && Run("rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}").Ok;

    public ProcResult Init()
    {
        var r = Run("init", "-b", "main");
        if (!r.Ok) r = Run("init"); // older git without -b
        return r;
    }

    /// <summary>Pull with rebase; on conflict, abort and report (never leaves the repo mid-rebase).</summary>
    public (bool Ok, string Message) Pull()
    {
        if (!HasUpstream) return (true, "no upstream");
        var r = Run("pull", "--rebase", "--autostash", "-q");
        if (r.Ok) return (true, "pulled");
        Run("rebase", "--abort");
        return (false, "pull failed: " + (r.StdErr + r.StdOut).Trim());
    }

    /// <summary>Commit the given paths (or all changes) with an author that identifies the app.</summary>
    public (bool Ok, string Message) Commit(string message, string client, IEnumerable<string>? paths = null)
    {
        if (!IsRepo) return (true, "not a git repo");
        var list = paths?.Where(p => !Run("check-ignore", "-q", "--", p).Ok).ToList();
        if (list is { Count: 0 }) return (true, "nothing to commit (ignored files)");
        var add = list == null ? Run("add", "-A") : Run(["add", "--", .. list]);
        if (!add.Ok) return (false, "git add failed: " + add.StdErr.Trim());

        if (Run("diff", "--cached", "--quiet").Ok) return (true, "nothing to commit");

        var author = $"{client} <{Slug(client)}@contextmcp.local>";
        var r = Run("-c", "user.name=" + client, "-c", "user.email=" + Slug(client) + "@contextmcp.local",
            "commit", "-q", "-m", message, "--author", author);
        return r.Ok ? (true, "committed") : (false, "commit failed: " + (r.StdErr + r.StdOut).Trim());
    }

    /// <summary>Push, rebasing onto the remote and retrying if someone else pushed first.</summary>
    public (bool Ok, string Message) Push(int attempts = 3)
    {
        if (!HasUpstream)
        {
            if (!HasRemote) return (true, "no remote");
            var first = Run("push", "-u", "origin", "HEAD", "-q");
            return first.Ok ? (true, "pushed") : (false, "push failed: " + first.StdErr.Trim());
        }
        for (var i = 0; i < attempts; i++)
        {
            var r = Run("push", "-q");
            if (r.Ok) return (true, "pushed");
            var pull = Pull();
            if (!pull.Ok) return (false, pull.Message);
            Thread.Sleep(200 * (i + 1));
        }
        return (false, "push failed after retries");
    }

    private static string Slug(string s)
    {
        var chars = s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray();
        var slug = new string(chars).Trim('-');
        return slug.Length > 0 ? slug : "agent";
    }
}
