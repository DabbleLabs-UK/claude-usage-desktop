# Embedded desktop-only helper. Dot-sourcing exposes validation for isolated tests.
[CmdletBinding()]
param(
    [string] $InstallerPath,
    [string] $TargetExe,
    [string] $ExpectedVersion,
    [string] $ExpectedSha256,
    [int] $ParentProcessId,
    [long] $ParentStartTicks,
    [string] $HandoffId
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Assert-UpdatePath ([string] $Path) {
    if (-not [IO.Path]::IsPathRooted($Path)) { throw 'Absolute path required.' }
    $full = [IO.Path]::GetFullPath($Path)
    $cursor = $full
    while ($cursor) {
        if (Test-Path -LiteralPath $cursor) {
            if ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw 'Linked update paths are not supported.'
            }
        }
        $cursor = Split-Path -Parent $cursor
    }
    return $full
}

function Get-UpdateVersion ([string] $Path) {
    $text = (Get-Item -LiteralPath $Path).VersionInfo.FileVersion
    if ($text -notmatch '^(\d+\.\d+\.\d+)(\.\d+)?$') { throw 'Invalid file version.' }
    return [version] $Matches[1]
}

function Assert-UpdateTarget ([string] $Target) {
    $full = Assert-UpdatePath $Target
    $directory = [IO.Path]::GetFullPath((Get-ItemProperty -LiteralPath 'HKCU:\Software\DabbleLabs-UK\ClaudeUsage' -Name InstallDir).InstallDir).TrimEnd('\')
    $userDirectory = [Environment]::GetFolderPath('UserProfile').TrimEnd('\')
    if ($directory -eq [IO.Path]::GetPathRoot($directory).TrimEnd('\') -or $directory -eq $userDirectory -or
        $full -ne (Join-Path $directory 'ClaudeUsage.exe') -or
        -not (Test-Path -LiteralPath $full -PathType Leaf)) { throw 'Unregistered update target.' }
    return $full
}

function Assert-UpdateRequest ([string] $Installer, [string] $Target, [string] $Version, [string] $Hash, [string] $Cache) {
    if ($Version -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$' -or
        $Hash -notmatch '^[0-9a-fA-F]{64}$') { throw 'Invalid update metadata.' }
    $null = Assert-UpdateTarget $Target
    $installerFull = Assert-UpdatePath $Installer
    $cacheFull = Assert-UpdatePath $Cache
    if ($installerFull -ne (Join-Path $cacheFull "ClaudeUsage-Setup-$Version.exe")) { throw 'Invalid installer cache path.' }
    if ((Get-UpdateVersion $installerFull) -ne [version] $Version -or
        [version] $Version -le (Get-UpdateVersion $Target)) { throw 'Invalid update version.' }
    if ((Get-FileHash -LiteralPath $installerFull -Algorithm SHA256).Hash -ne $Hash) { throw 'Installer hash mismatch.' }
}

function Start-UpdateApplication ([string] $Target) {
    $null = Assert-UpdateTarget $Target
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = $Target
    $start.WorkingDirectory = Split-Path -Parent $Target
    $start.UseShellExecute = $false
    $null = [Diagnostics.Process]::Start($start)
}

function Get-UpdateCacheDirectory {
    return (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'ClaudeUsage\updates')
}

function Get-UpdateParentProcess ([int] $ProcessId) { return (Get-Process -Id $ProcessId -ErrorAction Stop) }

function Open-UpdateInstanceGuard {
    # Keep the app's existing kernel object alive after its owner exits. The desktop
    # guard tests createdNew, so a shortcut launch cannot enter partially replaced files.
    # Do not create, acquire ownership of, release ownership of, or signal this mutex.
    return [Threading.Mutex]::OpenExisting('Local\ClaudeUsage_SingleInstance_v1')
}

function Wait-UpdateCommit ([string] $Path, [int] $TimeoutMilliseconds = 10000) {
    $deadline = [DateTime]::UtcNow.AddMilliseconds($TimeoutMilliseconds)
    while ([DateTime]::UtcNow -lt $deadline) {
        $null = Assert-UpdatePath $Path
        if ((Test-Path -LiteralPath $Path -PathType Leaf) -and [IO.File]::ReadAllText($Path) -ceq 'commit') { return }
        Start-Sleep -Milliseconds 50
    }
    throw 'Update handoff was not committed.'
}

function Invoke-UpdateInstallerProcess ([string] $Installer, [string] $Target, [string] $Cache) {
    $setup = New-Object Diagnostics.ProcessStartInfo
    $setup.FileName = $Installer
    # NSIS requires /D= to be the final, unquoted argument, including directories with spaces.
    $setup.Arguments = '/S /D=' + (Split-Path -Parent $Target)
    $setup.UseShellExecute = $false
    $setup.CreateNoWindow = $true
    $setup.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $setup.WorkingDirectory = $Cache
    $installerProcess = [Diagnostics.Process]::Start($setup)
    $script:InstallerCompletionUncertain = $true
    try { $installerProcess.WaitForExit() }
    finally {
        # An exceptional wait must not relaunch the app while an installer may still be writing.
        try { if ($installerProcess.HasExited) { $script:InstallerCompletionUncertain = $false } } catch { }
    }
    return $installerProcess.ExitCode
}

function Show-UpdateFailure {
    try {
        Add-Type -AssemblyName System.Windows.Forms
        $null = [Windows.Forms.MessageBox]::Show(
            'Claude Usage could not finish updating. Your settings and usage history have not been cleared. Try the update again or download the installer from the project releases page.',
            'Claude Usage update', 'OK', 'Warning')
    } catch { }
}

function Invoke-DesktopUpdate {
    $cache = Get-UpdateCacheDirectory
    $null = Assert-UpdatePath $cache
    if ($HandoffId -notmatch '^[0-9a-f]{32}$') { throw 'Invalid handoff identity.' }
    $ready = Join-Path $cache ($HandoffId + '.ready')
    $errorPath = Join-Path $cache ($HandoffId + '.error')
    $commit = Join-Path $cache ($HandoffId + '.commit')
    $lockPath = Join-Path $cache 'update.lock'
    $null = Assert-UpdatePath $lockPath
    $null = Assert-UpdatePath $ready
    $null = Assert-UpdatePath $errorPath
    $null = Assert-UpdatePath $commit
    $updateLock = $null
    $installerLock = $null
    $instanceGuard = $null
    $parentGone = $false
    $script:InstallerCompletionUncertain = $false
    try {
        $updateLock = [IO.File]::Open($lockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
        $null = Assert-UpdatePath $InstallerPath
        # Deny replacement/write/delete from validation until the installer finishes.
        $installerLock = [IO.File]::Open($InstallerPath, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
        Assert-UpdateRequest $InstallerPath $TargetExe $ExpectedVersion $ExpectedSha256 $cache
        $parent = Get-UpdateParentProcess $ParentProcessId
        if ($parent.StartTime.ToUniversalTime().Ticks -ne $ParentStartTicks -or $parent.Path -ne $TargetExe) {
            throw 'Parent process identity changed.'
        }
        # Acquire the real process handle before acknowledgement; PID reuse cannot satisfy the wait.
        $null = $parent.Handle
        $instanceGuard = Open-UpdateInstanceGuard
        [IO.File]::WriteAllText($ready, 'ready')
        Wait-UpdateCommit $commit
        if (-not $parent.WaitForExit(90000)) { throw 'Application did not exit for update.' }
        $parentGone = $true
        $null = Assert-UpdateTarget $TargetExe
        $exitCode = Invoke-UpdateInstallerProcess $InstallerPath $TargetExe $cache
        if ($exitCode -ne 0 -or (Get-UpdateVersion $TargetExe) -ne [version] $ExpectedVersion) {
            throw 'Installer failed or installed a different version.'
        }
        $instanceGuard.Dispose()
        $instanceGuard = $null
        Start-UpdateApplication $TargetExe
    }
    catch {
        # Never expose raw exceptions/paths or invoke uninstall/reset/credential code.
        try { [IO.File]::WriteAllText($errorPath, 'Update could not complete safely.') } catch { }
        if ($parentGone) {
            # An exceptional wait leaves completion unknown. Never race a possibly live installer.
            if (-not $script:InstallerCompletionUncertain) {
                if ($instanceGuard) { $instanceGuard.Dispose(); $instanceGuard = $null }
                try { Start-UpdateApplication $TargetExe } catch { }
            }
            Show-UpdateFailure
        }
        return 1
    }
    finally {
        if ($instanceGuard) { $instanceGuard.Dispose() }
        if ($installerLock) { $installerLock.Dispose() }
        if ($updateLock) { $updateLock.Dispose() }
        foreach ($path in @($ready, $errorPath, $commit, ($commit + '.tmp'))) {
            try { $null = Assert-UpdatePath $path; if (Test-Path -LiteralPath $path -PathType Leaf) { Remove-Item -LiteralPath $path } } catch { }
        }
    }
    return 0
}

if ($MyInvocation.InvocationName -ne '.') { exit (Invoke-DesktopUpdate) }
