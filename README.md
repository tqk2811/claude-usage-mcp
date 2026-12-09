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

Reported windows: every top-level object of the response with a numeric `utilization` (`five_hour`, `seven_day`, ...),
plus one `weekly_<model>` window per model-scoped weekly limit in the response's `limits[]` (kind `weekly_scoped`),
e.g. `weekly_fable` labelled `Weekly (Fable)`; utilization is `percent_precise` (or `percent`).

`get_tasks` (tray HTTP server only; the Node stdio server does not have it) � running subagents and background tasks of open Claude Code sessions, from the Task monitor: per session the main state, context tokens, and per task kind, model, elapsed seconds, context tokens and last activity. Args: `cwd` (only sessions in that directory), `session_id`, `include_crons` (also list cron jobs). Always listed, but only works while the Task monitor is on (tray menu or Settings); otherwise a call returns an error. It can be switched off under Settings > MCP > MCP tools (on by default); then it is not listed.

`get_cost_ratio` (tray HTTP server only) - estimates how many USD at API list prices 1% of each usage window is worth. Every fresh usage fetch (tray or MCP) is appended to `%LocalAppData%\ClaudeUsageTray\usage-history.jsonl` (only when a value changed); for consecutive samples with the same reset whose utilization grew, the cost of the Claude Code transcript messages (`~/.claude/projects/**/*.jsonl`, subagents included) written in between is attributed to that growth. Model-scoped windows (`weekly_fable`, `seven_day_opus`, ...) only count that model family. Returns per window `usd_per_percent`, `median_usd_per_percent`, `samples`, `delta_percent`, `usd`, `from`, `to`, plus the observed `five_hour_to_week` ratio, `week_usd_per_percent_via_five_hour`, `unpriced_models` and `history_file`. Arg: `days` (lookback, default 30). The history starts empty, so results need time to accumulate; usage from other clients (claude.ai, other machines) adds usage without matching cost and lowers the estimate.

Settings > Usage & tray icons has a master switch (on by default). Off: the tray fetches no usage at all, shows only the app icon (same menu and double-click), and `get_usage` / `get_cost_ratio` / `set_tray_icons` are not listed.

`set_tray_icons` and `set_task_monitor` (tray HTTP server only, off by default) let Claude read and change settings. Called without arguments they return the current values; with arguments they change only the given fields and return the new values (invalid input changes nothing and returns an error). `set_tray_icons`: per icon (`session`, `weekly`, `fable`) `visible`, `low_threshold`, `high_threshold`, `low_color`, `mid_color`, `high_color`, `background_color`, plus `font_family`, `font_bold`, `icon_order`, `refresh_seconds`. `set_task_monitor`: `enabled` (also installs/removes the hooks, like the Settings switch), opacities, font size, background/text mode and color, `activity_source`, `click_through`, `auto_hide`, `auto_height`, `width`, `height`. Turn each on under Settings > MCP > MCP tools; a tool that is off is not listed and calling it fails as an unknown tool. Clients read the tool list when they connect, so reconnect the client (`/mcp` then reconnect, or restart Claude Code) after toggling.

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

`src/ClaudeUsageTray` is a small WPF tray app (.NET 8) that shows live numbers in the notification area:
the **5-hour session** percent, the **weekly (all models)** percent and, opt-in (hidden by default), the
**Fable weekly** percent. While running, the tray also serves the MCP server over HTTP.

