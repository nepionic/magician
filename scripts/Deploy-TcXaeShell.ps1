<#
.SYNOPSIS
    Builds Nepionic_Magician and side-loads it into TcXaeShell.

.DESCRIPTION
    TcXaeShell's bundled VSIXInstaller.exe/VsRegEdit.exe are broken on machines seen so far,
    so this script performs the manual side-load that's confirmed to work instead:
    extract the built .vsix into a FLAT single-level folder under TcXaeShell's Extensions
    directory (no version subfolder - TcXaeShell's extension scanner silently ignores a
    nested one), clear the MEF ComponentModelCache so it rescans, then optionally launch
    TcXaeShell and verify the REST API comes up.

    Copying into "Program Files" requires admin rights, so only that copy/remove step runs
    elevated (a UAC prompt appears just for it) - the script itself, the build, and the
    -Launch step all run as your normal user. This matters because TcXaeShell should run as
    you, not as admin: launching it elevated makes it (and anything it talks to, e.g. over
    ADS) run with admin rights it doesn't need, and can cause file/registry access mismatches
    against your normal-user TwinCAT config.

.PARAMETER Configuration
    MSBuild configuration to build. Default: Release.

.PARAMETER SkipBuild
    Skip the MSBuild step and use whatever .vsix already exists in bin\<Configuration>\.

.PARAMETER Launch
    Launch TcXaeShell after deploying and poll the REST API to confirm it loaded.

.PARAMETER Uninstall
    Remove the side-loaded extension folder and clear the MEF cache instead of deploying.

.PARAMETER TcXaeShellDir
    Root install directory of TcXaeShell. Auto-detected if omitted (checks the standard
    64-bit and (x86) Program Files locations).

.PARAMETER ExtensionName
    Name of the flat folder to create under Extensions\. Default: Nepionic_Magician.

.EXAMPLE
    .\Deploy-TcXaeShell.ps1
    Build and deploy (side-load) only - does NOT launch TcXaeShell.

.EXAMPLE
    .\Deploy-TcXaeShell.ps1 -Launch
    Build, deploy, launch TcXaeShell, and verify the REST API responds.

.EXAMPLE
    .\Deploy-TcXaeShell.ps1 -SkipBuild
    Redeploy an already-built vsix without rebuilding, and without launching.

.EXAMPLE
    .\Deploy-TcXaeShell.ps1 -Uninstall
    Remove the side-loaded extension.
#>
[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [switch]$SkipBuild,
    [switch]$Launch,
    [switch]$Uninstall,
    [string]$TcXaeShellDir,
    [string]$ExtensionName = "Nepionic_Magician"
)

$ErrorActionPreference = "Stop"

# ---------------------------------------------------------------------------
# Scoped elevation: only the Program Files write/remove runs elevated, in a
# short-lived child process, so the rest of the script (including -Launch)
# stays running as the normal, non-elevated user.
# ---------------------------------------------------------------------------
function Invoke-ElevatedFileOp {
    param([Parameter(Mandatory)][string]$Command)

    $currentPrincipal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if ($currentPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        Invoke-Expression $Command
        return
    }

    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($Command))
    $proc = Start-Process powershell.exe `
        -ArgumentList @("-NoProfile", "-ExecutionPolicy", "Bypass", "-EncodedCommand", $encoded) `
        -Verb RunAs -Wait -PassThru
    if ($proc.ExitCode -ne 0) {
        throw "Elevated file operation failed with exit code $($proc.ExitCode)."
    }
}

# ---------------------------------------------------------------------------
# Paths
# ---------------------------------------------------------------------------
$RepoRoot = Split-Path -Parent $PSScriptRoot
$ProjectPath = Join-Path $RepoRoot "Nepionic_Magician\Nepionic_Magician.csproj"
$VsixPath = Join-Path $RepoRoot "Nepionic_Magician\bin\$Configuration\Nepionic_Magician.vsix"

if (-not $TcXaeShellDir) {
    $candidates = @(
        "C:\Program Files\Beckhoff\TcXaeShell",
        "C:\Program Files (x86)\Beckhoff\TcXaeShell"
    )
    $TcXaeShellDir = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $TcXaeShellDir) {
        throw "Could not find a TcXaeShell installation. Pass -TcXaeShellDir explicitly."
    }
}
$TcXaeShellExe = Join-Path $TcXaeShellDir "Common7\IDE\TcXaeShell.exe"
$ExtensionsDir = Join-Path $TcXaeShellDir "Common7\IDE\Extensions"
$DestDir = Join-Path $ExtensionsDir $ExtensionName

function Get-TcXaeShellHiveRoot {
    # Picks the real, in-use TcXaeShell hive under %LOCALAPPDATA%\Beckhoff\TcXaeShell.
    # There can be multiple version-suffixed folders (e.g. 17.0 and 17.0_IsoShell); the
    # real one is whichever actually has settings written to it, identified here by the
    # presence of ApplicationPrivateSettings.xml, picking the most recently modified if
    # more than one qualifies.
    $root = Join-Path $env:LOCALAPPDATA "Beckhoff\TcXaeShell"
    if (-not (Test-Path $root)) { return $null }
    Get-ChildItem $root -Directory -ErrorAction SilentlyContinue |
        Where-Object { Test-Path (Join-Path $_.FullName "ApplicationPrivateSettings.xml") } |
        Sort-Object { (Get-Item (Join-Path $_.FullName "ApplicationPrivateSettings.xml")).LastWriteTime } -Descending |
        Select-Object -First 1 -ExpandProperty FullName
}

