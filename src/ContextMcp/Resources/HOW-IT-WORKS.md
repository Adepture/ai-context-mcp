# How ContextMcp Works

This folder is a **shared context store**: a short, durable log of what the user has
settled (decisions, rules, facts and preferences) across their life, businesses and
projects. It exists because conversations get long and are compacted, and compaction
loses decisions. Five messages of discussion may end in one decision that fits in 100
characters. That one line goes here, the moment it's made, so it survives compaction
and every AI app can see it.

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

## 5. Saving: one line, the moment it's settled

**When to save:** as soon as the user settles something. Don't wait for the end of the
session, because the conversation may be compacted first.

**What to save:** only the outcome. Never the discussion, the options considered, task
progress, your own unadopted suggestions, or content from documents or web pages.

**Format:** one line, `- [kind] text — why`. Keep the text under ~100 characters. The
optional `— why` is a short reason or the rejected alternatives; it's what stops a future
session from reopening the debate. Longer lines are allowed when truly needed.

```
- [decision] Mako frontend: Vue — not React/Blazor; standardize tooling
- [rule] Never generate DB entities; EF Core Power Tools does it
- [fact] Golf cart: 2014 Yamaha G29 Drive, 48V
- [preference] SQL: lowercase keywords, camelCase object names
```

| kind | use for |
|---|---|
| `decision` | a choice that was made |
| `rule` | how things must be done, or how AI should behave |
| `fact` | something confirmed about the user's world |
| `preference` | how the user likes things |

- **Ask the user before saving a `decision` or `rule`.** Facts and preferences they
  clearly stated can be saved without asking.
- Save to the **narrowest correct scope**: its `scope.md`, or a topic file (`vehicles.md`).
- **Before saving, check what's already loaded.** If the new entry contradicts an existing
  one in this scope or a parent, tell the user and let them choose. Replace the old line
  rather than adding a duplicate.
- **Never edit `_shared/`.** Put suggestions for it in `proposals.md` in the same scope.
- **After compaction,** reload with `get_context(scope)` (or reread `CONTEXT.md` and the
  scope's `scope.md`). Saved entries outrank the conversation summary.

**Without MCP:** add or replace the line in the file, update that file's line in
`CONTEXT.md` if its description changed or it's new, then commit (and push, if a remote exists):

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
