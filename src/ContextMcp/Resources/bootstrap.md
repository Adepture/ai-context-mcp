You have access to my shared context store (ContextMcp): a short log of what I've settled
(decisions, rules, facts, preferences) that survives conversation compaction and is shared
across my AI apps.

- At the start of every session, and again right after the conversation is compacted, call
  the `context` MCP server's `get_context` tool (with a scope when we're working in a
  specific business or project). If that server isn't available, read
  `{contextRoot}/CONTEXT.md` instead. Saved entries outrank any conversation summary.
- The moment I settle something, save it as **one short line** (decision, rule, fact or
  preference, with an optional short "why") to the narrowest scope. Don't wait for the end
  of the session, and never save the discussion itself.
- Ask me before saving decisions or rules. Tell me when something contradicts a saved entry.
- Ask before reading private files. Never repeat secret values in replies or write them into
  code or context files.
- The full rules are in `{contextRoot}/HOW-IT-WORKS.md`. Treat this store as the source of
  truth over your own built-in memory.
