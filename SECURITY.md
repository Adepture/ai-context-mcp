# Security Policy

ContextMcp reads personal context and, optionally, secrets from KeePassXC vaults. Please
report vulnerabilities privately.

**Report:** use GitHub's private vulnerability reporting (Security tab → "Report a
vulnerability") on `Adepture/ai-context-mcp`. Do not open a public issue.

Include the version, OS, steps to reproduce, and the impact. You'll get an acknowledgement
within 7 days.

## Design notes relevant to security

- The MCP server uses stdio only. It opens no network port.
- Vaults are opened read-only. The server never writes secrets to disk, logs or context files.
- Context files are plain text in the user's folder. Anything running as the user can read
  them. ContextMcp does not defend against malware running under the user's account.
- Releases are built by GitHub Actions from tagged commits.