Download: each tag `vX.Y.Z` builds `ClaudeUsageTray-vX.Y.Z.zip` on the
[Releases](https://github.com/tqk2811/claude-usage-mcp/releases) page. Or build it yourself:

```bash
dotnet build src/ClaudeUsageTray/ClaudeUsageTray.slnx -c Release
# output: src/ClaudeUsageTray/ClaudeUsageTray/bin/Release/net8.0-windows/ClaudeUsageTray.exe
```

- Each icon is drawn at runtime with plain GDI: the number (0-100) in a color picked by thresholds
  (default green below 50, amber below 80, red above), `!` on error, `?` before the first value.
  Hover for the full text (percent, reset time, time left). Double-click opens settings; right-click: Refresh now,
  Settings, Task monitor, Exit.
- Settings (applied live, saved to `%APPDATA%\ClaudeUsageTray\config.json`): show/hide each icon, thresholds and
  colors per icon, background color (default transparent) — each color box opens a popup with presets, an HSV picker
  and an alpha slider, previewed live — font family and bold, icon order, refresh interval
  (default 60 s, minimum 30 s), start with Windows (`HKCU\...\Run` with `--tray`), language (English/Vietnamese),
  theme (System/Light/Dark).
- Icon order: drag the chips in Settings by their grip (or Alt+Left/Alt+Right on a focused chip); left to right in
  the strip = left to right in the tray, hidden icons stay in the strip dimmed. Saved as `"IconOrder": ["Session",
  "Weekly", "Fable"]` (the old `"SessionFirst"`/`"WeeklyFirst"` value is migrated). The order moves which number each
  tray slot shows (Windows 11 keeps each icon's position, so icons are never re-added); slot 1 is the icon Windows
  placed first.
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
theme or a custom background and text color picked in Settings; separate background (0-100%) and text (30-100%)
opacity; optionally click-through so mouse clicks reach the window under it; stays above other topmost windows and
moves back onto a connected monitor when a screen is unplugged; it only goes away when you turn the monitor off)
listing, for each open Claude Code session:

- the state of the main conversation with its elapsed time: running, waiting for your answer (a question or a
  permission prompt) or idle;
- what runs in the background: shell commands started with `run_in_background`, background subagents (description,
  model), workflows and monitors, each with its running time. Finished tasks disappear right away;
- cron jobs scheduled with `CronCreate` (schedule, next run, one-line prompt) in a separate group. They never count
  as running work; a one-shot job disappears once it has fired, a recurring one stays until deleted, missing from
  `CronList`, or 30 days old.

A closed session disappears with its tasks and cron jobs. A session shows up on its first hook event or, with
**Auto-detect running sessions** on (Settings > Task monitor, on by default), as soon as its transcript
(`<config dir>/projects/<project>/<session-id>.jsonl`) is written, so sessions already running when the monitor
starts appear on their next write.

- **Turning it on edits your Claude Code user settings** (`~/.claude/settings.json`, or
  `%CLAUDE_CONFIG_DIR%\settings.json`): it adds `http` hooks for `SessionEnd`, `UserPromptSubmit`, `SubagentStart`, `SubagentStop`,
  `Stop`, `PermissionRequest`, `PreToolUse` (matcher `AskUserQuestion`) and `PostToolUse` (matcher
  `Bash|PowerShell|Agent|Workflow|Monitor|TaskStop|AskUserQuestion|CronCreate|CronDelete|CronList`) that POST to
  `http://127.0.0.1:<port>/hooks?source=claude-usage-tray` on the tray's MCP port. Everything else in the file is kept; the file is written
  through a temp file and left untouched when it is not valid JSON. Turning it off removes exactly those entries;
  changing the MCP port re-points them. Exiting the tray leaves them in place: a hook whose URL does not answer is a
  non-blocking error for Claude Code.
- Hook data stays on the machine (loopback only). Claude Code reports no hook when a background shell ends, so the
  tray also reads the new lines of each session's transcript for `<task-notification>` entries; the task list sent
  with every `Stop` corrects anything missed. A session closed without `SessionEnd` (terminal killed) is dropped
  after 30 minutes without activity once it has no task, cron job or running turn left; one still holding tasks
  after 4 hours of silence, or cron jobs after 1 hour.
- Only sessions active after the monitor was turned on are seen; this relies on undocumented Claude Code details
  (transcript format, `tool_response` fields) that may change between versions.

Unlike the Node server, the C# app does **not** use the shared cache/lock files: each process keeps its own
in-memory cache (30 s, one request in flight; on a failed refresh the last value is returned marked stale).
It honors `CLAUDE_CODE_OAUTH_TOKEN`, `CLAUDE_CONFIG_DIR` and `CLAUDE_USAGE_DEBUG`.

## License

MIT
