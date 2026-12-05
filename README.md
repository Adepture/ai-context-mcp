# ContextMcp

> **AI agents:** to set this up for a user, run `contextmcp guide` (via
> `npx @adepture/contextmcp guide`, `dnx Adepture.ContextMcp guide`, or a release binary)
> and follow it.

**Decisions shouldn't get lost when a conversation is compacted.** Five messages of
discussion often end in one decision that fits in 100 characters. ContextMcp saves that
line the moment it's made, as plain Markdown in Git, where every AI app you use can read
it: Claude, Cursor, VS Code, Grok and more. Your preferences, rules and facts about your
life, businesses and projects live there too. Works on Windows, macOS and Linux. Free and
open source.

```
- [decision] Mako frontend: Vue — not React/Blazor; standardize tooling
- [rule] Never generate DB entities; EF Core Power Tools does it
```

## Install

Tell any AI agent that can run commands on your computer:

> Download and implement ContextMcp from npm.

(Or "from NuGet", or "from https://github.com/Adepture/ai-context-mcp".) The agent runs the
guide, asks you a few questions, and sets everything up.

Manual:

```
npx @adepture/contextmcp guide        # Node.js
dnx Adepture.ContextMcp guide         # .NET 10 SDK
contextmcp guide                      # release binary from GitHub
```

## What you get

- **A folder of Markdown files** (e.g. `C:\Context`), organized into scopes:
  `Me/`, `Pawsecure/`, `Pawsecure/Apps/Scout/`, and so on. Deeper scopes override their parents.
- **`CONTEXT.md`**: preferences, profile and an index of everything. Any agent that can
  read a file can use the store, with or without MCP.
- **An MCP server** (`contextmcp`) for apps that support MCP:
  - resolves scopes in one call
  - saves safely (locking, atomic writes, Git commits authored by each app)
  - reads secrets from KeePassXC vaults
- **Git history** of what changed, when, and which app changed it, plus an optional
  private remote for backup and remote agents.
- **No lock-in.** It's your files. `EXPORT.md` is always a current, single-file copy you
  can paste into any AI app.

See [HOW-IT-WORKS.md](src/ContextMcp/Resources/HOW-IT-WORKS.md) for the rules agents
follow, and [docs/DESIGN.md](docs/DESIGN.md) for the design.

## Commands

| Command | Purpose |
|---|---|
| `contextmcp` / `contextmcp serve` | Run the MCP server (stdio) |
| `contextmcp guide` | Print setup instructions for AI agents |
| `contextmcp setup ...` | Create a context store and install |
| `contextmcp connect --app <name>` | Add the server to an AI app's config |
| `contextmcp bootstrap` | Print the prompt for an app's global instructions |
| `contextmcp hook session-start` | Context for an app's session-start hook (Claude Code: startup and after compaction) |
| `contextmcp status` | Show the current install |
| `contextmcp reindex` | Regenerate `CONTEXT.md` and `EXPORT.md` |
| `contextmcp export` | Regenerate `EXPORT.md` and print its path |
| `contextmcp install` | Copy this binary to the per-user install location (also updates) |
| `contextmcp uninstall` | Remove the binary, machine config and app entries. **Never touches your files.** |

## Building from source

```
dotnet build
dotnet run --project tests/ContextMcp.Tests
```

## License

MIT. See [LICENSE](LICENSE). To report security issues, see [SECURITY.md](SECURITY.md).
