<#
Preview old generated release files; use -Apply to remove the listed files.
Keeps the current release and at least one preceding complete ZIP/setup pair.
No directories, profiles, settings, logs, source files or tracked files are removed.
#>
[CmdletBinding()]
param(
    [string] $RepoRoot,
    [ValidateRange(2, 10)]
    [int] $KeepReleases = 2,
    [switch] $Apply
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $RepoRoot) { $RepoRoot = Split-Path -Parent $PSScriptRoot }

function Assert-CleanupPath ([string] $Root, [string] $Path) {
    $full = [IO.Path]::GetFullPath($Path)
    $prefix = $Root.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    if ($full -ne $Root -and -not $full.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Cleanup path is outside the repository: $full"
    }
    # Check every existing ancestor, including ancestors above the repository.
    $cursor = $full
    while ($cursor) {
        if (Test-Path -LiteralPath $cursor) {
            $item = Get-Item -LiteralPath $cursor -Force
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Cleanup refuses a reparse point: $cursor"
            }
        }
        $cursor = Split-Path -Parent $cursor
    }
    return $full
}

function Get-CleanupRepository ([string] $Path) {
    $root = [IO.Path]::GetFullPath($Path).TrimEnd('\', '/')
    $null = Assert-CleanupPath $root $root
    if (-not (Test-Path -LiteralPath (Join-Path $root 'ClaudeUsage.csproj') -PathType Leaf)) {
        throw "ClaudeUsage.csproj not found in repository: $root"
    }
    $top = @(& git -C $root rev-parse --show-toplevel 2>$null)
    if ($LASTEXITCODE -ne 0 -or $top.Count -ne 1 -or
        [IO.Path]::GetFullPath($top[0]).TrimEnd('\', '/') -ne $root) {
        throw "Cleanup requires the exact Git repository root: $root"
    }
    return $root
}

function Get-CleanupTrackedFiles ([string] $Root) {
    $paths = @(& git -C $Root ls-files --cached --full-name)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot read tracked files; cleanup refused.' }
    $tracked = @{}
    foreach ($path in $paths) { $tracked[$path] = $true }
    return $tracked
}

function Get-BuildArtifactCleanupPlan {
    [CmdletBinding()]
    param(
        [string] $RepoRoot,
        [ValidateRange(2, 10)] [int] $KeepReleases = 2
    )
    $root = Get-CleanupRepository $RepoRoot
    $projectPath = Assert-CleanupPath $root (Join-Path $root 'ClaudeUsage.csproj')
    [xml] $project = Get-Content -LiteralPath $projectPath -Raw
    $versions = @($project.SelectNodes('/Project/PropertyGroup/Version'))
    if ($versions.Count -ne 1 -or $versions[0].InnerText -notmatch '^\d+\.\d+\.\d+$') {
        throw 'Expected exactly one three-part project Version.'
    }
    $current = [version] $versions[0].InnerText
    $tracked = Get-CleanupTrackedFiles $root
    $files = @()
    $number = '(0|[1-9][0-9]*)'
    $versionPattern = "$number\.$number\.$number"
    $locations = @(
        @{ Directory = $root; Pattern = "^ClaudeUsage-v(?<version>$versionPattern)-win-x64\.zip$"; Kind = 'Zip' },
        @{ Directory = (Join-Path $root 'installer\Output'); Pattern = "^ClaudeUsage-Setup-(?<version>$versionPattern)\.exe$"; Kind = 'Setup' },
        @{ Directory = (Join-Path $root 'dist'); Pattern = '^ClaudeUsage\.exe\.old-[0-9]+$'; Kind = 'Backup' }
    )
    foreach ($location in $locations) {
        $directory = Assert-CleanupPath $root $location.Directory
        if (-not (Test-Path -LiteralPath $directory -PathType Container)) { continue }
        foreach ($file in Get-ChildItem -LiteralPath $directory -Force -File) {
            if ($file.Name -cnotmatch $location.Pattern) { continue }
            $version = $null
            if ($location.Kind -ne 'Backup') {
                try { $version = [version] $Matches['version'] } catch { continue }
            }
            $path = Assert-CleanupPath $root $file.FullName
            $relative = $path.Substring($root.Length + 1).Replace('\', '/')
            $files += [pscustomobject]@{
                Path = $path; RelativePath = $relative; Kind = $location.Kind
                Version = $version; Bytes = $file.Length; Modified = $file.LastWriteTimeUtc
                Tracked = $tracked.ContainsKey($relative)
            }
        }
    }
    $complete = @($files | Where-Object { $_.Kind -eq 'Zip' -and $_.Version -le $current } |
        Where-Object {
            $zipVersion = $_.Version
            @($files | Where-Object { $_.Kind -eq 'Setup' -and $_.Version -eq $zipVersion }).Count -eq 1
        } | Sort-Object Version -Descending)
    # Always reserve current even when its pair is missing; Apply will then fail.
    $retained = @($current.ToString())
    $retained += @($complete | Where-Object { $_.Version -lt $current } |
        Select-Object -First ($KeepReleases - 1) | ForEach-Object { $_.Version.ToString() })
    $candidates = @($files | Where-Object {
        -not $_.Tracked -and ($_.Kind -eq 'Backup' -or
            ($_.Version -lt $current -and $_.Version.ToString() -notin $retained))
    })
    $bytes = [long] 0
    foreach ($candidate in $candidates) { $bytes += $candidate.Bytes }
    return [pscustomobject]@{
        Root = $root; CurrentVersion = $current.ToString(); KeepReleases = $KeepReleases
        RetainedVersions = $retained; Candidates = $candidates
        ProtectedTracked = @($files | Where-Object { $_.Tracked })
        Bytes = $bytes
    }
}

function Get-CleanupExecutableVersion ([string] $Path) {
    $fileVersion = (Get-Item -LiteralPath $Path).VersionInfo.FileVersion
    if ($fileVersion -notmatch '^(\d+\.\d+\.\d+)(\.\d+)?$') {
        throw "Missing or invalid executable FileVersion: $Path"
    }
    return $Matches[1]
}

function Assert-CleanupRecoveryArtifacts ($Plan) {
    if ($Plan.RetainedVersions.Count -lt $Plan.KeepReleases) {
        throw 'Not enough preceding complete release pairs; cleanup refused.'
    }
    $version = $Plan.CurrentVersion
    $dist = Assert-CleanupPath $Plan.Root (Join-Path $Plan.Root 'dist\ClaudeUsage.exe')
    $setup = Assert-CleanupPath $Plan.Root (Join-Path $Plan.Root "installer\Output\ClaudeUsage-Setup-$version.exe")
    $zipPath = Assert-CleanupPath $Plan.Root (Join-Path $Plan.Root "ClaudeUsage-v$version-win-x64.zip")
    foreach ($path in @($dist, $setup, $zipPath)) {
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Recovery artifact missing: $path" }
    }
    if ((Get-CleanupExecutableVersion $dist) -ne $version -or
        (Get-CleanupExecutableVersion $setup) -ne $version) {
        throw 'Current dist/setup FileVersion does not match the project Version.'
    }
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        $entries = @($zip.Entries | Where-Object { $_.FullName -ceq 'ClaudeUsage.exe' })
        if ($entries.Count -ne 1) { throw 'Current ZIP must contain exactly one root ClaudeUsage.exe.' }
        $stream = $entries[0].Open()
        $sha = [Security.Cryptography.SHA256]::Create()
        try { $zipHash = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') }
        finally { $stream.Dispose(); $sha.Dispose() }
        if ($zipHash -ne (Get-FileHash -LiteralPath $dist -Algorithm SHA256).Hash) {
            throw 'Current ZIP executable does not match the current dist executable.'
        }
    }
    finally { $zip.Dispose() }
}

function Get-CleanupRunningExecutables {
    # Failure to acquire a snapshot aborts Apply; never infer that nothing is running.
    $processes = @(Get-CimInstance -ClassName Win32_Process -ErrorAction Stop)
    $paths = @{}
    foreach ($process in $processes) {
        if ($process.ExecutablePath) {
            $paths[[IO.Path]::GetFullPath($process.ExecutablePath)] = $true
        }
    }
    return $paths
}

function Invoke-BuildArtifactCleanup {
    [CmdletBinding()]
    param(
        [string] $RepoRoot,
        [ValidateRange(2, 10)] [int] $KeepReleases = 2,
        [switch] $Apply
    )
    $plan = Get-BuildArtifactCleanupPlan -RepoRoot $RepoRoot -KeepReleases $KeepReleases
    Write-Host "Retain release pairs: $($plan.RetainedVersions -join ', ')"
    foreach ($file in $plan.Candidates) { Write-Host ("{0,14:N0} bytes  {1}" -f $file.Bytes, $file.Path) }
    Write-Host ("Planned: {0} files, {1:N0} bytes. Tracked artifacts protected: {2}." -f
        $plan.Candidates.Count, $plan.Bytes, $plan.ProtectedTracked.Count)
    if (-not $Apply) {
        Write-Host 'Preview only. Use -Apply to remove these generated files after verification.'
        return $plan
    }
    Assert-CleanupRecoveryArtifacts $plan
    $running = Get-CleanupRunningExecutables
    $deleted = 0
    $skipped = 0
    $freed = [long] 0
    foreach ($file in $plan.Candidates) {
        # Recheck boundaries, Git ownership and identity immediately before deletion.
        $null = Get-CleanupRepository $plan.Root
        $path = Assert-CleanupPath $plan.Root $file.Path
        $tracked = Get-CleanupTrackedFiles $plan.Root
        if ($tracked.ContainsKey($file.RelativePath) -or $running.ContainsKey($path)) {
            Write-Warning "Retained tracked or running file: $path"
            $skipped++
            continue
        }
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { $skipped++; continue }
        $item = Get-Item -LiteralPath $path -Force
        if ($item.Length -ne $file.Bytes -or $item.LastWriteTimeUtc -ne $file.Modified) {
            throw "Artifact changed after planning; cleanup stopped: $path"
        }
        try {
            Remove-Item -LiteralPath $path -ErrorAction Stop
            $deleted++
            $freed += $file.Bytes
        }
        catch { Write-Warning "Retained file that could not be removed: $path ($($_.Exception.Message))"; $skipped++ }
    }
    Write-Host ("Removed: {0} files; retained/skipped: {1}; freed: {2:N0} bytes." -f $deleted, $skipped, $freed)
    return [pscustomobject]@{ Deleted = $deleted; Skipped = $skipped; FreedBytes = $freed }
}

if ($MyInvocation.InvocationName -ne '.') {
    Invoke-BuildArtifactCleanup -RepoRoot $RepoRoot -KeepReleases $KeepReleases -Apply:$Apply
}
