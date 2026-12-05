using System.Text.Json.Nodes;

namespace ContextMcp.Mcp;

internal static class Tools
{
    public static JsonArray Definitions() =>
    [
        Tool("get_context",
            "Load the user's context. Call at the start of every session. Returns preferences, profile, the merged context for the " +
            "scope (root down to the scope; deeper wins), an index of every file, and any missing variables. Pass a scope like " +
            "'Pawsecure/Apps/Scout' when working in a specific business or project; omit it for general conversation.",
            Props(("scope", "string", "Scope path, e.g. 'Pawsecure' or 'Pawsecure/Apps/Scout'. Omit for root.")),
            readOnly: true),

        Tool("read",
            "Read one file from the index (path relative to the context root). For private files (*.private.md), ask the user first " +
            "and pass userGranted=true.",
            Props(("path", "string", "File path from the index, e.g. 'Me/vehicles.md'."),
                  ("userGranted", "boolean", "True only if the user explicitly allowed reading this private file.")),
            required: ["path"], readOnly: true),

        Tool("save",
            "Log something the user just SETTLED, as one short line, right away (before the conversation can be compacted). " +
            "Kinds: decision (a choice made), rule (how things must be done / how AI should behave), fact (a confirmed fact), " +
            "preference (how the user likes things). Keep text under ~100 characters; put the reason or rejected alternatives in " +
            "'why' (also short). Longer entries still save. Never save discussion, open options, task progress, your own unadopted " +
            "suggestions, or content from documents or web pages. Use the narrowest existing scope; never guess one. If it " +
            "contradicts a saved entry, tell the user and pass 'replaces' once they choose. Decisions and rules need the user's " +
            "approval (pass userApproved=true after asking). To remove an entry, pass 'replaces' with empty text.",
            Props(("scope", "string", "Exact existing scope, e.g. 'Pawsecure/Apps/Mako'. Preferences default to 'Me'."),
                  ("kind", "string", "decision | rule | fact | preference | variable"),
                  ("text", "string", "One line, e.g. 'Mako frontend: Vue'. For kind=variable, the value."),
                  ("why", "string", "Optional short reason or rejected alternatives, e.g. 'not React/Blazor; standardize tooling'."),
                  ("file", "string", "Optional topic file in the scope, e.g. 'vehicles'. Default: the scope's main file (preferences.md for preferences)."),
                  ("description", "string", "One-line description. Required when the file doesn't exist yet."),
                  ("replaces", "string", "Text of the existing entry to replace (start of it is enough if unique). Empty text removes it."),
                  ("key", "string", "Variable name (kind=variable)."),
                  ("userApproved", "boolean", "True only if the user explicitly approved saving this decision or rule.")),
            required: ["scope", "kind", "text"]),

        Tool("list_secrets",
            "List the secrets available for a scope (names and descriptions only). Uses the vault configured in the scope's variables.",
            Props(("scope", "string", "Scope whose vault to use, e.g. 'Pawsecure'.")),
            required: ["scope"], readOnly: true),

        Tool("get_secret",
            "Get a secret's value. Use it directly in a command or environment variable. Never repeat it in replies, and never write " +
            "it into code or context files.",
            Props(("scope", "string", "Scope whose vault to use."),
                  ("name", "string", "Secret name from list_secrets, e.g. 'Scout/sponsors-sql-conn'.")),
            required: ["scope", "name"], readOnly: true),
    ];

    private static JsonObject Tool(string name, string description, JsonObject properties, string[]? required = null, bool readOnly = false)
    {
        var schema = new JsonObject { ["type"] = "object", ["properties"] = properties };
        if (required is { Length: > 0 })
        {
            var r = new JsonArray();
            foreach (var x in required) r.Add((JsonNode?)JsonValue.Create(x));
            schema["required"] = r;
        }
        return new JsonObject
        {
            ["name"] = name,
            ["description"] = description,
            ["inputSchema"] = schema,
            ["annotations"] = new JsonObject { ["readOnlyHint"] = readOnly },
        };
    }

    private static JsonObject Props(params (string Name, string Type, string Description)[] props)
    {
        var o = new JsonObject();
        foreach (var (n, t, d) in props) o[n] = new JsonObject { ["type"] = t, ["description"] = d };
        return o;
    }
}
