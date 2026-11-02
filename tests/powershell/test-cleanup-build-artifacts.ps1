# Run with Windows PowerShell 5.1 or pwsh. Uses only test-owned temporary files.
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'tools\cleanup-build-artifacts.ps1')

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
function Write-Fixture ([string] $Path, [string] $Text = 'fixture') {
    $null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Path)
    [IO.File]::WriteAllText($Path, $Text)
}
function Invoke-FixtureGit ([string] $Root, [string[]] $Arguments) {
    & git -C $Root @Arguments | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Fixture git failed: $($Arguments -join ' ')" }
}

$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('ClaudeUsage-cleanup-tests-' + [guid]::NewGuid().ToString('N'))
$root = Join-Path $testRoot 'repo'
$outside = Join-Path $testRoot 'outside'
$null = New-Item -ItemType Directory -Path $root
try {
    Invoke-FixtureGit $root @('init', '--quiet')
    Write-Fixture (Join-Path $root 'ClaudeUsage.csproj') '<Project><PropertyGroup><Version>3.0.0</Version></PropertyGroup></Project>'
    foreach ($version in @('1.0.0', '2.0.0', '3.0.0', '4.0.0')) {
        Write-Fixture (Join-Path $root "ClaudeUsage-v$version-win-x64.zip")
        Write-Fixture (Join-Path $root "installer\Output\ClaudeUsage-Setup-$version.exe")
    }
    $oldZip = Join-Path $root 'ClaudeUsage-v0.5.0-win-x64.zip'
    Write-Fixture $oldZip
    $trackedZip = Join-Path $root 'ClaudeUsage-v0.1.0-win-x64.zip'
    Write-Fixture $trackedZip
    Invoke-FixtureGit $root @('add', '--', 'ClaudeUsage.csproj', 'ClaudeUsage-v0.1.0-win-x64.zip')
    $backup = Join-Path $root 'dist\ClaudeUsage.exe.old-123456'
    $runningBackup = Join-Path $root 'dist\ClaudeUsage.exe.old-789012'
    Write-Fixture $backup
    Write-Fixture $runningBackup
    $protected = @(
        'ClaudeUsage-v9.0.0-win-x64.zip', 'ClaudeUsage-v1.0.0-win-x64.zip.backup',
        'ClaudeUsage-v01.0.0-win-x64.zip', 'notes.txt', 'settings.json', 'secrets.json',
        'dist\ClaudeUsage.exe.old-not-a-number', 'dist\ClaudeUsage.exe.bak-123',
        'dist\ClaudeUsage.exe.WebView2\Default\Preferences', 'dist\logs\log.txt',
        'assets\source.png', 'src\Program.cs', 'publish\ClaudeUsage.exe.old-123',
        'installer\Output\ClaudeUsage-Setup-1.0.0.exe.bak'
    )
    foreach ($path in $protected) { Write-Fixture (Join-Path $root $path) 'preserve me' }
    $plan = Invoke-BuildArtifactCleanup -RepoRoot $root
    Assert-Test ($plan.Candidates.Count -eq 5) 'Preview identifies only two old pair files, one orphan ZIP and two numbered backups.'
    Assert-Test ($plan.RetainedVersions -join ',' -eq '3.0.0,2.0.0') 'Keeps current and previous complete pair.'
    Assert-Test (Test-Path -LiteralPath $oldZip) 'Preview never deletes.'
    Assert-Test ($plan.ProtectedTracked.Count -eq 1) 'Tracked generated ZIP is protected.'
    $keepThree = Get-BuildArtifactCleanupPlan -RepoRoot $root -KeepReleases 3
    Assert-Test ($keepThree.Candidates.Count -eq 3) 'Configurable retention keeps a third complete pair.'
    Assert-Throws { Get-BuildArtifactCleanupPlan -RepoRoot $root -KeepReleases 1 } 'Rejects retention below two.'
    Assert-Throws { Get-BuildArtifactCleanupPlan -RepoRoot (Join-Path $root 'dist') } 'Rejects a repository subdirectory.'
    Assert-Throws { Assert-CleanupPath $root $outside } 'Rejects an outside absolute path.'

    # Exercise the real ZIP/hash verifier using a tiny ZIP. Only PE version lookup
    # is replaced: text fixture executables cannot have Windows version resources.
    $script:FixtureVersion = '3.0.0'
    $script:SetupVersion = '3.0.0'
    function Get-CleanupExecutableVersion ([string] $Path) {
        if ((Split-Path -Leaf $Path) -like 'ClaudeUsage-Setup-*') { return $script:SetupVersion }
        return $script:FixtureVersion
    }
    $dist = Join-Path $root 'dist\ClaudeUsage.exe'
    Write-Fixture $dist 'current executable'
    $currentZip = Join-Path $root 'ClaudeUsage-v3.0.0-win-x64.zip'
    Remove-Item -LiteralPath $currentZip
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::Open($currentZip, [IO.Compression.ZipArchiveMode]::Create)
    try { $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $dist, 'ClaudeUsage.exe') }
    finally { $archive.Dispose() }
    $plan = Get-BuildArtifactCleanupPlan -RepoRoot $root
    Assert-CleanupRecoveryArtifacts $plan
    $script:Checks++
    $script:FixtureVersion = '2.0.0'
    Assert-Throws { Invoke-BuildArtifactCleanup -RepoRoot $root -Apply } 'Apply refuses mismatched current executable versions.'
    $script:FixtureVersion = '3.0.0'
    $script:SetupVersion = '2.0.0'
    Assert-Throws { Invoke-BuildArtifactCleanup -RepoRoot $root -Apply } 'Apply refuses mismatched current installer versions.'
    $script:SetupVersion = '3.0.0'
    Write-Fixture $dist 'wrong dist executable'
    Assert-Throws { Invoke-BuildArtifactCleanup -RepoRoot $root -Apply } 'Apply refuses a ZIP/dist hash mismatch.'
    Write-Fixture $dist 'current executable'
    $setup = Join-Path $root 'installer\Output\ClaudeUsage-Setup-3.0.0.exe'
    Move-Item -LiteralPath $setup -Destination ($setup + '.test-held')
    Assert-Throws { Invoke-BuildArtifactCleanup -RepoRoot $root -Apply } 'Apply refuses a missing current setup.'
    Move-Item -LiteralPath ($setup + '.test-held') -Destination $setup

    $script:CimFails = $true
    $script:RunningFixture = $runningBackup
    function Get-CimInstance {
        [CmdletBinding()]
        param([string] $ClassName)
        if ($script:CimFails) { throw 'Test-owned process snapshot failure' }
        return [pscustomobject]@{ ExecutablePath = $script:RunningFixture }
    }
    Assert-Throws { Invoke-BuildArtifactCleanup -RepoRoot $root -Apply } 'Apply refuses a failed process snapshot.'
    Assert-Test (Test-Path -LiteralPath $backup) 'Failed safety gates leave candidates untouched.'

    # Directory junctions work without developer-mode symbolic-link permission.
    Write-Fixture (Join-Path $outside 'ClaudeUsage.exe.old-999') 'outside sentinel'
    $link = Join-Path $root 'linked'
    $null = New-Item -ItemType Junction -Path $link -Target $outside
    try {
        Assert-Throws { Assert-CleanupPath $root (Join-Path $link 'ClaudeUsage.exe.old-999') } 'Rejects linked ancestors.'
    }
    finally { [IO.Directory]::Delete($link) }
    $oldSetup = Join-Path $root 'installer\Output\ClaudeUsage-Setup-1.0.0.exe'
    $heldOutput = Join-Path $root 'installer\Output.test-held'
    Move-Item -LiteralPath (Join-Path $root 'installer\Output') -Destination $heldOutput
    $outputLink = Join-Path $root 'installer\Output'
    $null = New-Item -ItemType Junction -Path $outputLink -Target $outside
    try {
        Assert-Throws { Invoke-BuildArtifactCleanup -RepoRoot $root -Apply } 'Apply rejects a linked artifact directory.'
        Assert-Test (Test-Path -LiteralPath (Join-Path $outside 'ClaudeUsage.exe.old-999')) 'Outside sentinel is unchanged.'
    }
    finally {
        [IO.Directory]::Delete($outputLink)
        Move-Item -LiteralPath $heldOutput -Destination (Join-Path $root 'installer\Output')
    }

    $script:CimFails = $false
    $lockedBackup = Join-Path $root 'dist\ClaudeUsage.exe.old-555555'
    Write-Fixture $lockedBackup
    $lock = [IO.File]::Open($lockedBackup, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::None)
    try { $result = Invoke-BuildArtifactCleanup -RepoRoot $root -Apply }
    finally { $lock.Dispose() }
    Assert-Test ($result.Deleted -eq 4 -and $result.Skipped -eq 2) 'Apply removes only eligible fixtures and skips running/locked backups.'
    Assert-Test ($result.FreedBytes -eq 28) 'Summary reports exact removed fixture bytes.'
    Assert-Test (-not (Test-Path -LiteralPath $oldZip)) 'Old orphan ZIP is removed.'
    Assert-Test (-not (Test-Path -LiteralPath $oldSetup)) 'Old setup is removed.'
    Assert-Test (Test-Path -LiteralPath $runningBackup) 'Running executable is retained.'
    Assert-Test (Test-Path -LiteralPath $lockedBackup) 'Locked file is retained without stopping any process.'
    Assert-Test (Test-Path -LiteralPath $trackedZip) 'Tracked artifact remains on disk.'
    foreach ($version in @('2.0.0', '3.0.0', '4.0.0')) {
        Assert-Test (Test-Path -LiteralPath (Join-Path $root "ClaudeUsage-v$version-win-x64.zip")) "ZIP $version remains."
        Assert-Test (Test-Path -LiteralPath (Join-Path $root "installer\Output\ClaudeUsage-Setup-$version.exe")) "Setup $version remains."
    }
    foreach ($path in $protected) {
        Assert-Test ((Get-Content -LiteralPath (Join-Path $root $path) -Raw) -eq 'preserve me') "Preserves $path."
    }
    # Retire the two remaining test-owned backups, then repeat both entry paths.
    Remove-Item -LiteralPath $runningBackup, $lockedBackup
    $script:RunningFixture = $null
    $emptyPlan = Invoke-BuildArtifactCleanup -RepoRoot $root
    Assert-Test ($emptyPlan.Candidates.Count -eq 0) 'Repeated preview has no candidates.'
    Assert-Test ($emptyPlan.Bytes -eq 0) 'Repeated preview reports zero bytes under StrictMode.'
    $emptyResult = Invoke-BuildArtifactCleanup -RepoRoot $root -Apply
    Assert-Test ($emptyResult.Deleted -eq 0 -and $emptyResult.Skipped -eq 0) 'Repeated Apply safely removes nothing.'
    Assert-Test ($emptyResult.FreedBytes -eq 0) 'Repeated Apply reports zero freed bytes.'
    Write-Host "PASS: $script:Checks artifact cleanup safety checks."
}
finally {
    # This is the unique test-owned temporary tree, never the real checkout.
    if (Test-Path -LiteralPath $testRoot) { Remove-Item -LiteralPath $testRoot -Recurse -Force }
}
