# ContextMcp — Design

## What it is

ContextMcp is **a durable log of what the user has settled**, shared by every AI app they use.

Long conversations get compacted, and compaction loses decisions: five messages of discussion
can end in one decision that fits in 100 characters, and the summary may blur or drop it.
ContextMcp saves that one line the moment it's made, outside the conversation, so it survives
compaction and every app sees it. The same store holds the user's preferences, rules and facts
about their life, businesses and projects.

It only shares context. It doesn't restrict what an AI app can do, and it doesn't manage
sessions; the apps handle those.

## Principles

- **Plain files are the core.** Markdown with frontmatter, in a Git repo the user owns. Any
  agent that can read a file can use the store; MCP is an optional extra.
- **Free and local-first.** Nothing to host. An optional private GitHub remote gives 24/7
  access and backup.
- **No lock-in.** The data is the user's files. `EXPORT.md` is always a current single-file copy.
- **Model trust, like today's AI memory.** The rules guide agents; the server adds safe writes
  and approval prompts where apps support them.

## Data layout

```
<root>/
  HOW-IT-WORKS.md        # rules every agent follows
  CONTEXT.md             # generated: preferences + profile + index
  EXPORT.md              # generated, untracked: all non-private context in one file
  scope.md               # root marker
  variables.local.md     # machine-specific values (untracked)
  .gitignore / .gitattributes
  Me/                    # the user
    scope.md  profile.md  preferences.md  <topic>.md  <topic>.private.md
  <Scope>/               # any folder with scope.md
    scope.md  <topic>.md  variables.local.md  proposals.md
    _shared/             # published by someone else (separate Git repo, read-only)
    <Group>/<SubScope>/  # grouping folders have no scope.md; any depth
```

- **Scopes:** a folder with `scope.md`. Context resolves from the root down; deeper wins.
  Within a scope, the user's files override `_shared`. `[locked]` in `_shared` is advisory.
- **Index:** each file's `description:` frontmatter becomes one line in `CONTEXT.md`. Agents
  load the index (~1–3K tokens) and read files on demand.
- **Private:** `*.private.md` files are indexed by topic only. Agents ask before reading them.
  They're kept out of Git by default (a setup choice).
- **Variables:** `key: value` in `variables.local.md` (deeper overrides) and
  `_shared/variables.md`. Text references `{key}`; missing values are asked for and saved.
- **Entries:** one line each, `- [kind] text — why`, where kind is decision, rule, fact or
  preference. Keep the text under ~100 characters; the optional short "why" holds the reason or
  rejected alternatives. Longer entries save with a note. Short plain English, not abbreviations:
  models read it most reliably and people can check it.

## Rules for agents (summary of HOW-IT-WORKS.md)

- Read `CONTEXT.md` (or call `get_context`) at session start. Follow preferences.
- Save the moment something is settled, as one line, to the narrowest existing scope. Never
  save discussion, options or progress.
- Reload after compaction; saved entries outrank the summary.
- Ask before saving decisions or rules, and before reading private files.
- Flag contradictions with saved facts and replace rather than duplicate.
- Never edit `_shared` (use `proposals.md`). Never echo or store secret values.

## MCP server

A small Native AOT binary with no dependencies, speaking MCP over stdio. It opens no network port.

| Tool | Purpose |
|---|---|
| `get_context(scope?)` | resolved scope, chain, preferences, profile, merged context, index, missing variables |
| `read(path, userGranted?)` | one file; private files need approval |
| `save(scope, kind, text, why?, …)` | one-line decision, rule, fact or preference (or a variable); exact scope required |
| `list_secrets(scope)` | names and descriptions from the scope's vault |
| `get_secret(scope, name)` | a secret's value |

**Safe writes:** a cross-process lock, then pull (rebase), edit with a fresh read, atomic write
(temp file then rename), regenerate `CONTEXT.md`/`EXPORT.md`, commit authored as the app
(`--client`), and push with rebase-and-retry.

**Approval:** decisions, rules and private reads use MCP elicitation (a prompt in the app's own UI)
when the app supports it. Otherwise the model asks in chat and passes `userApproved` /
`userGranted`. If the user declines in an elicitation prompt, that wins over anything the model says.

**Per-app restriction:** `--scopes a,b` limits what an app can see. The default is full access.

## Remote access and collisions

The store's Git repo can push to a private GitHub repo. Remote agents clone/pull it, or fetch
`CONTEXT.md` directly.

- `.gitattributes` sets `*.md merge=union`, so concurrent additions from different agents merge
  instead of conflicting.
- The rare same-line collision leaves two lines. The contradiction rule surfaces it to the user.

## Secrets

KeePassXC, one vault per scope, **key-file-only** on this machine. The vault file may sync; the
key file never does. The nearest `variables.local.md` gives `vault` and `vaultKeyFile`. Agents
without MCP use `keepassxc-cli` directly. The server opens vaults read-only and never writes
values anywhere. Secrets aren't available to remote agents.

## Install and distribution

- One repo (`Adepture/ai-context-mcp`), built by GitHub Actions into Native AOT binaries for
  Windows, macOS and Linux (x64/arm64). Published to GitHub Releases, npm
  (`@adepture/contextmcp`) and NuGet (`Adepture.ContextMcp`, via `dnx`).
- User prompt to any agent: **"Download and implement ContextMcp from npm."** The README tells
  agents to run `contextmcp guide`.
- `setup` builds the store and copies the binary to a fixed per-user location. A machine config
  (`%APPDATA%\ContextMcp\config.json`, `~/Library/Application Support/ContextMcp/config.json`,
  `~/.config/contextmcp/config.json`) records the root and binary, so the next agent's `guide`
  detects the install and only connects.
- `connect --app` merges the server into Claude Desktop, Claude Code, Cursor, VS Code or Grok
  config (with a backup). `--print` gives an entry for any other app.
- For Claude Code, `connect` also adds SessionStart hooks (`startup` and `compact`) that run
  `contextmcp hook session-start`. That puts the index back in front of the model at the start of
  a session and right after compaction. Other apps rely on the bootstrap prompt's rule to reload.
- `uninstall` removes the binary, config and app entries, and never touches the user's files.

## Not in this version

- A publish command for `_shared` business context (the structure and rules already exist).
- Syncing with each app's built-in memory. Instead: import once at setup, export any time.
