# Window placement 0.8.1

Prepared on 3 November 2026 on `fix/window-placement`, based on the unreleased
0.8.0 updater. The original desktop had fixed 420x720 startup dimensions and
CenterScreen placement, with no persistence implementation.

## Change

- Save the native normal rectangle and maximized preference in a separate
  `%APPDATA%\ClaudeUsage\window-placement.json` file, not the shared account
  settings or LAN settings response.
- Pair GetWindowPlacement and SetWindowPlacement workspace coordinates to avoid
  mixing WPF DPI coordinates or accumulating taskbar offsets. Windows adjusts
  completely off-screen saved placement for the current monitor configuration.
- Restore at native source initialization before normal startup saving begins.
  Save with a 400ms debounce after move/resize/state changes, and flush before
  closing/hiding or quitting, including updater-triggered shutdown.
- Never reopen minimized. Track the last non-minimized maximized preference
  explicitly: GetWindowPlacement does not reliably supply the restore flag.
- Validate bounded schema-1 JSON and geometry with overflow-safe arithmetic;
  corrupted/unknown preferences fall back to existing defaults without read-time
  rewrites. Replace the preference atomically and preserve the previous record
  if a save fails.
- Preferences reset suppresses subsequent saves for the current window so exit
  cannot recreate the deleted preference. Uninstall names only this additional
  preference file; usage history remains protected.

Provider, authentication, relay and updater acquisition code is unchanged.

## Validation

- Full .NET suite: 297 passed, including 34 new placement/storage/state cases.
- Full frontend suite: 45 passed.
- Windows Release build: zero warnings/errors.
- Complete local release dry run built the 0.8.1 installer and ZIP and passed
  executable version, payload and package checks, without publication or launch.
- The existing retention policy kept only 0.8.1/0.8.0 package pairs and removed
  superseded generated files; source and Git history remain available.
- Independent review identified the native minimized/maximized flag issue;
  explicit prior-state tracking and five zero-flag regressions address it.

The verified installer SHA-256 is
`2D58FB73AF15A449FA6C0D03D6CBCC4E93C27DAA60A13A96A7FB08A8B06581DD`.

## Installation status

The owner approved installation at the existing shortcut target and a normal
restart preserving settings/history. The target is the registered per-user
`%LOCALAPPDATA%\Programs\ClaudeUsage\ClaudeUsage.exe`; the existing desktop
shortcut points there. Installed version was 0.7.3.0 at preflight.

The first guarded installation attempt refused before creating backups or
changing any files because the installed CU process was still running. The
Windows control helper could not reliably access the tray Quit action. The owner
has been asked to quit normally; no process was killed, no settings/history was
reset and no installer was executed. Activation remains pending. Before actual
installation, create and verify a private program/data backup, then verify the
installed payload and unchanged data/shortcut before normal relaunch.

## Owner checks after installation

Important:

1. Move and resize CU, quit from its tray menu, and reopen using the same desktop
   shortcut. Confirm position and size are restored.
2. Confirm settings, saved history and provider status remain available.

Nice to have:

- Maximize, minimize, quit, and reopen: it should reopen maximized, not minimized.
- Disconnect a previously used monitor: CU should remain reachable on a display.

Actual native restart/monitor geometry remains an owner check until the approved
installation and hands-on verification; no screenshots were taken.
