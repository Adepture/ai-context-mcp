using System.Diagnostics;
using System.Reflection;
using System.Text;

namespace ContextMcp.Core;

public static class Os
{
    public static bool IsWindows => OperatingSystem.IsWindows();
    public static bool IsMac => OperatingSystem.IsMacOS();

    /// <summary>CONTEXTMCP_HOME overrides the home folder (tests). App config locations derive from it.</summary>
    private static string? FakeHome => Environment.GetEnvironmentVariable("CONTEXTMCP_HOME") is { Length: > 0 } h ? h : null;

    public static string Home => FakeHome ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Per-user config dir: %APPDATA% / ~/Library/Application Support / ~/.config</summary>
    public static string ConfigDir =>
        IsWindows ? (FakeHome is { } fh ? Path.Combine(fh, "AppData", "Roaming") : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData))
        : IsMac ? Path.Combine(Home, "Library", "Application Support")
        : FakeHome == null && Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x ? x : Path.Combine(Home, ".config");

    /// <summary>Per-user data dir for binaries: %LOCALAPPDATA% / ~/Library/Application Support / ~/.local/share</summary>
    public static string DataDir =>
        IsWindows ? (FakeHome is { } fh ? Path.Combine(fh, "AppData", "Local") : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
        : IsMac ? Path.Combine(Home, "Library", "Application Support")
        : FakeHome == null && Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } x ? x : Path.Combine(Home, ".local", "share");

    public static string DefaultContextRoot => IsWindows ? @"C:\Context" : Path.Combine(Home, "Context");

    public static string ExpandHome(string path) =>
        path.StartsWith("~/") || path == "~" ? Path.Combine(Home, path.Length > 2 ? path[2..] : "") : path;
}

public static class Res
{
    public static string Get(string name)
    {
        var asm = Assembly.GetExecutingAssembly();
        using var s = asm.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"Missing resource {name}");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }
}

public sealed record ProcResult(int ExitCode, string StdOut, string StdErr)
{
    public bool Ok => ExitCode == 0;
}

public static class Proc
{
    /// <summary>
    /// On Windows, find a bare command on PATH using PATHEXT (in PATH order), so npm-style
    /// shims like claude.cmd are found. .cmd/.bat files are run through cmd.exe.
    /// </summary>
    private static (string File, List<string> Prefix) Resolve(string file)
    {
        if (!OperatingSystem.IsWindows() || Path.IsPathRooted(file) || file.Contains('\\') || file.Contains('/') || Path.HasExtension(file))
            return (file, new List<string>());

        var exts = (Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD")
            .Split(';', StringSplitOptions.RemoveEmptyEntries);
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var ext in exts)
            {
                string candidate;
                try { candidate = Path.Combine(dir.Trim('"'), file + ext); } catch { continue; }
                if (!File.Exists(candidate)) continue;
                if (ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase) || ext.Equals(".bat", StringComparison.OrdinalIgnoreCase))
                    return ("cmd.exe", new List<string> { "/d", "/s", "/c", candidate });
                return (candidate, new List<string>());
            }
        }
        return (file, new List<string>());
    }

    public static ProcResult Run(string file, IEnumerable<string> args, string? workDir = null, int timeoutMs = 60000, string? stdin = null)
    {
        var (exe, prefix) = Resolve(file);
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // Always redirect stdin: otherwise the child inherits the MCP server's stdin pipe and, on
            // Windows, can block on it or swallow protocol bytes.
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (workDir != null) psi.WorkingDirectory = workDir;
        if (exe == "cmd.exe" && prefix.Count == 4)
        {
            // cmd /s /c strips one outer pair of quotes, so wrap the whole command line once.
            var line = string.Join(' ', new[] { prefix[3] }.Concat(args).Select(CmdQuote));
            psi.Arguments = $"/d /s /c \"{line}\"";
        }
        else
        {
            foreach (var a in prefix.Concat(args)) psi.ArgumentList.Add(a);
        }
        // never let a child process prompt interactively
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";

        Process p;
        try { p = Process.Start(psi)!; }
        catch (Exception ex) { return new ProcResult(-1, "", ex.Message); }

        using (p)
        {
            if (stdin != null) p.StandardInput.Write(stdin);
            p.StandardInput.Close();
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch { }
                return new ProcResult(-2, "", $"{file} timed out");
            }
            return new ProcResult(p.ExitCode, outTask.Result, errTask.Result);
        }
    }

    private static string CmdQuote(string a) =>
        a.Length > 0 && a.IndexOfAny([' ', '\t', '&', '|', '<', '>', '^', '(', ')', '"']) < 0 ? a : "\"" + a.Replace("\"", "\"\"") + "\"";

    public static bool Exists(string file) => Run(file, ["--version"], timeoutMs: 15000).Ok;
}

public static class FileUtil
{
    /// <summary>Write via temp file + rename so readers never see a partial file.</summary>
    public static void WriteAtomic(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(false));
        // On Windows a concurrent reader can briefly block the rename; retry.
        for (var attempt = 0; ; attempt++)
        {
            try { File.Move(tmp, path, overwrite: true); return; }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 20)
            {
                Thread.Sleep(25 * (attempt + 1));
            }
            catch
            {
                try { File.Delete(tmp); } catch { }
                throw;
            }
        }
    }

    public static string Normalize(string text) => text.Replace("\r\n", "\n");

    /// <summary>Forward-slash relative path.</summary>
    public static string Rel(string root, string full) =>
        Path.GetRelativePath(root, full).Replace('\\', '/');
}

/// <summary>Cross-process lock on a file in the context root.</summary>
public sealed class StoreLock : IDisposable
{
    private readonly FileStream _fs;

    private StoreLock(FileStream fs) => _fs = fs;

    public static StoreLock Acquire(string root, int timeoutMs = 15000)
    {
        var dir = Path.Combine(root, ".contextmcp");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "lock");
        var sw = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                return new StoreLock(fs);
            }
            catch (IOException) when (sw.ElapsedMilliseconds < timeoutMs)
            {
                Thread.Sleep(50 + Random.Shared.Next(100));
            }
        }
    }

    public void Dispose() => _fs.Dispose();
}