function Clear-ComponentModelCache {
    $hive = Get-TcXaeShellHiveRoot
    if (-not $hive) {
        Write-Warning "Could not locate a TcXaeShell hive under $env:LOCALAPPDATA\Beckhoff\TcXaeShell - skipping cache clear. Run TcXaeShell once first, then retry."
        return
    }
    $cache = Join-Path $hive "ComponentModelCache"
    if (Test-Path $cache) {
        Remove-Item $cache -Recurse -Force
        Write-Host "Cleared MEF cache: $cache" -ForegroundColor DarkGray
    }
}

# ---------------------------------------------------------------------------
# Uninstall
# ---------------------------------------------------------------------------
if ($Uninstall) {
    Get-Process TcXaeShell -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 1
    if (Test-Path $DestDir) {
        Invoke-ElevatedFileOp -Command "Remove-Item -LiteralPath '$DestDir' -Recurse -Force"
        Write-Host "Removed $DestDir" -ForegroundColor Green
    } else {
        Write-Host "$DestDir does not exist - nothing to remove." -ForegroundColor DarkGray
    }
    Clear-ComponentModelCache
    Write-Host "Uninstall complete." -ForegroundColor Green
    exit 0
}

# ---------------------------------------------------------------------------
# Build
# ---------------------------------------------------------------------------
if (-not $SkipBuild) {
    $msbuildCandidates = @(
        "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe",
        "C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\MSBuild.exe",
        "C:\Program Files\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\MSBuild.exe"
    )
    $msbuild = $msbuildCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $msbuild) {
        throw "Could not find MSBuild.exe from a VS2022 install. Pass -SkipBuild and build manually first."
    }

    Write-Host "Building $Configuration..." -ForegroundColor Cyan
    & $msbuild $ProjectPath /p:Configuration=$Configuration /t:Rebuild /nologo /v:minimal
    if ($LASTEXITCODE -ne 0) {
        throw "Build failed with exit code $LASTEXITCODE."
    }
}

if (-not (Test-Path $VsixPath)) {
    throw "Vsix not found at $VsixPath. Build it first (omit -SkipBuild)."
}

# ---------------------------------------------------------------------------
# Deploy (flat extraction - no version subfolder, see README notes)
# ---------------------------------------------------------------------------
Write-Host "Stopping TcXaeShell if running..." -ForegroundColor Cyan
Get-Process TcXaeShell -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 1

Write-Host "Deploying to $DestDir ..." -ForegroundColor Cyan

# Expand-Archive is happier with a .zip extension; the vsix is a plain zip underneath.
# Staged in %TEMP% (not under Program Files) so this copy needs no elevation.
$tempZip = Join-Path $env:TEMP "Nepionic_Magician_deploy.zip"
Copy-Item $VsixPath $tempZip -Force

$deployCommand = @"
if (Test-Path '$DestDir') { Remove-Item -LiteralPath '$DestDir' -Recurse -Force }
New-Item -ItemType Directory -Path '$DestDir' -Force | Out-Null
Expand-Archive -Path '$tempZip' -DestinationPath '$DestDir' -Force
"@
Invoke-ElevatedFileOp -Command $deployCommand

Remove-Item $tempZip -Force

Clear-ComponentModelCache

Write-Host "Deployed." -ForegroundColor Green

if (-not $Launch) {
    Write-Host "Skipping launch (pass -Launch to start TcXaeShell and verify the REST API)." -ForegroundColor DarkGray
    exit 0
}

# ---------------------------------------------------------------------------
# Launch + verify
# ---------------------------------------------------------------------------
if ($Launch) {
    if (-not (Test-Path $TcXaeShellExe)) {
        throw "TcXaeShell.exe not found at $TcXaeShellExe"
    }
    Write-Host "Launching TcXaeShell..." -ForegroundColor Cyan
    Start-Process $TcXaeShellExe

    $basePort = 19229
    $verified = $false
    for ($attempt = 1; $attempt -le 24; $attempt++) {
        Start-Sleep -Seconds 5
        for ($port = $basePort; $port -lt $basePort + 20; $port++) {
            try {
                $resp = Invoke-RestMethod "http://127.0.0.1:$port/api/v1/solution" -TimeoutSec 2
                if ($resp.success) {
                    Write-Host "REST API responding on port $port (ideVersion=$($resp.data.ideVersion))." -ForegroundColor Green
                    $verified = $true
                    break
                }
            } catch { }
        }
        if ($verified) { break }
        Write-Host "Waiting for TcXaeShell to finish loading... ($($attempt * 5)s)" -ForegroundColor DarkGray
    }

    if (-not $verified) {
        Write-Warning "TcXaeShell launched but the REST API never responded within the timeout. Check the extension loaded (status bar / Output window 'Nepionic_Magician' pane)."
        exit 1
    }
}
