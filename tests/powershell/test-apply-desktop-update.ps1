# Validation-only synthetic fixtures. This never starts the helper transaction or an installer.
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'tools\apply-desktop-update.ps1')

$script:Checks = 0
function Assert-Test ($Condition, [string] $Message) {
    if (-not $Condition) { throw "FAIL: $Message" }
    $script:Checks++
}
function Assert-Throws ([scriptblock] $Action, [string] $Message) {
    $threw = $false
    try { & $Action | Out-Null } catch { $threw = $true }
    Assert-Test $threw $Message
}
function Get-ItemProperty {
    param([string] $LiteralPath, [string] $Name)
    return [pscustomobject]@{ InstallDir = $script:RegisteredDirectory }
}
function Get-UpdateVersion ([string] $Path) {
    if ((Split-Path -Leaf $Path) -eq 'ClaudeUsage.exe') { return [version] $script:CurrentVersion }
    return [version] $script:InstallerVersion
}

$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('ClaudeUsage-handoff-tests-' + [guid]::NewGuid().ToString('N'))
$targetDirectory = Join-Path $testRoot 'custom installation with spaces'
$cache = Join-Path $testRoot 'cache'
$outside = Join-Path $testRoot 'outside'
try {
    foreach ($directory in @($targetDirectory, $cache, $outside)) { $null = New-Item -ItemType Directory -Path $directory }
    $target = Join-Path $targetDirectory 'ClaudeUsage.exe'
    $setup = Join-Path $cache 'ClaudeUsage-Setup-1.2.3.exe'
    [IO.File]::WriteAllText($target, 'synthetic target - never executed')
    [IO.File]::WriteAllText($setup, 'synthetic installer - never executed')
    $hash = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash
    $script:RegisteredDirectory = $targetDirectory
    $script:CurrentVersion = '1.2.2'
    $script:InstallerVersion = '1.2.3'
    Assert-UpdateRequest $setup $target '1.2.3' $hash $cache
    $script:Checks++
    Assert-Test ((Assert-UpdateTarget $target) -eq $target) 'Registered custom paths with spaces are supported.'
    foreach ($version in @('1.2.2', '1.2.1', '1.2', '1.2.3.4', 'v1.2.3', '1.2.3-beta', '01.2.3', '../1.2.3', '1.2.3;evil')) {
        Assert-Throws { Assert-UpdateRequest $setup $target $version $hash $cache } "Rejects version $version."
    }
    foreach ($invalidHash in @('', ('sha256:' + $hash), 'abc', ('g' * 64))) {
        Assert-Throws { Assert-UpdateRequest $setup $target '1.2.3' $invalidHash $cache } 'Rejects malformed digest.'
    }
    Assert-Throws { Assert-UpdateRequest $setup $target '1.2.3' ('0' * 64) $cache } 'Rejects hash mismatch.'
    $script:InstallerVersion = '1.2.4'
    Assert-Throws { Assert-UpdateRequest $setup $target '1.2.3' $hash $cache } 'Rejects installer version mismatch.'
    $script:InstallerVersion = '1.2.3'
    $script:CurrentVersion = '1.2.3'
    Assert-Throws { Assert-UpdateRequest $setup $target '1.2.3' $hash $cache } 'Rejects reinstall of the current version.'
    $script:CurrentVersion = '1.2.4'
    Assert-Throws { Assert-UpdateRequest $setup $target '1.2.3' $hash $cache } 'Rejects downgrade.'
    $script:CurrentVersion = '1.2.2'
    $otherSetup = Join-Path $outside 'ClaudeUsage-Setup-1.2.3.exe'
    [IO.File]::WriteAllText($otherSetup, 'synthetic installer - never executed')
    Assert-Throws { Assert-UpdateRequest $otherSetup $target '1.2.3' $hash $cache } 'Rejects installer outside cache.'
    Assert-Throws { Assert-UpdateRequest $setup $target '1.2.4' $hash $cache } 'Rejects installer filename mismatch.'
    $script:RegisteredDirectory = $outside
    Assert-Throws { Assert-UpdateTarget $target } 'Rejects an executable outside the registered directory.'
    $script:RegisteredDirectory = $targetDirectory
    Assert-Throws { Assert-UpdateTarget (Join-Path $targetDirectory 'Other.exe') } 'Rejects wrong target filename.'
    Assert-Throws { Assert-UpdatePath '.\relative.exe' } 'Rejects relative paths.'
    $link = Join-Path $testRoot 'linked-cache'
    $null = New-Item -ItemType Junction -Path $link -Target $cache
    try { Assert-Throws { Assert-UpdatePath (Join-Path $link 'ClaudeUsage-Setup-1.2.3.exe') } 'Rejects linked ancestor.' }
    finally { [IO.Directory]::Delete($link) }

    $source = Get-Content -LiteralPath (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'tools\apply-desktop-update.ps1') -Raw
    Assert-Test ($source.Contains('$parent.WaitForExit(90000)')) 'Waits for the identified parent without killing it.'
    Assert-Test ($source.Contains('$parent.StartTime.ToUniversalTime().Ticks -ne $ParentStartTicks')) 'Checks parent creation time.'
    Assert-Test ($source.Contains('$parent.Path -ne $TargetExe')) 'Checks parent executable identity.'
    Assert-Test ($source.Contains('[IO.FileShare]::None')) 'Acquires exclusive update transaction lock.'
    Assert-Test ($source.Contains('[IO.FileShare]::Read')) 'Holds installer against replacement.'
    Assert-Test ($source.Contains("'/S /D=' + (Split-Path -Parent `$Target)")) 'Uses NSIS final unquoted destination.'
    Assert-Test ($source.Contains('$installerProcess.WaitForExit()')) 'Waits for installer completion before restarting.'
    Assert-Test ($source.Contains('$exitCode -ne 0')) 'Checks installer exit status.'
    Assert-Test ($source.Contains("[Threading.Mutex]::OpenExisting('Local\ClaudeUsage_SingleInstance_v1')")) 'References the existing single-instance guard without acquiring or recreating it.'
    Assert-Test (-not ($source -match '\bStop-Process\b|taskkill|--uninstall|--purge|Remove-Item[^\r\n]*-Recurse')) 'Has no kill, uninstall, purge or recursive-delete path.'

    # Execute the real handoff state machine with every process/UI action replaced.
    # Only temporary fixture files are opened; no installer/application can run.
    $script:CacheFixture = $cache
    $script:CommitWait = ${function:Wait-UpdateCommit}
    function Get-UpdateCacheDirectory { return $script:CacheFixture }
    function Wait-UpdateCommit ([string] $Path) { & $script:CommitWait $Path 60 }
    function Get-UpdateParentProcess ([int] $ProcessId) { return $script:ParentFixture }
    function Open-UpdateInstanceGuard {
        $script:Calls.Add('guard-open')
        if ($script:MissingInstanceGuard) { throw 'Synthetic missing parent guard.' }
        $guard = [pscustomobject]@{}
        $guard | Add-Member -MemberType ScriptMethod -Name Dispose -Value { $script:Calls.Add('guard-release') }
        return $guard
    }
    function Invoke-UpdateInstallerProcess ([string] $Installer, [string] $Target, [string] $Cache) {
        $script:Calls.Add('install')
        if ($script:SimulateUnknownInstaller) {
            $script:InstallerCompletionUncertain = $true
            throw 'Synthetic installer wait failure.'
        }
        $writeDenied = $false
        try {
            $attempt = [IO.File]::Open($Installer, [IO.FileMode]::Open, [IO.FileAccess]::Write, [IO.FileShare]::ReadWrite)
            $attempt.Dispose()
        } catch { $writeDenied = $true }
        Assert-Test $writeDenied 'Installer bytes stay read-locked during the transaction.'
        $script:CurrentVersion = $script:PostInstallVersion
        return $script:InstallerExitCode
    }
    function Start-UpdateApplication ([string] $Target) { $script:Calls.Add('restart') }
    function Show-UpdateFailure { $script:Calls.Add('failure-message') }
    function Initialize-Scenario ([bool] $Commit = $true) {
        $script:InstallerPath = $setup
        $script:TargetExe = $target
        $script:ExpectedVersion = '1.2.3'
        $script:ExpectedSha256 = $hash
        $script:ParentProcessId = 123
        $script:ParentStartTicks = [DateTime]::Parse('2026-01-01T12:00:00Z').ToUniversalTime().Ticks
        $script:HandoffId = [guid]::NewGuid().ToString('N')
        $script:RegisteredDirectory = $targetDirectory
        $script:CurrentVersion = '1.2.2'
        $script:InstallerVersion = '1.2.3'
        $script:PostInstallVersion = '1.2.3'
        $script:InstallerExitCode = 0
        $script:SimulateUnknownInstaller = $false
        $script:MissingInstanceGuard = $false
        $script:ParentWillExit = $true
        $script:Calls = New-Object 'Collections.Generic.List[string]'
        $script:ParentFixture = [pscustomobject]@{
            Path = $target; StartTime = [DateTime]::Parse('2026-01-01T12:00:00Z'); Handle = 1
        }
        $script:ParentFixture | Add-Member -MemberType ScriptMethod -Name WaitForExit -Value {
            param([int] $Milliseconds)
            $script:Calls.Add('parent-wait')
            return $script:ParentWillExit
        }
        if ($Commit) { [IO.File]::WriteAllText((Join-Path $cache ($script:HandoffId + '.commit')), 'commit') }
    }
    Initialize-Scenario
    Assert-Test ((Invoke-DesktopUpdate) -eq 0) 'Committed update transaction succeeds.'
    Assert-Test (($script:Calls -join ',') -eq 'guard-open,parent-wait,install,guard-release,restart') 'Successful update holds the guard through installation and releases before restarting.'
    Assert-Test (-not (Test-Path -LiteralPath (Join-Path $cache ($script:HandoffId + '.commit')))) 'Helper cleans its commit marker.'
    Initialize-Scenario $false
    Assert-Test ((Invoke-DesktopUpdate) -eq 1) 'Absent commit fails safely even for an already-exiting parent.'
    Assert-Test (($script:Calls -join ',') -eq 'guard-open,guard-release') 'Uncommitted helper releases its guard without waiting, installing or restarting.'
    [IO.File]::WriteAllText((Join-Path $cache ($script:HandoffId + '.commit')), 'commit')
    Assert-Test (($script:Calls -join ',') -eq 'guard-open,guard-release') 'A late commit cannot revive the completed uncommitted helper.'
    Initialize-Scenario
    $script:ParentWillExit = $false
    Assert-Test ((Invoke-DesktopUpdate) -eq 1) 'Parent exit timeout fails safely.'
    Assert-Test (($script:Calls -join ',') -eq 'guard-open,parent-wait,guard-release') 'Timed-out parent is never killed, installed over or relaunched; guard is released.'
    Initialize-Scenario
    $script:ParentStartTicks++
    Assert-Test ((Invoke-DesktopUpdate) -eq 1) 'Reused or mismatched parent identity is rejected.'
    Assert-Test ($script:Calls.Count -eq 0) 'Mismatched parent cannot reach installation.'
    Initialize-Scenario
    $script:MissingInstanceGuard = $true
    Assert-Test ((Invoke-DesktopUpdate) -eq 1) 'Missing existing single-instance guard refuses the handoff.'
    Assert-Test (($script:Calls -join ',') -eq 'guard-open') 'Missing guard cannot acknowledge readiness, wait, install or restart.'
    Initialize-Scenario
    $script:InstallerExitCode = 1
    Assert-Test ((Invoke-DesktopUpdate) -eq 1) 'Installer failure is not reported as success.'
    Assert-Test (($script:Calls -join ',') -eq 'guard-open,parent-wait,install,guard-release,restart,failure-message') 'Installer failure releases the guard before normal recovery and explanation.'
    Initialize-Scenario
    $script:PostInstallVersion = '1.2.2'
    Assert-Test ((Invoke-DesktopUpdate) -eq 1) 'Wrong installed version is not reported as success.'
    Assert-Test (($script:Calls -join ',') -eq 'guard-open,parent-wait,install,guard-release,restart,failure-message') 'Wrong-version result releases the guard before recovery.'
    Initialize-Scenario
    $script:SimulateUnknownInstaller = $true
    Assert-Test ((Invoke-DesktopUpdate) -eq 1) 'Unknown installer completion fails safely.'
    Assert-Test (($script:Calls -join ',') -eq 'guard-open,parent-wait,install,failure-message,guard-release') 'Unknown live installer never races an application restart and final cleanup releases the guard.'
    Initialize-Scenario
    $transactionLock = [IO.File]::Open((Join-Path $cache 'update.lock'), [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    try { Assert-Test ((Invoke-DesktopUpdate) -eq 1) 'Concurrent update transaction is refused.' }
    finally { $transactionLock.Dispose() }
    Assert-Test ($script:Calls.Count -eq 0) 'Concurrent helper cannot install or close another session.'
    Write-Host "PASS: $script:Checks update handoff safety checks."
}
finally {
    if ((Split-Path -Leaf $testRoot) -notlike 'ClaudeUsage-handoff-tests-*' -or
        (Split-Path -Parent $testRoot).TrimEnd('\') -ne ([IO.Path]::GetTempPath()).TrimEnd('\')) { throw 'Invalid test cleanup target.' }
    if (Test-Path -LiteralPath $testRoot) { Remove-Item -LiteralPath $testRoot -Recurse -Force }
}
