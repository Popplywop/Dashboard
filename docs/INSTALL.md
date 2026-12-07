# Installing Dashboard

Dashboard installs per user: no admin rights, nothing machine-wide. The scripts below copy the app to
`%LOCALAPPDATA%\Programs\Dashboard`, add a Start menu shortcut, and optionally start it when you sign in.

- [Requirements](#requirements)
- [Install](#install)
- [Pick how it starts](#pick-how-it-starts): with Windows (taskbar replacement) or as your shell
- [Upgrade](#upgrade)
- [Uninstall](#uninstall)
- [Moving from MinShell](#moving-from-minshell)
- [Where things live](#where-things-live)
- [Troubleshooting](#troubleshooting)

## Requirements

| What | Why | Check |
| --- | --- | --- |
| Windows 11 | Tested there. Windows 10 is untested (the window backdrops in particular need 11). | `winver` |
| .NET 11 SDK | To build from source. Not needed if you install an already published folder. | `dotnet --list-sdks` shows `11.x` |
| .NET 11 Desktop Runtime | The app is framework-dependent. Included with the SDK. | `dotnet --list-runtimes` shows `Microsoft.WindowsDesktop.App 11.x` |
| WebView2 runtime | The bar, launcher and views are web pages. Part of Windows 11. Without it, keybinds and workspaces still work but no bar is shown. | `install.ps1` reports the version |

Downloads: [.NET 11](https://dotnet.microsoft.com/download/dotnet/11.0),
[WebView2](https://developer.microsoft.com/microsoft-edge/webview2/).

`install.ps1` checks the runtime and WebView2 for you and stops with a clear message if the runtime is missing.

## Install

From a clone of the repository:

```powershell
pwsh -File scripts\install.ps1 -StartAtSignIn -Start
```

This builds a Release version (`scripts\publish.ps1`), copies it to `%LOCALAPPDATA%\Programs\Dashboard`, creates
`Start menu > Dashboard`, puts a shortcut in your Startup folder (`-StartAtSignIn`) and starts it (`-Start`).

From a folder someone already published (no SDK needed):

```powershell
pwsh -File scripts\install.ps1 -SourceDir D:\Downloads\Dashboard -StartAtSignIn
```

| Option | Meaning |
| --- | --- |
| `-StartAtSignIn` | Shortcut in your Startup folder, so Dashboard starts when you sign in. Leave it out to start it yourself. |
| `-Start` | Start Dashboard when the install is done. |
| `-SourceDir <folder>` | Install this published folder instead of building from source. |
| `-InstallDir <folder>` | Install somewhere else. The folder must be empty, missing, or an earlier Dashboard install; the script refuses any other folder, because installing mirrors the folder (files that are not part of the app are removed). |
| `-NoStartMenuShortcut` | Skip the Start menu shortcut. |

Windows PowerShell 5.1 works too (`powershell -ExecutionPolicy Bypass -File scripts\install.ps1 ...`). If scripts are
blocked by your execution policy, add `-ExecutionPolicy Bypass` as shown.

On first start Dashboard writes its settings to `%USERPROFILE%\.dashboard\config.json` (see
[Configuration](../README.md#configuration)). It hides the Windows taskbar and shows its own bar; quit it from the
bar's right-click menu to get the taskbar back.

**Before your first sign-in with it, read [How to recover](../README.md#how-to-recover-read-this-before-installing-as-shell).**
The short version: `Ctrl+Alt+Shift+X` shows every hidden window and the taskbar, and `Ctrl+Shift+Esc` > *Run new task* >
`explorer.exe` always gets you a normal desktop back.

## Pick how it starts

| | Taskbar replacement (recommended) | Shell mode |
| --- | --- | --- |
| What runs | explorer.exe **and** Dashboard | Dashboard **instead of** explorer.exe |
| Start at sign-in | `install.ps1 -StartAtSignIn` | `install-shell.ps1` (below) |
| Windows taskbar | Hidden while Dashboard runs, back when it quits | Not running |
| Notification area icons | Stay with explorer; the `tray` widget is empty | Shown in the `tray` widget |
| Desktop icons, File Explorer windows | Normal | No desktop icons; File Explorer windows still open |
| If Dashboard quits or crashes | You have the normal Windows taskbar again | No shell until you start one (it relaunches itself after a crash, and after 3 crashes in 5 minutes starts Task Manager and explorer.exe) |
| Risk | Low | Higher: read [How to recover](../README.md#how-to-recover-read-this-before-installing-as-shell) first |

### Shell mode

Install first (without `-StartAtSignIn`), then point your sign-in shell at the installed exe:

```powershell
pwsh -File scripts\install.ps1
pwsh -File scripts\install-shell.ps1 -ExePath "$env:LOCALAPPDATA\Programs\Dashboard\Dashboard.App.exe"   # type YES
# sign out and back in
```

`install-shell.ps1` changes only the per-user value
`HKCU\Software\Microsoft\Windows NT\CurrentVersion\Winlogon\Shell` and backs up the previous value to
`%LOCALAPPDATA%\MinShell\shell-backup.json`. Use the installed path, not the repository's `publish\` folder: the next
build would replace the exe under your running shell. Group Policy can override the per-user value on managed machines.

To go back to explorer: `pwsh -File scripts\uninstall-shell.ps1`, then sign out and back in.

## Upgrade

```powershell
git pull
pwsh -File scripts\install.ps1
```

Run the same install again. It quits the running Dashboard (your hidden windows and the taskbar come back), replaces
the files, and starts it again if it was running. Your settings, rules and view layout are not in the install folder and
are kept. Start at sign-in and shell mode keep working, because the exe path does not change.

If you edited `appsettings.json` in the install folder (for example the GitHub settings), your copy is kept and the new
default is written next to it as `appsettings.default.json`; compare the two after an upgrade.

If the install says Dashboard did not quit, quit it from the bar menu (or `Dashboard.App.exe --cmd quit`) and run it
again.

## Uninstall

1. If Dashboard is your shell: `pwsh -File scripts\uninstall-shell.ps1`, then sign out and back in. (`uninstall.ps1`
   refuses until you have done this, so you never sign in to no shell.)
2. Remove the app:

   ```powershell
   pwsh -File scripts\uninstall.ps1
   ```

   This quits Dashboard, removes the Start menu and Startup shortcuts that point to the install, and deletes
   `%LOCALAPPDATA%\Programs\Dashboard`. Your settings, rules and logs stay.
3. To delete those too, add `-RemoveUserData` (asks you to type YES). It removes `%USERPROFILE%\.dashboard`,
   `%LOCALAPPDATA%\Dashboard` and `%LOCALAPPDATA%\MinShell`. It refuses while `shell-backup.json` still exists, because
   that file is your way back to your original shell. `%USERPROFILE%\.minshell` (the old MinShell config) is left alone.

If you installed with `-InstallDir`, pass the same `-InstallDir` to `uninstall.ps1`.

## Moving from MinShell

Dashboard replaces the standalone MinShell app. They cannot run at the same time (they share the single-instance lock
and the command pipe), and `install.ps1` stops if MinShell is running.

1. Quit MinShell and remove however you started it at sign-in (its Startup shortcut or Run entry).
2. Install Dashboard as above.
3. If MinShell was your shell, run `install-shell.ps1 -ExePath <installed Dashboard.App.exe>` and sign out and in. The
   backup of your original shell is kept, so `uninstall-shell.ps1` later still restores explorer.exe (or whatever you
   had before MinShell), not MinShell.
4. Your settings come along: on first start Dashboard copies `%USERPROFILE%\.minshell` to `%USERPROFILE%\.dashboard`
   once and leaves the old folder untouched. If you still had MinShell's old default keybinds (alt+1, alt+tab, ...), they
   are replaced by the new Win-key defaults; the original file is kept as `config.json.bak`. Delete `.minshell` yourself
   once you are happy.

## Where things live

| Path | What | Removed by |
| --- | --- | --- |
| `%LOCALAPPDATA%\Programs\Dashboard` | The app | `uninstall.ps1` |
| Start menu `Dashboard`, Startup folder `Dashboard` | Shortcuts | `uninstall.ps1` |
| `%USERPROFILE%\.dashboard` | `config.json`, `rules.json`, `www\` overrides | `uninstall.ps1 -RemoveUserData` |
| `%LOCALAPPDATA%\Dashboard` | View layout, WebView2 profile | `uninstall.ps1 -RemoveUserData` |
| `%LOCALAPPDATA%\MinShell` | Logs, recovery files, `shell-backup.json` | `uninstall.ps1 -RemoveUserData` (after `uninstall-shell.ps1`) |
| `HKCU\...\Winlogon\Shell` | Shell mode only | `uninstall-shell.ps1` |

## Troubleshooting

- **Nothing happens when I start it.** Look at today's log, `%LOCALAPPDATA%\MinShell\logs\minshell-yyyyMMdd.log`. A
  second start while one is running exits on purpose (single instance); `Dashboard.App.exe --cmd list-commands` answers
  if one is running.
- **No bar, but keybinds work.** WebView2 is missing or failed to start; the log says which. Install the WebView2
  runtime.
- **Windows are missing or the taskbar is gone after a crash.** `Dashboard.App.exe --restore` (safe to run any time),
  or `Ctrl+Alt+Shift+X` while it runs.
- **"does not look like a Dashboard install".** `-InstallDir` points at a folder with other files in it. Pick an empty
  or new folder.
- **The script is blocked.** Run it with `-ExecutionPolicy Bypass` as in the examples, or unblock the files
  (`Get-ChildItem scripts -Recurse | Unblock-File`) if you downloaded the repository as a zip.
