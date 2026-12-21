<#
.SYNOPSIS
Downloads, verifies and extracts the pinned sing-box kernel referenced by core-manifest.json.

.DESCRIPTION
The binary is never stored in the repository. By default the archive cache and extracted kernel
live in the per-user cache directory (for example %LOCALAPPDATA%\WebVpnHome\core-cache on Windows).
The downloaded archive is verified against the SHA-256 recorded in core-manifest.json for the RID.
On a hash mismatch the bad archive is deleted and the script exits non-zero.

.EXAMPLE
pwsh ./scripts/fetch-core.ps1 -Rid win-x64

.EXAMPLE
pwsh ./scripts/fetch-core.ps1 -Rid win-x64 -OutputDir C:\temp\webvpn-core
#>
[CmdletBinding()]
param(
    [string]$Rid = '',
    [string]$ManifestPath = '',
    [string]$CacheDir = '',
    [string]$OutputDir = '',
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Set-StrictMode -Version Latest

$script:OsPlatform = [System.Environment]::OSVersion.Platform
$script:IsWindowsHost = ($script:OsPlatform -eq [System.PlatformID]::Win32NT) -or ($env:OS -eq 'Windows_NT')
$script:IsMacHost = $false
try {
    $script:IsMacHost = [System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([System.Runtime.InteropServices.OSPlatform]::OSX)
} catch {
    $script:IsMacHost = ($env:OSTYPE -like 'darwin*')
}

function Get-DefaultRid {
    $arch = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
    if ($script:IsWindowsHost) {
        if ($arch -eq 'x64') { return 'win-x64' }
    } elseif ($script:IsMacHost) {
        if ($arch -eq 'arm64') { return 'osx-arm64' }
        if ($arch -eq 'x64') { return 'osx-x64' }
    } else {
        if ($arch -eq 'x64') { return 'linux-x64' }
    }
    throw "Unsupported platform/architecture for default RID. Pass -Rid explicitly."
}

function Get-DefaultCacheDir {
    if ($env:LOCALAPPDATA) {
        return (Join-Path $env:LOCALAPPDATA 'WebVpnHome\core-cache')
    }
    if ($script:IsMacHost) {
        return (Join-Path $HOME 'Library/Caches/WebVpnHome/core-cache')
    }
    if ($env:XDG_CACHE_HOME) {
        return (Join-Path $env:XDG_CACHE_HOME 'WebVpnHome/core-cache')
    }
    return (Join-Path $HOME '.cache/WebVpnHome/core-cache')
}

function Get-Sha256Lower([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $ManifestPath) {
    $ManifestPath = Join-Path $repoRoot 'core-manifest.json'
}
if (-not (Test-Path -LiteralPath $ManifestPath)) {
    Write-Error "Manifest not found: $ManifestPath"
    exit 1
}

if (-not $Rid) {
    try {
        $Rid = Get-DefaultRid
    } catch {
        Write-Error $_.Exception.Message
        exit 1
    }
}

if (-not $CacheDir) {
    $CacheDir = Get-DefaultCacheDir
}

$manifest = Get-Content -LiteralPath $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
if (-not $manifest.version -or -not $manifest.rids) {
    Write-Error "Manifest is missing version/rids: $ManifestPath"
    exit 1
}

$entries = @($manifest.rids.PSObject.Properties | Where-Object { $_.Name -eq $Rid })
if ($entries.Count -ne 1) {
    $known = ($manifest.rids.PSObject.Properties | ForEach-Object { $_.Name }) -join ', '
    Write-Error "Unknown RID '$Rid'. Supported RIDs in manifest: $known"
    exit 1
}
$asset = $entries[0].Value
$fileName = [string]$asset.file
$url = [string]$asset.url
$expectedSha = ([string]$asset.sha256).ToLowerInvariant()
$binaryName = [string]$asset.binary
if (-not $fileName -or -not $url -or -not $expectedSha -or -not $binaryName) {
    Write-Error "Manifest entry for $Rid is incomplete."
    exit 1
}

if ($expectedSha -notmatch '^[0-9a-f]{64}$') {
    Write-Error "Manifest SHA-256 for $Rid is malformed."
    exit 1
}

New-Item -ItemType Directory -Force -Path $CacheDir | Out-Null
$archiveDir = Join-Path $CacheDir 'archives'
New-Item -ItemType Directory -Force -Path $archiveDir | Out-Null
$archivePath = Join-Path $archiveDir $fileName

$needDownload = $Force.IsPresent -or -not (Test-Path -LiteralPath $archivePath)
if (-not $needDownload) {
    $existingHash = Get-Sha256Lower $archivePath
    if ($existingHash -ne $expectedSha) {
        Write-Warning "Cached archive hash mismatch; deleting bad archive and failing."
        Remove-Item -LiteralPath $archivePath -Force -ErrorAction SilentlyContinue
        Write-Error "SHA-256 mismatch for $fileName (expected $expectedSha, actual $existingHash). Bad archive deleted; re-run with -Force."
        exit 1
    }
}

if ($needDownload -or -not (Test-Path -LiteralPath $archivePath)) {
    $partPath = "$archivePath.part"
    if (Test-Path -LiteralPath $partPath) {
        Remove-Item -LiteralPath $partPath -Force -ErrorAction SilentlyContinue
    }

    Write-Output "Downloading sing-box $($manifest.version) ($Rid): $url"
    try {
        $progressPreference = 'SilentlyContinue'
        if ($PSVersionTable.PSVersion.Major -ge 6) {
            Invoke-WebRequest -Uri $url -OutFile $partPath -TimeoutSec 300
        } else {
            Invoke-WebRequest -Uri $url -OutFile $partPath -UseBasicParsing -TimeoutSec 300
        }
    } catch {
        Remove-Item -LiteralPath $partPath -Force -ErrorAction SilentlyContinue
        Write-Error "Download failed: $($_.Exception.Message)"
        exit 1
    }

    $actualSha = Get-Sha256Lower $partPath
    if ($actualSha -ne $expectedSha) {
        Remove-Item -LiteralPath $partPath -Force -ErrorAction SilentlyContinue
        Write-Error "SHA-256 mismatch for downloaded $fileName (expected $expectedSha, actual $actualSha). Bad archive deleted."
        exit 1
    }

    Move-Item -LiteralPath $partPath -Destination $archivePath -Force
}

$actualHash = Get-Sha256Lower $archivePath
if ($actualHash -ne $expectedSha) {
    Remove-Item -LiteralPath $archivePath -Force -ErrorAction SilentlyContinue
    Write-Error "SHA-256 mismatch for $fileName (expected $expectedSha, actual $actualHash). Bad archive deleted."
    exit 1
}
Write-Output "SHA-256 OK: $actualHash"

$extractRoot = Join-Path $CacheDir ('extract-' + $Rid + '-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $extractRoot | Out-Null
try {
    if ($fileName.EndsWith('.zip', [System.StringComparison]::OrdinalIgnoreCase)) {
        Expand-Archive -LiteralPath $archivePath -DestinationPath $extractRoot -Force
    } elseif ($fileName.EndsWith('.tar.gz', [System.StringComparison]::OrdinalIgnoreCase) -or $fileName.EndsWith('.tgz', [System.StringComparison]::OrdinalIgnoreCase)) {
        $tar = Get-Command tar -ErrorAction SilentlyContinue
        if (-not $tar) {
            Write-Error "tar is required to extract $fileName"
            exit 1
        }
        $tarPath = $tar.Path
        if (-not $tarPath) { $tarPath = $tar.Source }
        & $tarPath -xzf $archivePath -C $extractRoot
        if ($LASTEXITCODE -ne 0) {
            Write-Error "tar extraction failed with exit code $LASTEXITCODE"
            exit 1
        }
    } else {
        Write-Error "Unsupported archive format: $fileName"
        exit 1
    }

    $found = Get-ChildItem -LiteralPath $extractRoot -Recurse -File | Where-Object { $_.Name -eq $binaryName } | Select-Object -First 1
    if (-not $found) {
        Write-Error "Kernel binary '$binaryName' was not found inside $fileName"
        exit 1
    }

    if ($OutputDir) {
        $destinationDir = $OutputDir
    } else {
        $destinationDir = Join-Path (Join-Path $CacheDir 'core') $Rid
    }
    New-Item -ItemType Directory -Force -Path $destinationDir | Out-Null
    $destination = Join-Path $destinationDir $binaryName
    Copy-Item -LiteralPath $found.FullName -Destination $destination -Force

    if (-not [System.Environment]::OSVersion.Platform.Equals([System.PlatformID]::Win32NT)) {
        try {
            & chmod +x $destination
        } catch {
            # best effort
        }
    }

    Write-Output "VERSION=$($manifest.version)"
    Write-Output "RID=$Rid"
    Write-Output "SHA256=$actualHash"
    Write-Output "CORE_PATH=$destination"
    exit 0
} finally {
    if (Test-Path -LiteralPath $extractRoot) {
        Remove-Item -LiteralPath $extractRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
