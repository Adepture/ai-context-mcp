# ContextMcp setup guide (for AI agents)

You are setting up ContextMcp, a shared context store for AI apps, on this user's
machine. Follow these steps in order.

**`contextmcp` below means however you ran this guide**: `npx @adepture/contextmcp`,
`dnx Adepture.ContextMcp`, or a downloaded binary. After Step 3, the installed binary's path
is printed and recorded by `contextmcp status`, and you can call it directly.

**Rules for you:**
- Use the user's shell (PowerShell on Windows, zsh/bash on macOS/Linux).
- Ask questions one group at a time, and confirm all answers before changing anything.
- Never ask for, read, type or echo a password. When a step needs one, the user types it.
- Merge into existing config files. Never overwrite them. `contextmcp` backs them up for you.

## Step 1 — Check prerequisites

- **Git** (required): `git --version`. If it's missing, offer to install it
  (Windows `winget install --id Git.Git -e`, macOS `brew install git`, Linux: the distro's package manager).
- **KeePassXC** (only if the user wants a secrets vault): `keepassxc-cli --version`.
  Offer to install it if missing (Windows `winget install --id KeePassXCTeam.KeePassXC -e`,
  macOS `brew install --cask keepassxc`, Linux: package manager or Flatpak).

## Step 2 — Ask the user

1. **Context root folder.** [Windows `C:\Context`, macOS/Linux `~/Context`]
   Don't put it in a cloud-synced folder; Git is the history.
2. **Name** AI models should call them, plus one or two lines about who they are.
3. **Initial scopes:** businesses, clients, projects or life areas, each with a one-line description.
4. **Whether `*.private.md` files go into Git**, or are ignored. [ignored]
   Including them is only safe if any remote is private.
5. **Which AI apps to connect:** claude-desktop, claude-code, cursor, vscode, grok, or others.

Optional; each can be added later:
- **A private Git remote** for backup and remote access (an empty private GitHub repo URL).
- **A secrets vault** (KeePassXC). Done after setup; see Step 5.

## Step 3 — Run setup

```
contextmcp setup --root "<root>" --name "<name>" --about "<one line>" \
  --scope "Pawsecure|Pet microchip registry platform" \
  --scope "Home|House, property and DIY projects" \
  [--include-private-in-git] [--remote "<git url>"]
```

On Windows PowerShell, use a backtick `` ` `` for line continuation instead of `\`.

This creates the folder structure, installs the binary to a fixed per-user location,
writes the machine config, initializes Git and makes the first commit.

## Step 4 — Connect apps

For each app the user chose:

```
contextmcp connect --app <claude-desktop|claude-code|cursor|vscode|grok>
```

For any other app, run `contextmcp connect --print` and add the printed server entry to
that app's MCP settings by hand, or with the user's help.

Then install the bootstrap prompt. `contextmcp bootstrap` prints it.
- **Claude Code:** `connect` already wrote it to the user-level `CLAUDE.md`, and added
  session-start hooks that reload the context on startup and right after compaction.
- **Other apps:** put it in the app's global instructions. If that's a settings screen,
  copy the text to the clipboard and tell the user exactly where to paste it.

## Step 5 — Secrets (optional)

For each scope that needs a vault, have the user run these and type their own choices:

```
keepassxc-cli db-create --set-key-file "<keyRoot>/<Scope>.keyx" "<vaultRoot>/<Scope>.kdbx"
```

- `<vaultRoot>` may be a synced folder.
- `<keyRoot>` must **not** be synced. Tell the user to back key files up offline: losing
  one loses that vault.

Then add to `<Scope>/variables.local.md`:

```
vault: <vaultRoot>/<Scope>.kdbx
vaultKeyFile: <keyRoot>/<Scope>.keyx
```

Tell the user to add secrets in the KeePassXC app (group = scope, title = secret name,
notes = the description AI models will see).

## Step 6 — Seed context (optional, recommended)

Offer to import what the user's other AI apps already know. Have them paste this into each app:

> Export everything you know about me (personal details, preferences, projects,
> businesses, decisions) as Markdown, grouped by topic, one fact per line.

Sort the results into `Me/` topic files and scope folders, each with a `description:`
in its frontmatter. Use `*.private.md` for health, finances and family details. Show the
user the proposed files before writing them, then run `contextmcp reindex` and commit.

## Step 7 — Verify

1. Restart each connected app.
2. Ask each one *"What do you know about me?"* It should call `get_context` and answer from `Me/`.
3. Say *"We've decided my test value is 42."* The app should ask for approval, then save
   one line like `- [decision] Test value: 42`. `git log -1` should show a commit authored
   by that app. Then ask it to remove the entry.
4. If a vault exists, ask *"What secrets exist for <Scope>?"* It should return names and descriptions only.

Report the results to the user.
