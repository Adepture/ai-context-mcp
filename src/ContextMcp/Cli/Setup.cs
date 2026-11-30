using System.Reflection;
using ContextMcp.Core;

namespace ContextMcp.Cli;

public static class Setup
{
    public static string Version =>
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0]
        ?? "0.0.0";

    /// <summary>Copy the running app to the per-user install dir and record it in the machine config.</summary>
    public static string Install(bool quiet = false)
    {
        var src = AppContext.BaseDirectory;
        var dst = MachineConfig.InstallDir;
        var exeName = Os.IsWindows ? "contextmcp.exe" : "contextmcp";
        var target = Path.Combine(dst, exeName);

        if (!Path.GetFullPath(src).TrimEnd(Path.DirectorySeparatorChar)
                .Equals(Path.GetFullPath(dst).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(dst);
            foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(src, file);
                var to = Path.Combine(dst, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                try { File.Copy(file, to, overwrite: true); }
                catch (IOException) when (File.Exists(to))
                {
                    // binary in use by a running app: rename the old one out of the way (works on Windows too)
                    var old = to + ".old";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(to, old);
                    File.Copy(file, to);
                }
            }
            if (!OperatingSystem.IsWindows() && File.Exists(target))
                File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }

        var cfg = MachineConfig.Load() ?? new MachineConfig();
        cfg.Binary = target;
        cfg.Version = Version;
        cfg.Save();
        if (!quiet) Console.WriteLine($"Installed contextmcp {Version} to {target}");
        return target;
    }

    public sealed record Options
    {
        public string Root { get; init; } = Os.DefaultContextRoot;
        public string Name { get; init; } = "";
        public string About { get; init; } = "";
        public List<(string Path, string Description)> Scopes { get; init; } = new();
        public bool Git { get; init; } = true;
        public bool IncludePrivateInGit { get; init; }
        public string? Remote { get; init; }
        public bool Force { get; init; }
    }

    public static int Run(Options o)
    {
        var root = Path.GetFullPath(Os.ExpandHome(o.Root));
        var existing = MachineConfig.Load();
        if (!o.Force && existing?.ContextRoot is { } er && File.Exists(Path.Combine(er, ContextStore.ScopeFile)))
        {
            Console.Error.WriteLine($"ContextMcp is already set up at {er}. Use `contextmcp connect --app <name>` to add an app, or pass --force to create another store.");
            return 2;
        }
        if (!o.Force && File.Exists(Path.Combine(root, ContextStore.ScopeFile)))
        {
            Console.Error.WriteLine($"{root} already contains a context store. Registering it instead of creating a new one.");
            RegisterRoot(root);
            return 0;
        }
        if (o.Name.Trim().Length == 0)
        {
            Console.Error.WriteLine("--name is required.");
            return 1;
        }

        Directory.CreateDirectory(root);
        var today = DateTime.Now.ToString("yyyy-MM-dd");

        Write(root, ContextStore.ScopeFile, "---\nroot: true\ndescription: Context root — global rules for all scopes\n---\n");
        Write(root, ContextStore.HowItWorks, Res.Get("HOW-IT-WORKS.md"));
        Write(root, ContextStore.LocalVars, "---\ndescription: Machine-specific values (not shared)\n---\n");

        Write(root, "Me/" + ContextStore.ScopeFile, "---\ndescription: About the user — always relevant\n---\n");
        Write(root, "Me/profile.md",
            $"---\ndescription: Who {o.Name.Trim()} is — name, role, background\n---\n- Name: {o.Name.Trim()}\n"
            + (o.About.Trim().Length > 0 ? $"- {o.About.Trim()}\n" : ""));
        Write(root, "Me/preferences.md", "---\ndescription: How the user wants AI to work with them — style, format, rules\n---\n");

        foreach (var (path, desc) in o.Scopes)
        {
            var scope = ContextStore.NormalizeScope(path);
            if (scope.Length == 0) continue;
            Write(root, scope + "/" + ContextStore.ScopeFile, $"---\ndescription: {desc.Trim()}\n---\n");
        }

        var gitignore = "# ContextMcp\n**/_shared/\n*.kdbx\n*.keyx\n.contextmcp/\nEXPORT.md\n*.tmp\nvariables.local.md\n"
            + (o.IncludePrivateInGit ? "" : "*.private.md\n");
        Write(root, ".gitignore", gitignore);
        Write(root, ".gitattributes", "# Concurrent additions from different agents merge instead of conflicting\n*.md merge=union\n");

        var store = new ContextStore(root);
        store.Reindex();

        if (o.Git)
        {
            var git = new Git(root);
            if (!git.IsRepo)
            {
                var init = git.Init();
                if (!init.Ok) Console.Error.WriteLine("git init failed: " + init.StdErr.Trim());
            }
            if (git.IsRepo)
            {
                git.Commit("Initial context", "contextmcp-setup");
                if (!string.IsNullOrWhiteSpace(o.Remote))
                {
                    git.Run("remote", "add", "origin", o.Remote.Trim());
                    var push = git.Push();
                    if (!push.Ok) Console.Error.WriteLine("Remote added, but the first push failed: " + push.Message);
                }
            }
        }

        RegisterRoot(root);
        Install(quiet: true);

        Console.WriteLine($"Created context store at {root}");
        Console.WriteLine($"Installed contextmcp {Version} to {MachineConfig.Load()!.Binary}");
        Console.WriteLine("Next: contextmcp connect --app <claude-desktop|claude-code|cursor|vscode|grok>");
        return 0;
    }

    private static void RegisterRoot(string root)
    {
        var cfg = MachineConfig.Load() ?? new MachineConfig();
        cfg.ContextRoot = root;
        cfg.Version ??= Version;
        cfg.Save();
    }

    private static void Write(string root, string rel, string content)
    {
        var full = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(full)) return; // never overwrite user files
        FileUtil.WriteAtomic(full, content);
    }
}
