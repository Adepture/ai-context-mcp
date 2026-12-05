# Testing

## Automated

```
dotnet build -c Release
dotnet run --project tests/ContextMcp.Tests -c Release              # unit tests
python3 tests/smoke/smoke.py src/ContextMcp/bin/Release/net10.0/contextmcp   # end to end
```

The smoke test uses a temporary home, config, install dir, context root and bare Git remote.
It covers:

- setup and second-install detection
- `connect` for Cursor, VS Code and Grok
- every MCP tool
- one-line entries (`- [kind] text — why`), replace by text, the soft length note
- Claude Code connect with a stand-in `claude` CLI, session hooks and hook output
- duplicate, replace and remove
- decision approval, with and without elicitation
- private files and path traversal
- per-app scope restriction
- 24 concurrent saves from three server processes
- a union merge against a remote clone
- KeePassXC secrets (when `keepassxc-cli` is installed)
- export and uninstall

CI runs both on Windows, macOS and Linux, plus a Native AOT publish.

## Verified so far

On Linux (JIT build): all unit tests and all smoke tests pass, including KeePassXC 2.7.6.

## Not yet verified (check on the first CI run and the first real install)

- Native AOT builds on each OS, especially `osx-x64` cross-compiled on Apple Silicon, and
  `win-arm64` on the `windows-11-arm` runner.
- The NuGet RID-specific tool packages and pointer package, and the exact
  `dnx Adepture.ContextMcp <command>` syntax for passing arguments.
- npm publishing with provenance, and the platform packages installing via `npx`. The local
  pack-and-install path is tested.
- `connect --app claude-desktop` and `--app claude-code` against the real apps. Claude Code
  goes through `claude mcp add` (tested here with a stand-in CLI), and its SessionStart hooks
  (`startup`, `compact`) should be checked by compacting a real session.
- Elicitation prompts in real apps (the smoke test simulates the client side).
- Windows file locking under heavy concurrency (atomic rename retries are in place).

## Fresh-machine test (Windows Sandbox)

1. Start Windows Sandbox. Install Node.js, Git and an agent (e.g. Claude Code).
2. Tell the agent: **"Download and implement ContextMcp from npm."**
3. Pass criteria:
   - Setup finishes without manual fixes.
   - A second agent's `guide` reports "already installed" and only connects.
   - Each connected app answers "What do you know about me?" from `Me/`.
   - Saving a decision asks for approval and produces a commit authored by that app.
   - `list_secrets` returns names only.
   - `contextmcp uninstall` leaves every context file in place.
