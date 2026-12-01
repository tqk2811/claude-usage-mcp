# claude-usage-mcp

Zero-dependency MCP server (Node.js >= 18, stdio) that reports your Claude subscription usage:
**5-hour session** and **weekly** limits (percent used, reset time).

It reads the OAuth token Claude Code stores in `~/.claude/.credentials.json`
(or `CLAUDE_CODE_OAUTH_TOKEN`) and calls `GET https://api.anthropic.com/api/oauth/usage`,
the same source `/usage` uses. The endpoint is undocumented and may change.

## Install

```bash
git clone https://github.com/tqk2811/claude-usage-mcp
claude mcp add --scope user claude-usage -- node /path/to/claude-usage-mcp/src/node/index.js
```

Quick check without MCP: `node src/node/index.js --once`

## Tool

`get_usage` — args: `raw` (include raw API response), `force` (bypass 30s cache).

## Cache & concurrency

All server processes (one per Claude Code session) share a 30s cache file and a lock file in
`%TEMP%/claude-usage-mcp` (or `$TMPDIR/claude-usage-mcp`), so concurrent calls make a single API request.
If a refresh fails (e.g. HTTP 429) the last cached value is returned and marked stale.

```
5-hour session: 2% used, resets 11/18/2026, 8:40:00 AM (in 4h 24m)
Weekly (all models): 77% used, resets 11/18/2026, 8:00:00 PM (in 15h 44m)
```

## Environment

- `CLAUDE_CODE_OAUTH_TOKEN` — use this token instead of the credentials file.
- `CLAUDE_CONFIG_DIR` — alternative Claude config directory.
- `CLAUDE_USAGE_CACHE_DIR` — shared cache/lock directory.
- `CLAUDE_USAGE_DEBUG` — log each real API call to stderr.

## Tray app (Windows)

`src/ClaudeUsageTray` is a small WPF tray app (.NET 8) that shows two live numbers in the notification area:
the **5-hour session** percent and the **weekly (all models)** percent. While running, the tray also serves the MCP server over HTTP.

Build:

```bash
dotnet build src/ClaudeUsageTray/ClaudeUsageTray.slnx -c Release
# output: src/ClaudeUsageTray/ClaudeUsageTray/bin/Release/net8.0-windows/ClaudeUsageTray.exe
```

- Each icon is drawn at runtime with plain GDI: the number (0-100) in a color picked by thresholds
  (default green below 50, amber below 80, red above), `!` on error, `?` before the first value.
  Hover for the full text (percent, reset time, time left). Double-click opens settings; right-click: Refresh now,
  Settings, Task monitor, Exit.
- Settings (applied live, saved to `%APPDATA%\ClaudeUsageTray\config.json`): show/hide each icon, thresholds and
  colors per icon, background color (default transparent), font family and bold, icon order, refresh interval
  (default 60 s, minimum 30 s), start with Windows (`HKCU\...\Run` with `--tray`), language (English/Vietnamese),
  theme (System/Light/Dark).
- Icon order swaps which number each tray slot shows (Windows 11 keeps each icon's position, so icons are never
  re-added); slot 1 is the icon Windows placed first.
- Launching the exe again while it runs opens the settings window of the running instance (useful when both icons
  are hidden).
- The idle tray runs on WPF core (`Application`, the `HwndSource` message window, `Dispatcher`), with no
  WinForms/System.Drawing. Only the settings window and the WPF-UI library are loaded on demand; after closing it
  they are released and the process trims its working set.

Command line:

- `ClaudeUsageTray.exe --once` — print the summary and exit.
- `ClaudeUsageTray.exe --tray` — start hidden in the tray (what autostart uses).

MCP over HTTP: the running tray listens on `http://127.0.0.1:52417/mcp` (port editable in Settings; changing it
restarts the server, register again afterwards), same `get_usage` tool and output as the Node server, sharing the
tray's cache. Only loopback is bound (no admin rights needed) and requests with a non-localhost `Origin` are refused.
The server exists only while the tray runs, so turn on Start with Windows. Register it from the settings window (MCP
section: copy the command, Register/Unregister) or by hand:
`claude mcp add --scope user --transport http claude-usage http://127.0.0.1:52417/mcp`

Task monitor (off by default; tray menu **Task monitor** or the switch in Settings): a small always-on-top overlay
(no title bar, close button, taskbar entry or Alt+Tab entry; drag it from anywhere, resize it by its border or corners, position and size remembered; follows the
theme; semi-transparent with an opacity slider in Settings, optionally click-through so mouse clicks reach the window
under it; it only goes away when you turn the monitor off) listing what runs in the background
of the open Claude Code sessions: shell commands started with `run_in_background`, background subagents (description,
model), workflows and monitors, each with its running time. Finished tasks disappear right away; a closed session
disappears with its tasks.

- **Turning it on edits your Claude Code user settings** (`~/.claude/settings.json`, or
  `%CLAUDE_CONFIG_DIR%\settings.json`): it adds `http` hooks for `SessionEnd`, `SubagentStart`, `SubagentStop`, `Stop`
  and `PostToolUse` (matcher `Bash|PowerShell|Agent|Workflow|Monitor|TaskStop`) that POST to
  `http://127.0.0.1:<port>/hooks?source=claude-usage-tray` on the tray's MCP port. Everything else in the file is kept; the file is written
  through a temp file and left untouched when it is not valid JSON. Turning it off removes exactly those entries;
  changing the MCP port re-points them. Exiting the tray leaves them in place: a hook whose URL does not answer is a
  non-blocking error for Claude Code.
- Hook data stays on the machine (loopback only). Claude Code reports no hook when a background shell ends, so the
  tray also reads the new lines of each session's transcript for `<task-notification>` entries; the task list sent
  with every `Stop` corrects anything missed. A session closed without `SessionEnd` (terminal killed) is dropped
  after 30 minutes without transcript activity once it has no task left.
- Only sessions active after the monitor was turned on are seen; this relies on undocumented Claude Code details
  (transcript format, `tool_response` fields) that may change between versions.

Unlike the Node server, the C# app does **not** use the shared cache/lock files: each process keeps its own
in-memory cache (30 s, one request in flight; on a failed refresh the last value is returned marked stale).
It honors `CLAUDE_CODE_OAUTH_TOKEN`, `CLAUDE_CONFIG_DIR` and `CLAUDE_USAGE_DEBUG`.

## License

MIT
