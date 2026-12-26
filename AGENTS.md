# AGENTS.md

Instructions for AI coding agents (Claude Code, Codex, etc.) working in this repository.

## Local app updates: install to the real installation directory

This app registers a persistent per-user install at `HKCU\Software\DabbleLabs-UK\ClaudeUsage`
(value `InstallDir`, normally `%LOCALAPPDATA%\Programs\ClaudeUsage`). That installed
copy is what auto-launches and persists day to day -- it is the "real" running app
from the user's point of view.

Publishing to `dist\` and relaunching `dist\ClaudeUsage.exe` is a throwaway dev build.
It is useful for quickly verifying a change works, but it is NOT a completed
installation. Once that process is closed (or the user's actual installed copy
reasserts itself, e.g. after a restart), any fix that only ever lived in `dist\`
silently disappears from the app the user actually uses, while the installed copy
stays on its old version indefinitely.

This caused a real incident: a UI text fix (moving a rounding-caveat string off a
home-screen card) was implemented, tested and verified via `dist\`, and reported as
done. The real installed copy was never updated, so days later the user saw the "old"
behavior again and reasonably reported the fix as having "reappeared" -- it had never
actually reached the app they use.

### Workflow for any local-only fix/update task (not cutting a release)

1. `dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o dist`
2. Confirm `dist\ClaudeUsage.exe`'s FileVersion matches the version you just built
   (`(Get-Item dist\ClaudeUsage.exe).VersionInfo.FileVersion`).
3. Stop any running `ClaudeUsage.exe` process(es)
   (`Get-Process ClaudeUsage -ErrorAction SilentlyContinue | Stop-Process -Force`).
4. Read the real install directory from the registry -- do not assume the path:
   `Get-ItemProperty -Path "HKCU:\Software\DabbleLabs-UK\ClaudeUsage"` (value
   `InstallDir`). Copy the published `dist\` output over that directory.
   This does not touch settings/history, which live separately under
   `%APPDATA%\ClaudeUsage\settings.json` -- verify that file's contents (key count,
   values such as `cardOrder`) are unchanged after the copy.
5. Relaunch the app FROM THE INSTALLED PATH, not from `dist\`.
6. Verify, before reporting the task done:
   - the running process's `Path` points at the installed directory (e.g.
     `Get-Process ClaudeUsage | Select-Object Path`), and
   - `GET /api/version` (http://localhost:5005/api/version) reports the version you
     just built.
   Both must match. A `dist\`-only build-and-relaunch, with nothing copied into the
   real install directory, is not a completed installation and must not be reported
   as one.

## Public GitHub releases stay separately gated

The workflow above is about updating the user's own local machine only. It is NOT the
same as cutting a public release (`gh release create`, pushing a version tag, or
running `release.ps1` without `-DryRun`). Never do that without the user's explicit
per-release confirmation (e.g. "release it") -- see the root CLAUDE.md policy and this
repo's README "Cutting a release" section. A general instruction to fix or update the
app is not release authorization.
