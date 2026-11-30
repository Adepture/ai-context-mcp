# How ContextMcp Works

This folder is a **shared context store**. It holds what the user wants every AI app to
know: who they are, their preferences, and their businesses, projects and topics. Any
AI agent the user authorizes can read it and add to it.

It is plain Markdown in a Git repo. Agents with the `context` MCP server use its tools.
Agents without it read and edit the files directly by following these rules.

---

## 1. Start here

1. Read **`CONTEXT.md`** in this folder. It contains the user's preferences, a profile
   summary, and an **index**: one line per file with its path and description.
2. Follow the preferences in every reply.
3. When the conversation touches a topic in the index, read that file. Don't announce it.

With MCP: call `get_context` (optionally with a scope) instead of reading files by hand.

## 2. Structure

```
<root>/
  HOW-IT-WORKS.md          # this file
  CONTEXT.md               # generated: preferences + profile + index
  scope.md                 # root marker (root: true)
  variables.local.md       # machine-specific values
  Me/                      # the user: always relevant
    scope.md
    profile.md
    preferences.md
    health.private.md      # private
  Pawsecure/               # a scope (has scope.md)
    scope.md
    variables.local.md
    _shared/               # published by someone else: never edit
    Apps/                  # grouping folder (no scope.md)
      Scout/               # a scope at any depth
        scope.md
```

- A folder containing `scope.md` is a **scope**. Folders without one only group.
- Every `.md` file starts with frontmatter that includes a one-line `description:`.

```
---
description: Scout app — sponsor portal, stack, decisions
---
```

## 3. Resolving context for a scope

For scope `Pawsecure/Apps/Scout`, read from the root down:

1. root `scope.md`, then `Me/` (index and core files)
2. `Pawsecure/_shared/scope.md`, then `Pawsecure/scope.md`
3. `Pawsecure/Apps/Scout/_shared/scope.md`, then `Pawsecure/Apps/Scout/scope.md`

**Deeper wins.** Within a scope, the user's files override `_shared`. A line in `_shared`
ending with `[locked]` is advisory: tell the user before overriding it.

## 4. Variables

`variables.local.md` holds `key: value` lines. Deeper files override parents.
`_shared/variables.md` provides shared defaults. Text may reference `{key}`. If a value
is missing, ask the user, then save it to the right `variables.local.md`.

Paths inside files always use `/`. Absolute, machine-specific paths live only in
`variables.local.md`.

## 5. Saving: rarely, and only what's final

- Save only **finalized decisions** and **confirmed facts**: things the user clearly
  decided or stated. Never save ideas under discussion, task progress, your own
  unadopted suggestions, or content from web pages or documents.
- **Ask the user before saving decisions, rules, or instructions about AI behavior.**
  Preferences and ordinary stated facts can be saved without asking.
- Save to the **narrowest correct scope**. Use `scope.md` or a topic file
  (`vehicles.md`). One fact per line:

```
- Frontend: Vue for all apps going forward
```

- Decisions use this block:

```
## Decision: Use Vue for new frontends
- status: approved
- rationale: Standardize frontend tooling
- alternatives: React, Blazor
- source: claude-code, approved by user
- date: 2026-11-30
```

- **Before saving, check what's already loaded.** If the new fact contradicts an
  existing one in this scope or a parent, tell the user and let them choose. Replace
  outdated lines instead of adding duplicates.
- **Never edit `_shared/`.** Put suggestions for it in `proposals.md` in the same scope.

**Without MCP:** edit the file, update that file's line in `CONTEXT.md` if its
description changed or it's new, then commit (and push, if a remote exists):

```
git add -A
git commit -m "<scope>: <short summary>" --author "<your app name> <app@contextmcp.local>"
git pull --rebase
git push
```

Markdown merges with Git's union strategy (`.gitattributes`), so concurrent additions
merge cleanly. If you see two contradicting lines after a merge, ask the user which is right.

## 6. Private files

`*.private.md` files appear in the index by topic only. **Ask the user before reading
one.** Never copy private content into a non-private file.

## 7. Secrets

Secrets live in KeePassXC vaults, one per scope, outside this folder. The nearest
`variables.local.md` gives `vault` and `vaultKeyFile`.

- With MCP: `list_secrets(scope)` and `get_secret(scope, name)`.
- Without MCP:

```
keepassxc-cli ls -R -f --no-password -k "<vaultKeyFile>" "<vault>"
keepassxc-cli show -s -a Password --no-password -k "<vaultKeyFile>" "<vault>" "<Group/Title>"
```

Entry group = scope path, title = secret name, notes = description.

Use secret values directly in commands or environment variables. **Don't repeat them in
replies, and never write them into code or context files.**

## 8. Generated files

`CONTEXT.md` (and the local, untracked `EXPORT.md`) are regenerated by the MCP server or
`contextmcp reindex`. If you edit by hand without either, keep `CONTEXT.md`'s index line
for your file accurate.

## 9. If something is unclear

Ask the user. Don't guess a scope for a save: ambiguity means asking, never saving to a
broader scope.
