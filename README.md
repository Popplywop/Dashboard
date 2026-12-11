# Dashboard

A Windows desktop multitool and minimal shell in one WinForms process (.NET 11):

- **MinShell, the shell engine**: status bar, its own virtual workspaces, floating-window keyboard snapping, global
  keybinds, a launcher, and support for replacing either the whole shell (`explorer.exe`) or just the taskbar.
- **Dashboard views**: borderless, snapping WebView2 windows (pull requests, ...).
- **Every piece of UI is HTML.** The bar, the launcher and the views are pages served in-process from `wwwroot`. You can
  restyle or replace any of them from a folder in your profile (see [Customizing](#customizing)).

```
dotnet build
dotnet test
dotnet run --project src/Dashboard.App                            # shell + views
dotnet run --project src/Dashboard.App -- --Shell:Enabled=false   # views only (no bar, hotkeys, workspaces)
```

Everything is a text command (`workspace 3`, `snap left`, `view prs`). Keybinds, bar clicks, the launcher, pages and the
command-line client all go through the same command registry. Shell and dashboard write to one log file.

## Layout

| Project | What it is |
| --- | --- |
| `src/MinShell` | The shell engine (was the MinShell WPF app). No WebView2: window tracking, workspaces, hotkeys, window commands, bar placement (`BarWindow`, `BarManager`: AppBar / work area, fullscreen hiding), bar data sampling (`BarDataService`), launcher index and search, tray host, desktop window, IPC, config, log. Composition root: `ShellHost`. |
| `src/Dashboard.App` | The WinForms app: `Program` (generic host + client modes), `MainForm` (startup, views, tray icon), `PageHost` (one WebView2 page: fake same-origin server, navigation lockdown, messages), `PushHub` (pushes to subscribed pages), `BarForm` / `LauncherForm` / `ViewForm` (the three kinds of page window), `wwwroot` (all pages). |
| `src/Dashboard.Core` | UI-free dashboard logic (API router, GitHub service, snapping math). |
| `tests/*` | xUnit tests for Core and the shell engine's pure parts. |
| `tests/Dashboard.E2E`, `tests/Dashboard.E2E.TestWindow` | End-to-end suite that drives a real instance (see [End-to-end tests](#end-to-end-tests)), and the small `DashboardTestWindow` WinForms exe it opens windows with. |

Startup order: shell core first (config, recovery, tracker, workspaces, tray host, taskbar hiding, launcher, hotkeys, IPC), so
keybinds and window management work even if WebView2 fails. Then the WebView2 environment, then bars, then views.
Closing the hidden `MainForm` (tray > Exit, bar menu > Quit, `quit`) always restores hidden windows, the taskbar and the
work area.

Config lives in `%USERPROFILE%\.dashboard\` (`config.json`, the `www` override folder). On the first start, if
`.dashboard` does not exist and the old `%USERPROFILE%\.minshell` does, its contents are copied over once (and logged);
`.minshell` is left untouched, so delete it yourself once you are happy. Logs and recovery files stay in
`%LOCALAPPDATA%\MinShell\`. The IPC pipe and the single-instance mutex also keep their names, so the old
`MinShell.exe` and this app cannot run at the same time.

## Customizing

Pages are served from two folders. A file in the first one wins:

1. `%USERPROFILE%\.dashboard\www\`: yours (create it; `open-config-folder` opens its parent)
2. the app's `wwwroot\` (in Debug builds, the source folder, so F5 in a page picks up edits)

So you can:

- **Restyle**: put CSS in `www\user\user.css`. Every page loads it last. The generated `/api/theme.css` defines
  `--shell-bg`, `--shell-fg`, `--shell-accent`, `--shell-muted`, `--shell-warning`, `--shell-font`, `--shell-font-size`,
  `--shell-bar-height`, `--shell-bar-padding` and `--shell-bar-radius` from the `bar` section of config.json, and is
  reloaded when you save config.json.
- **Add a bar widget**: create `www\user\widgets\<id>.js` with a default export `(bar) => ({ el, update(state) })`
  (see `wwwroot/views/bar/widgets.js` for the built-ins and the state shape), then add `<id>` to `bar.left`,
  `bar.center` or `bar.right`. `bar.command("workspace 2")` runs any command.
- **Replace a page**: e.g. `www\views\bar\index.html`, `www\views\launcher\launcher.css`.
- **Script anything**: pages can `POST /api/commands` with `{ "command": "..." }` and `GET /api/commands` for the list.

Pages run with a strict CSP (`default-src 'self'`): no inline scripts or styles, no remote resources.

## Dashboard views

- **Tray icon** (hidden with the taskbar in taskbar-replacement mode; use the bar instead): shows or hides views and exits.
- **Views**: drag one by its header and resize it from its edges. When you let go, it snaps to nearby views or the screen
  edge with a 10px gap. Layout is saved to `%LOCALAPPDATA%\Dashboard\views.json`. Toggle all with `views-toggle`
  (`win+alt+d`), one with `view <id>`. Clicking the bar's `views` widget (or *Views* in the bar's right-click menu)
  opens a menu with a check per view, *Show all* and *Hide all*. Views are never hidden by workspaces.
- **Pin**: the pin button in a view's header (or `view-pin <id>`) keeps that view above every other window, not only
  the other views; press it again to unpin. The pin is saved with the layout, and a hidden pinned view comes back
  pinned.
- **Pull requests view** (`view prs`): your open PRs in two sections, *Review requested* (someone asked you to review)
  and *Mine* (you wrote it), across the orgs in the [`github`](#github) section of config.json. Each row shows
  `owner/repo#number`, the title, a CI dot (green passed, red failed, yellow running, hollow none), the review state and a
  Draft badge. A PR that is in both sections is shown under *Review requested* only. Click a row to open it in the browser.
  It needs the [GitHub CLI](https://cli.github.com) signed in (`gh auth login`); set `github.useFakeData` to `true`
  for canned data.
- **Adding a view**: add `{ "id": "logs", "title": "Logs", "visible": true }` to `src/Dashboard.App/views.json`, create
  `wwwroot/views/logs/index.html` and `logs.js`, and map its API routes in `src/Dashboard.App/Web/Endpoints.cs`.
- Push subscriptions come from the page: `on(topic, fn)` posts `subscribe` to the host, and `PushHub` sends a topic only
  to pages that subscribed to it. Shell topics: `bar.stats`, `bar.workspaces` (each workspace carries `attention`), `bar.title`, `bar.tray`, `theme.changed`, `rules.changed` (rules.json was reloaded or saved), `apps.changed` (config.json was reloaded; the apps view refetches). Dashboard topics: `prs.updated` (the PR feed),
  `prs.failed` (a refresh failed; the message).
- **Apps view** (`view apps`, hidden by default): a grid of the programs listed in the [`apps`](#apps) section of
  config.json, most launched first. Type to filter, Enter starts the first match, a click starts any tile. A shield marks
  programs that start elevated. The refresh button rescans the folders.

## End-to-end tests

`tests/Dashboard.E2E` starts a real `Dashboard.App.exe` and drives it like a user: keys, workspaces, windows, and the
bar, launcher and rules pages (read and clicked through the WebView2 DevTools protocol).

What it does to your desktop:

- Starts the app with an isolated temp `--Shell:ConfigDir` and a `--Shell:DevToolsPort` (see [Configuration](#configuration)).
  Your `%USERPROFILE%\.dashboard` is never read or written.
- Switches workspaces. Your windows on the active workspace get hidden and shown during the run; the test windows live on
  the scratch workspaces 7 to 9.
- Starts `DashboardTestWindow` windows and presses real keys: Win combos, alt+tab, and a plain Win tap that opens Start.
  It never presses `win+l`.
- **Do not type or use the mouse during the run.**

Needs a Windows 11 desktop session and no running Dashboard.App or MinShell (the runner refuses otherwise).

```powershell
pwsh -File scripts\run-e2e.ps1                                 # from a terminal on the desktop
pwsh -File scripts\run-e2e.ps1 -ViaTask                        # from Claude Code, SSH or another session-0 host
pwsh -File scripts\run-e2e.ps1 -Configuration Release -Filter "FullyQualifiedName~Snap" -TimeoutMinutes 10
```

`-ViaTask` registers a one-off scheduled task `DashboardE2E` that runs the same script in your interactive session, prints
its log, and removes the task again (also on failure or timeout). Output goes to `artifacts\e2e\`: `e2e.log` (console
output), `e2e.trx` (results) and `exitcode.txt`. Exit code: 0 all passed, 1 failures or build error, 2 refused to start,
124 timeout (the runner then quits the app, runs `--restore` and closes the test windows).

A plain `dotnet test` skips these tests: they run only with `DASHBOARD_E2E=1` in an interactive session, and are
tagged `Category=E2E`. If a run is interrupted and windows stay hidden, run `Dashboard.App.exe --restore`.

## Install

```powershell
pwsh -File scripts\install.ps1 -StartAtSignIn -Start     # build, install for you, start now and at every sign-in
pwsh -File scripts\install.ps1                           # upgrade later: same command
pwsh -File scripts\uninstall.ps1                         # remove (settings are kept)
```

Per user, no admin rights: the app goes to `%LOCALAPPDATA%\Programs\Dashboard` with a Start menu shortcut. Needs the
.NET 11 SDK (to build) and the WebView2 runtime (part of Windows 11). **[docs/INSTALL.md](docs/INSTALL.md)** covers
requirements, taskbar-replacement vs shell mode, upgrading, uninstalling, moving from MinShell and troubleshooting.
`scripts\tests\install-scripts.tests.ps1` tests the install scripts against temp folders.

To only build a publish folder: `pwsh -File scripts\publish.ps1` (-> `publish\Dashboard.App.exe`, framework-dependent,
win-x64).

## Running

### Taskbar-replacement mode (explorer keeps running)

Just start `Dashboard.App.exe`. It detects `explorer.exe`, then:

- hides the Windows taskbar (auto-hide first so the work area is released, then `SW_HIDE`; a watchdog re-hides it, and
  re-applies everything if explorer restarts) when `general.hideWindowsTaskbar` is `true`;
- registers each bar as an AppBar so maximized windows stop below/above it;
- does **not** host the tray (explorer owns the notification area), so the `tray` widget stays empty.

Quit with the bar's right-click menu, `Dashboard.App.exe --cmd quit`, or the `quit` command. On exit the taskbar, its
auto-hide state and every hidden window are restored.

Explorer is detected by its taskbar window (`Shell_TrayWnd`). In a session where explorer runs without one (for example a
disconnected remote session), the app assumes it **is** the shell: it shows its own desktop window, hosts the tray, and
runs your startup apps once for that logon session.

### Shell mode (instead of explorer.exe)

Installing sets the per-user value `HKCU\Software\Microsoft\Windows NT\CurrentVersion\Winlogon\Shell` (the machine-wide
shell is untouched). It takes effect at the **next sign-in**.

```powershell
pwsh -File scripts\install-shell.ps1 -ExePath "$env:LOCALAPPDATA\Programs\Dashboard\Dashboard.App.exe"   # asks you to type YES
# sign out, sign back in
```

Install first with `scripts\install.ps1` and point it at the installed exe, not at `publish\` (the next build would
replace the exe under your running shell). The previous value is backed up to `%LOCALAPPDATA%\MinShell\shell-backup.json`;
switching from an exe this script installed before (MinShell, another folder) keeps the backup of your original shell. When explorer is not running the app
provides a desktop window with your wallpaper, runs your startup apps once per session, hosts the notification area,
and sets the monitor work areas itself. Quitting in shell mode leaves you with no shell until you start one (see below).

### HOW TO RECOVER (read this before installing as shell)

1. **Ctrl+Shift+Esc** (Task Manager) -> *Run new task* -> `explorer.exe` -> OK. You have a normal desktop again.
2. If windows are missing or the taskbar/work area looks wrong:
   `Dashboard.App.exe --restore` (re-shows windows hidden by workspaces, restores the taskbar auto-hide state and the
   work area from the state files, then exits; safe to run any time).
3. To stop it from starting at sign-in: `pwsh -File scripts\uninstall-shell.ps1` (restores the backed-up `Shell` value
   or removes it), then sign out and back in.
4. Inside the shell the emergency hotkey is `Ctrl+Alt+Shift+X` (`emergency-restore`: shows every hidden window and the
   taskbar). Crash policy in shell mode: the app relaunches itself, but after 3 crashes in 5 minutes it stops and
   starts Task Manager and `explorer.exe` instead.

If you are locked out completely: sign in, Ctrl+Shift+Esc, step 1; or use another admin account / Safe Mode and run the
uninstall script (it only edits the per-user `HKCU` value).

## Configuration

File: `%USERPROFILE%\.dashboard\config.json` (JSON, comments and trailing commas allowed; property names are
case-insensitive camelCase). Written with defaults on first run and **hot reloaded** when saved (also
`reload-config`). A parse error keeps the previous config and logs an error. Changing only non-bar settings
(keybinds, workspaces, launcher...) does not rebuild the bars.

Dashboard settings (`Shell:Enabled`, `Shell:Backdrop` for views) are in `appsettings.json` or on the command line (`--Shell:Enabled=false`).

- `--Shell:ConfigDir=<path>` uses that folder instead of `%USERPROFILE%\.dashboard`: `config.json`, `www\`, `rules.json`, `views.json` (the view layout) and the WebView2 profile all live there, and the `.minshell` migration is skipped. Logs, recovery/state files, the IPC pipe and the single-instance mutex are unchanged, so it cannot run beside a normal instance.
- `--Shell:DevToolsPort=<port>` (1-65535) opens the WebView2 remote debugging port on `127.0.0.1`, which exposes every page. It is off by default, logs a warning when on, and is meant for the automated tests only.

### `general`

| Option | Default | Meaning |
| --- | --- | --- |
| `logLevel` | `"Debug"` | `Debug`, `Info`, `Warn`, `Error` |
| `hideWindowsTaskbar` | `true` | Explorer mode: hide the Windows taskbar while MinShell runs |
| `startupCommands` | `[]` | Commands run once at startup, e.g. `"exec C:\\tools\\foo.exe"` |
| `fileManager` | `"explorer.exe"` | Used by the `explorer` command |
| `terminal` | `"wt.exe"` | Used by the `terminal` command |

### `bar`

| Option | Default | Meaning |
| --- | --- | --- |
| `enabled` | `true` | Show bars at all |
| `position` | `"top"` | `top` or `bottom` |
| `height` | `30` | Bar height in DIPs (scaled per monitor DPI) |
| `margin` | `0` | Outer margin around the bar (DIPs); > 0 gives a floating look |
| `cornerRadius` | `0` | Bar corner radius |
| `padding` | `8` | Horizontal inner padding |
| `fontFamily` | `"Segoe UI Variable Text, Segoe UI"` | Text font |
| `fontSize` | `12` | Text size |
| `backdrop` | `"none"` | Window material behind the bar page: `none` (see-through), `acrylic`, `mica` (Windows 11 only draws these for the active window, and the bar never activates) |
| `background` | `"#E6101216"` | Bar background (`#AARRGGBB`, `#RRGGBB` or any CSS color) |
| `foreground` | `"#E4E4E7"` | Text color |
| `accent` | `"#7AA2F7"` | Active workspace / caret color |
| `muted` | `"#71717A"` | Dim text color |
| `warning` | `"#F7768E"` | High CPU/memory, low battery |
| `monitors` | `"all"` | `all` or `primary` |
| `left` | `["launcher","workspaces","window-title"]` | Widgets, left zone |
| `center` | `["clock"]` | Widgets, centered zone |
| `right` | `["tray","cpu","memory","network","volume","battery","date"]` | Widgets, right zone |
| `clockFormat` | `"HH:mm"` | .NET date/time format of the `clock` widget |
| `dateFormat` | `"ddd d MMM"` | Format of the `date` widget |
| `hideEmptyWorkspaces` | `false` | Hide workspaces without windows (except the active one) |

Known widget ids: `launcher`, `views`, `workspaces`, `window-title`, `clock`, `date`, `cpu`, `memory`, `network`, `volume`,
`battery`, `tray`. Any other id loads `user/widgets/<id>.js` from the user web folder (see Customizing); if there is
none it is skipped with a console warning.

### `workspaces`

| Option | Default | Meaning |
| --- | --- | --- |
| `count` | `9` | Number of workspaces (1 to 20) |
| `names` | `[]` | Display names, index 0 = workspace 1; missing entries use the number |
| `ignoreProcesses` | `["MinShell"]` | Process names (without `.exe`) never managed or hidden |
| `assignRules` | `{}` | Process name -> workspace number (1-based) applied when a window first appears. [Window rules](#window-rules) in `rules.json` are checked first; this is the fallback |

Attention: when a window on another workspace flashes its taskbar button, or shows itself or takes the foreground, Dashboard
does not switch to it. The `workspaces` widget puts a warning-colored underline on that workspace instead. The badge clears
when you visit the workspace (or the window closes or is moved). A window that showed itself is put back out of sight on its own
workspace; an app that keeps doing it (more than 3 times within 2 seconds) is left visible, and the next workspace switch
hides it again. A window that shows itself within a second after Dashboard hid it is also put back, without a badge.

Focus: after a switch or a move, focus goes to the workspace's last focused window, else its top-most one. When the
workspace has no window, focus goes to the desktop, so keystrokes never go to a window that was just hidden.

### `snap`

| Option | Default | Meaning |
| --- | --- | --- |
| `gap` | `8` | Pixels between snapped windows and screen edges |
| `centerWidth` | `0.6` | `center` width as fraction of the work area |
| `centerHeight` | `0.7` | `center` height as fraction of the work area |

### `launcher`

| Option | Default | Meaning |
| --- | --- | --- |
| `maxResults` | `8` | Rows shown |
| `extraFolders` | `[]` | Extra folders indexed for shortcuts, in addition to the Start Menu folders |
| `indexUserFiles` | `true` | Also index Desktop, Documents and Downloads (depth 3, 20000 entries max) |
| `backdrop` | `"acrylic"` | Window material behind the launcher page: `acrylic`, `mica`, `none` |

### `github`

The pull requests view. Saving config.json refreshes the view at once.

| Option | Default | Meaning |
| --- | --- | --- |
| `orgs` | `[]` | Organizations (or users) to search, e.g. `["acme", "acme-labs"]`. Empty: all of GitHub |
| `includeTeamRequests` | `false` | Also list PRs whose review was requested from one of your teams, not only from you by name |
| `useFakeData` | `false` | Show canned data instead of calling `gh` |
| `limit` | `30` | Maximum PRs per section (1-100) |
| `refreshSeconds` | `60` | How often the view refreshes (5 minimum) |

The view runs one `gh api graphql` search per refresh with gh's own sign-in. If an org needs SSO for your token, its
PRs are missing and the status line says why (`gh auth refresh` or authorize the token for that org).

### `apps`

Programs shown in the apps view. Paths may use environment variables (`%USERPROFILE%`). Missing files and folders are
skipped and logged. The view only starts what this section lists.

```jsonc
"apps": {
  "items": [
    { "path": "C:\\tools\\procexp64.exe", "name": "Process Explorer", "admin": true },
    { "path": "%LOCALAPPDATA%\\Programs\\foo\\foo.exe", "args": "--profile work" }
  ],
  "folders": [
    { "path": "C:\\tools" },
    { "path": "D:\\games", "recursive": true }
  ]
}
```

| Option | Default | Meaning |
| --- | --- | --- |
| `items[].path` | | The program |
| `items[].name` | file name | Label under the icon |
| `items[].args` | none | Command-line arguments |
| `items[].admin` | `false` | Start elevated (UAC prompt) |
| `folders[].path` | | Every `.exe` in the folder is listed (`unins*.exe` uninstallers are skipped) |
| `folders[].recursive` | `false` | Also scan subfolders (2000 programs max per folder) |

A program listed both ways appears once, with its `items` settings. Launch counts are kept in
`%LOCALAPPDATA%\MinShell\apps-history.json`.

### `keybinds`

A list of `{ "keys": "win+1", "command": "workspace 1" }`. Modifiers: `ctrl`, `alt`, `shift`, `win`. Exact modifier
match; the last duplicate wins; invalid entries are skipped with a warning. Setting `"keybinds": []` disables all binds.
`win+l` (any modifiers) is the OS lock screen and can never be bound.

Default keybinds (Win-based, so `alt+tab`, `alt+f`, `alt+e`, `alt+d`, `alt+space`, `alt+enter` and `alt+f4` keep their
native meaning in every app):

| Keys | Command |
| --- | --- |
| `win+1` .. `win+9` | `workspace 1..9` |
| `win+shift+1` .. `9` | `move-to-workspace 1..9` |
| `win+ctrl+right` / `win+ctrl+left` | `workspace-next` / `workspace-prev` |
| `win+alt+left/right/up/down` | `focus left/right/up/down` |
| `win+alt+shift+left/right/up/down` | `snap left/right/top/bottom` |
| `win+alt+c` | `center` |
| `win+alt+f` | `maximize-toggle` |
| `win+space` | `launcher` |
| `win+enter` | `terminal` |
| `win+e` | `explorer` |
| `win+alt+d` | `views-toggle` |
| `win+alt+r` | `reload-config` |
| `win+alt+s` | `sticky-toggle` |
| `ctrl+alt+shift+x` | `emergency-restore` |

There are no default binds for `minimize` and `close`: the native `win+down` and `alt+f4` cover them.

An old default keybind list (the alt-based one of earlier versions) is replaced automatically by the new defaults when
the config is loaded; only the `keybinds` property of config.json is rewritten and the original file is kept as
`config.json.bak`. A customised list is kept as it is, and each bind that takes over `alt+tab`, `alt+f`, `alt+e`,
`alt+d`, `alt+space`, `alt+enter` or `alt+f4` is logged as a warning.

## Window rules

File: `%USERPROFILE%\.dashboard\rules.json` (JSON, comments and trailing commas allowed). Hot reloaded when saved; a parse
or validation error keeps the previous rules and logs an error. The file is written atomically by Dashboard
(`remember-window`), and comments are lost when it does; edit by hand or with the commands below.

```json
{
  "rules": [
    {
      "name": "Slack on 3, right screen",
      "match": { "process": "slack", "class": null, "title": "regex or null" },
      "workspace": 3,
      "monitor": 2,
      "sticky": false,
      "ignore": false,
      "snap": "right",
      "maximize": false
    }
  ]
}
```

| Field | Meaning |
| --- | --- |
| `match.process` | Process name without `.exe`, case-insensitive |
| `match.class` | Window class, exact, case-insensitive |
| `match.title` | .NET regex, case-insensitive, unanchored (100 ms timeout) |
| `workspace` | Workspace number (1-based); out of range is ignored |
| `monitor` | `1`, `2`, ... counted left to right, then top to bottom, or `"primary"`. A monitor that does not exist leaves the window where it is. The window keeps its relative position and size inside the work area |
| `sticky` | Shown on every workspace (never hidden by switches, so it also appears in native alt+tab everywhere) |
| `ignore` | Never managed, like `ignoreProcesses` |
| `snap`, `maximize` | Applied after placement |

All given `match` fields must match, and a rule with no `match` field never matches. The first matching rule wins; when none
matches, `workspaces.assignRules` still applies.

The `rules` view (`view rules`, hidden by default) edits this file: reorder, edit and delete rules, add one, and Save
(invalid input is listed and nothing is written). Below the rules it lists the managed windows (process, class, title,
workspace, monitor, sticky) with a Remember button per window, which runs `remember-window` for it. When rules.json
changes on disk (`remember-window`, a hand edit) the page reloads it, unless you have unsaved edits: then it
says so and Refresh loads the file, discarding them. The page uses
`GET /api/rules`, `PUT /api/rules` (the whole document; validated, an empty body is rejected) and `GET /api/windows`; all
three need the shell to be enabled.

Rules are applied when a window first appears, not to windows that are already open when the shell starts (run
`apply-rules` for those). A window that no rule matched yet is re-evaluated when its title changes during the first 5 seconds
(browsers set their title late). Placement is skipped for windows hidden on another workspace, because moving them would
show them.

## Commands

`Dashboard.App.exe --cmd list-commands` prints the live list. Window commands act on the focused managed window.

| Command | Description |
| --- | --- |
| `workspace <N>` | Switch to workspace N (1-based) |
| `workspace-next`, `workspace-prev` | Next/previous workspace (wraps) |
| `move-to-workspace <N> [follow]` | Send the focused window to workspace N, optionally following it |
| `focus left\|right\|up\|down` | Focus the nearest window in that direction |
| `snap left\|right\|top\|bottom\|top-left\|top-right\|bottom-left\|bottom-right` | Snap the focused window (repeat left/right cycles 1/2, 1/3, 2/3) |
| `maximize-toggle` | Maximize or restore |
| `center` | Center at `snap.centerWidth` x `snap.centerHeight` |
| `minimize`, `close` | Minimize / `WM_CLOSE` |
| `sticky-toggle` | Show the focused window on every workspace, or back on its own (until restart) |
| `remember-window [0xHWND]` | Write a rule for the focused window, or for the given managed window (process + class, current workspace, monitor, sticky), at the top of `rules.json`, replacing an existing one |
| `forget-window` | Remove the rules whose match is exactly the focused window's process + class |
| `apply-rules` | Re-apply `rules.json` (and `assignRules`) to every current window |
| `move-to-monitor next\|prev` | Move the focused window to another monitor |
| `list-windows` | Log every managed window (workspace, process, rect) |
| `exec <program> [args...]` | Start a process |
| `terminal`, `explorer [path]` | Open the configured terminal / file manager |
| `launcher`, `launcher-show`, `launcher-hide` | Toggle / show / hide the launcher |
| `reload-config`, `open-config`, `open-log` | Reload, or open config / today's log in the default editor |
| `emergency-restore` | Show every hidden window and the Windows taskbar |
| `volume up\|down\|mute\|set <0-100>` | Master volume of the default output device |
| `view <id>`, `views-show`, `views-hide`, `views-toggle` | Show / hide dashboard views |
| `view-pin <id>` | Keep a dashboard view on top of every window, or stop (toggle) |
| `open-config-folder` | Open `%USERPROFILE%\.dashboard` (config and the `www` override folder) |
| `quit` | Exit (restores windows, taskbar, work area) |

## IPC

```powershell
Dashboard.App.exe --cmd "workspace 2"
Dashboard.App.exe --cmd "list-commands"
Dashboard.App.exe --cmd quit
```

One UTF-8 line in, response out over the named pipe `MinShell.Cmd.<username>` (current user only). The reply is `ok`
or `error: ...`; details of what happened are in the log. Exit code is 1 when no instance is running.

## Logs

Folder: `%LOCALAPPDATA%\MinShell\logs\minshell-yyyyMMdd.log` (the last 7 days are kept; `open-log` opens today's).

```
2026-11-15 12:00:00.123 [INF] [Workspaces] (T1) Workspace 1 -> 2 (command): showed 0, hid 3/3, show phase 0 ms, total 15 ms
```

Fields: timestamp, level (`DBG` `INF` `WRN` `ERR`), area tag (`App`, `Bar`, `BarData`, `Tray`, `Workspaces`, `Tracker`,
`Hotkeys`, `Launcher`, `Taskbar`, `Desktop`, `Startup`, `Shell`, `Commands`, `Ipc`, `Config`, `WindowCmd`, `Crash`, and the
dashboard's logger categories such as `MainForm` or `GitHubService`), managed thread id,
message. Exceptions follow on indented lines. Debug carries high-frequency detail, Info lifecycle and actions. Win32
failures include `GetLastWin32Error`. Raw keystrokes and launcher search text are never logged, only matched keybinds.
The client processes (`--cmd`, `--restore`) append to the same file, so their lines can interleave with the main
instance's. There is no size cap beyond the 7-day retention; lower `general.logLevel` if the Debug level is too chatty.

State files in `%LOCALAPPDATA%\MinShell\` (all removed on orderly exit; leftovers mean a crash and are used by
`--restore` / the next start): `hidden-windows.json`, `taskbar-state.json`, `workarea-state.json`. Also
`startup-session.json` (once-per-logon marker) and `crash-count.json` (crash-loop guard).

## Known limitations

- Shell mode, the desktop window, the tray host and multi-monitor behaviour have only been exercised in code review and
  single-monitor test runs, not as a real sign-in shell. The merged app was smoke-tested in a disconnected session
  (bar, launcher and views rendered; IPC and quit worked); hotkeys and AppBar mode were not exercised there.
- The `tray` widget only works in shell mode; in explorer mode explorer owns the notification area. Balloon
  notifications are not displayed. The AppBar/icon-position replies of the tray host are minimal.
- The desktop window shows the wallpaper and a small menu; there are no desktop icons and "show desktop" does not work.
- An attention badge does not clear when an app stops flashing: Windows sends the same notification for title changes, so it stays until you visit the workspace.
- Native alt+tab shows only the current workspace's windows plus sticky ones, because the others are hidden.
- Workspaces hide windows with `SW_HIDE`; windows of elevated (admin) processes cannot be hidden from a normal MinShell and
  stay visible on every workspace (logged as a warning).
- Store apps/UWP are not in the launcher index (only `.lnk`, `.url`, `.appref-ms` shortcuts and files).
- The `media` widget is not implemented. Right-clicking anywhere on the bar except a tray icon opens the bar menu. A
  changed `bar` section recreates the bars (brief flicker); other settings apply in place, and the launcher
  re-reads `/api/theme.css` without reloading.
- Each bar and the launcher is a WebView2 page, so memory use is higher than the old WPF MinShell (all pages share one
  browser process). The bar window refuses activation (`WS_EX_NOACTIVATE`, `MA_NOACTIVATE`), but whether WebView2 ever
  takes focus when the bar is clicked has not been verified interactively yet.
- The default binds take over Windows shortcuts that Dashboard swallows while it runs: `win+space` (input language switch),
  `win+e`, `win+ctrl+left/right` (Windows virtual desktops), `win+alt+d` (date flyout) and `win+alt+r` (Game Bar
  recording). Remove or change those entries in `keybinds` if you need them.
- `Alt` is injected to win the foreground lock on some focus changes, which can briefly show Alt key tips in some apps.
- `quit` in shell mode leaves no shell running; start `explorer.exe` from Task Manager if you want one.
- The low-level keyboard hook is reinstalled every 30 s as protection against Windows silently dropping hooks.
- A different `Winlogon\Shell` policy (machine-wide, Group Policy) may override the per-user value.
