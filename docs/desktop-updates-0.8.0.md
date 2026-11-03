# Desktop updates 0.8.0 - local validation

Prepared on 3 November 2026 on `feature/background-updates`. No public release,
tag, installation, app launch or installed-app restart was performed.

## Behavior

The native desktop checks the fixed public GitHub repository after a 20-second
startup delay and every six hours. Registered per-user installations download a
newer stable installer, bounded to 256 MiB and ten minutes. The metadata response
is limited to 1 MiB and twenty seconds; repeated checks are limited to once per
minute. No provider credentials, usage data or settings enter these requests.

Readiness requires the exact expected asset name and repository/tag URL,
GitHub SHA-256 digest, byte length and executable version. Redirects are bounded
and restricted to GitHub HTTPS asset hosts. Cache reuse and explicit installation
both reverify bytes. Unavailable digests fail closed. GitHub release metadata is
the trust source, not an independent publisher signature.

The desktop-only bridge accepts update actions from the exact local app page.
Phone/LAN browsers have only the manual download link. Portable/development
copies cannot silently replace themselves with an installed copy.

Clicking Restart to update starts the embedded helper with typed arguments. The
helper checks the registered target, installer, exact parent PID/start time/path,
exclusive update lock and positive ready/commit handoff. A reference to CU's
existing single-instance mutex blocks shortcut launches during replacement.
It waits for normal exit, uses NSIS `/S` with the registered directory, checks
exit status and installed version, releases the guard, then relaunches.
The PowerShell execution-policy override is child-process-only, not a persistent
policy change. Enforced policy failure leaves CU running before handoff.

No uninstaller, process kill, provider/relay/polling redesign, settings reset,
credential operation or history migration is added. NSIS extraction errors now
abort before shortcut/registration success. Failures can require the manual
installer; this existing installer does not offer transactional rollback. If
installer completion becomes uncertain, automatic relaunch is withheld.

## Checks performed

- 263 .NET tests passed, including 50 new updater/bridge cases. An initial run
  exposed uncaught InvalidDataException cases; explicit safe handling fixed all
  nine failures and the complete final suite passed with no warnings.
- 45 frontend tests passed, including the restart-only-after-click flow,
  bounded progress, safe fallback, retry acknowledgement and extraction guard.
- 58 Windows PowerShell 5.1 handoff checks passed. All process, installer, UI and
  real named-mutex operations were replaced with isolated synthetic fixtures.
- Independent source review cleared the native-page, shutdown, positive-commit,
  installer-completion and single-instance handoff fixes.
- Windows Release build succeeded with zero warnings/errors. The complete
  `release.ps1 0.8.0 -DryRun -NoRelaunch` pipeline built the installer and ZIP and
  passed the existing payload and executable-version gates.
- Read-only PE-resource inspection verified that the compiled embedded helper
  exactly matches reviewed source. ZIP updater UI bytes also match source.
- Public GitHub v0.7.4 installer metadata includes the required SHA-256 digest.
  No release asset was downloaded or executed by this validation.
- Existing bounded retention kept 0.8.0 and 0.7.4 and removed only the obsolete
  0.7.3 package pair and renamed old dist executable. Source and Git history
  remain available; older packages can be rebuilt.

## Local artifacts

| File | SHA-256 |
| --- | --- |
| `ClaudeUsage-v0.8.0-win-x64.zip` | `05D2BABA25A9179D0EB19CD00FCCDF02C20A426CE5DF0C8F6E972FF44193C4A7` |
| `installer/Output/ClaudeUsage-Setup-0.8.0.exe` | `678FA08C3C2504D8195D83BA0ACE42D11FE374770718FE91DD1BA4CB0D2F3F13` |

## Remaining real-client checks

Important:

1. After separately approved initial installation, confirm the existing shortcut,
   settings, usage/history and provider status remain intact.
2. Against a genuinely newer published release, confirm automatic download ends
   at Restart to update, and the explicit click upgrades/reopens the same install.

Nice to have:

- Confirm a phone/LAN view offers no desktop installation control.

The native WebView, actual installer execution and live end-to-end update remain
unverified here: the owner did not request running or installing the app in this
task. Publishing the release and installing the initial updater-enabled build
remain separate approval steps.
