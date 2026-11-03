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
changing any files because CU was still running. The Windows control helper
could not reliably access the tray Quit action. The owner then confirmed a normal
tray Quit; no process was killed and no settings/history was reset.

Installation completed at the existing shortcut target with installer exit code
zero and installed FileVersion 0.8.1.0. A private owner/SYSTEM-only backup at
`%LOCALAPPDATA%\ClaudeUsage\backups\pre-0.8.1-20261103T153104Z-1b8ee5cd`
contains 38 verified program/data files, including all 14 application-data files.
The WebView profile was left in place, not deleted or replaced.

All 23 dist payload files match installed SHA-256 hashes. The desktop shortcut
remains byte-identical with the same target. Every backed-up application-data
file was byte-identical before normal relaunch. After startup, settings remain
byte-identical and all seven pre-existing JSONL history prefixes remain intact.
One installed CU process (PID 36096 at verification) has its normal main window,
the actual API reports 0.8.1 and Codex status is live. No public release or tag
was created. The existing 0.8.0 automatic-download/restart feature is included;
future live update handoff remains as limited in its own validation report.

## Owner checks after installation

Important:

1. Move and resize CU, quit from its tray menu, and reopen using the same desktop
   shortcut. Confirm position and size are restored.
2. Confirm settings, saved history and provider status remain available.

Nice to have:

- Maximize, minimize, quit, and reopen: it should reopen maximized, not minimized.
- Disconnect a previously used monitor: CU should remain reachable on a display.

Hands-on native geometry restoration across a subsequent quit/reopen and actual
monitor/DPI changes remain owner checks; no screenshots were taken.
