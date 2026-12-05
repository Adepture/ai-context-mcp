using ContextMcp.Cli;
using ContextMcp.Core;
using ContextMcp.Mcp;

namespace ContextMcp;

public static class Program
{
    public static async Task<int> Main(string[] argv)
    {
        var args = new Args(argv);
        var command = args.Command ?? "serve";

        try
        {
            switch (command)
            {
                case "serve":
                    return await Serve(args);

                case "guide":
                    return Guide();

                case "setup":
                    return Setup.Run(new Setup.Options
                    {
                        Root = args.Get("root") ?? Os.DefaultContextRoot,
                        Name = args.Get("name") ?? "",
                        About = args.Get("about") ?? "",
                        Scopes = args.All("scope").Select(s =>
                        {
                            var i = s.IndexOf('|');
                            return i < 0 ? (s, s) : (s[..i], s[(i + 1)..]);
                        }).ToList(),
                        Git = !args.Flag("no-git"),
                        IncludePrivateInGit = args.Flag("include-private-in-git"),
                        Remote = args.Get("remote"),
                        Force = args.Flag("force"),
                    });

                case "connect":
                    if (args.Flag("print")) return Connect.Print(args.Get("scopes"));
                    var app = args.Get("app");
                    if (app == null)
                    {
                        Console.Error.WriteLine($"--app is required: {string.Join(", ", Connect.Apps)} (or --print for any other app)");
                        return 1;
                    }
                    return Connect.Run(app, args.Get("scopes"));

                case "hook":
                    return Hook(args);

                case "bootstrap":
                    Console.WriteLine(Connect.Bootstrap());
                    return 0;

                case "status":
                    return Status();

                case "reindex":
                case "export":
                {
                    var store = new ContextStore(RootOrThrow(args));
                    using (StoreLock.Acquire(store.Root)) store.Reindex();
                    Console.WriteLine(command == "export"
                        ? Path.Combine(store.Root, ContextStore.GeneratedExport)
                        : $"Regenerated {ContextStore.GeneratedContext} and {ContextStore.GeneratedExport} in {store.Root}");
                    return 0;
                }

                case "install":
                case "update":
                    Setup.Install();
                    return 0;

                case "uninstall":
                    return Uninstall();

                case "version":
                case "--version":
                case "-v":
                    Console.WriteLine(Setup.Version);
                    return 0;

                case "help":
                case "--help":
                case "-h":
                    Console.WriteLine(Help);
                    return 0;

                default:
                    Console.Error.WriteLine($"Unknown command '{command}'.\n\n{Help}");
                    return 1;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static async Task<int> Serve(Args args)
    {
        var root = args.Get("root") ?? Environment.GetEnvironmentVariable("CONTEXTMCP_ROOT") ?? MachineConfig.Load()?.ContextRoot
                   ?? Path.Combine(Os.DefaultContextRoot);
        var scopes = args.Get("scopes")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var client = args.Get("client") ?? "mcp-client";
        var store = new ContextStore(Os.ExpandHome(root), scopes);
        await new McpServer(store, client).RunAsync();
        return 0;
    }

    private static int Guide()
    {
        var cfg = MachineConfig.Load();
        if (cfg?.ContextRoot is { } root && File.Exists(Path.Combine(root, ContextStore.ScopeFile)))
        {
            Console.WriteLine($"""
                # ContextMcp is already installed on this machine

                - Context root: {root}
                - Binary: {cfg.Binary}
                - Version: {cfg.Version}
                - Connected apps: {(cfg.ConnectedApps.Count > 0 ? string.Join(", ", cfg.ConnectedApps) : "none yet")}

                **Do not run setup.** To add the app you're running in:

                1. `contextmcp connect --app <claude-desktop|claude-code|cursor|vscode|grok>`
                   (any other app: `contextmcp connect --print` and add the entry to its MCP settings)
                2. Add the output of `contextmcp bootstrap` to the app's global instructions.
                3. Restart the app and ask "What do you know about me?" to verify.

                If this copy of contextmcp is newer than the installed one, run `contextmcp install` first to update it.
                The rules agents follow are in {Path.Combine(root, ContextStore.HowItWorks)}.
                """);
            return 0;
        }
        Console.WriteLine(Res.Get("guide.md"));
        return 0;
    }

    /// <summary>
    /// Output for an app's session-start hook (Claude Code adds stdout to the model's context).
    /// Never fails loudly: a broken hook must not block a session.
    /// </summary>
    private static int Hook(Args args)
    {
        try
        {
            var root = args.Get("root") ?? MachineConfig.Load()?.ContextRoot;
            if (root == null) return 0;
            var store = new ContextStore(root);
            if (!store.IsValidRoot()) return 0;
            if (store.IndexIsStale())
                using (StoreLock.Acquire(store.Root)) store.Reindex();

            var source = args.Get("source") ?? "startup";
            Console.WriteLine(source == "compact"
                ? "[ContextMcp] The conversation was just compacted. Settled decisions, rules and facts are saved in the context store; "
                  + "they outrank the summary. For the scope you're working in, call get_context(scope) (or read its scope.md) now."
                : "[ContextMcp] The user's shared context store is below. Follow the preferences. When the user settles something, "
                  + "save it immediately as one short line with the context server's save tool (rules: HOW-IT-WORKS.md).");
            Console.WriteLine();
            Console.WriteLine(File.ReadAllText(Path.Combine(store.Root, ContextStore.GeneratedContext)));
        }
        catch { }
        return 0;
    }

    private static int Status()
    {
        var cfg = MachineConfig.Load();
        if (cfg == null)
        {
            Console.WriteLine("ContextMcp is not set up on this machine. Run `contextmcp guide`.");
            return 1;
        }
        Console.WriteLine($"Config:         {MachineConfig.FilePath}");
        Console.WriteLine($"Context root:   {cfg.ContextRoot ?? "(none)"}");
        Console.WriteLine($"Binary:         {cfg.Binary ?? "(not installed)"}");
        Console.WriteLine($"Version:        {cfg.Version} (this copy: {Setup.Version})");
        Console.WriteLine($"Connected apps: {(cfg.ConnectedApps.Count > 0 ? string.Join(", ", cfg.ConnectedApps) : "none")}");
        if (cfg.ContextRoot != null)
        {
            var store = new ContextStore(cfg.ContextRoot);
            var git = new Git(store.Root);
            Console.WriteLine($"Scopes:         {string.Join(", ", store.AllScopes().Select(s => s.Length == 0 ? "(root)" : s))}");
            Console.WriteLine($"Git:            {(git.IsRepo ? (git.HasRemote ? "repo with remote" : "repo, no remote") : "not a repo")}");
        }
        return 0;
    }

    private static int Uninstall()
    {
        var cfg = MachineConfig.Load();
        Connect.RemoveAll();
        var root = cfg?.ContextRoot;
        if (root != null)
        {
            try { new ContextStore(root).Reindex(); } catch { }
        }
        if (File.Exists(MachineConfig.FilePath)) File.Delete(MachineConfig.FilePath);
        try
        {
            if (Directory.Exists(MachineConfig.InstallDir)) Directory.Delete(MachineConfig.InstallDir, true);
        }
        catch
        {
            Console.WriteLine($"Couldn't delete {MachineConfig.InstallDir} (it may be running). Delete it manually after closing your AI apps.");
        }
        Console.WriteLine("ContextMcp was removed. Your context files were not touched.");
        if (root != null)
            Console.WriteLine($"Everything you saved is still in {root}. A single-file copy is in {Path.Combine(root, ContextStore.GeneratedExport)}; paste it into any AI app.");
        return 0;
    }

    private static string RootOrThrow(Args args) =>
        args.Get("root") ?? MachineConfig.Load()?.ContextRoot
        ?? throw new InvalidOperationException("No context root. Pass --root or run `contextmcp setup`.");

    private const string Help = """
        contextmcp — one shared context store for every AI app

        Usage:
          contextmcp [serve] [--root <dir>] [--client <app>] [--scopes a,b]   Run the MCP server (stdio)
          contextmcp guide                                                    Setup instructions for AI agents
          contextmcp setup --root <dir> --name <name> [--about <text>]
                           [--scope "Path|description"]... [--remote <git url>]
                           [--include-private-in-git] [--no-git] [--force]
          contextmcp connect --app <claude-desktop|claude-code|cursor|vscode|grok> [--scopes a,b]
          contextmcp connect --print                                          Print a server entry for any other app
          contextmcp bootstrap                                                Prompt for an app's global instructions
          contextmcp status | reindex | export | install | update | uninstall | version
        """;
}

/// <summary>Tiny argument parser: first bare word is the command; --key value; --flag.</summary>
internal sealed class Args
{
    private readonly List<(string Key, string? Value)> _opts = new();
    public string? Command { get; }

    public Args(string[] argv)
    {
        for (var i = 0; i < argv.Length; i++)
        {
            var a = argv[i];
            if (a.StartsWith("--"))
            {
                var key = a[2..];
                string? value = null;
                var eq = key.IndexOf('=');
                if (eq >= 0) { value = key[(eq + 1)..]; key = key[..eq]; }
                else if (i + 1 < argv.Length && !argv[i + 1].StartsWith("--")) value = argv[++i];
                _opts.Add((key.ToLowerInvariant(), value));
            }
            else if (Command == null && (a.Length == 0 || a[0] != '-')) Command = a.ToLowerInvariant();
            else if (Command == null) Command = a.ToLowerInvariant();
        }
    }

    public string? Get(string key) => _opts.LastOrDefault(o => o.Key == key).Value;
    public IEnumerable<string> All(string key) => _opts.Where(o => o.Key == key && o.Value != null).Select(o => o.Value!);
    public bool Flag(string key) => _opts.Any(o => o.Key == key && (o.Value == null || o.Value is "true" or "1"));
}
