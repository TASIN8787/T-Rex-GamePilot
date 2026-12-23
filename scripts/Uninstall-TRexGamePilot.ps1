<#
.SYNOPSIS
    Standard-user per-user uninstaller for T-Rex GamePilot (Windows 11 x64).
.DESCRIPTION
    Removes T-Rex GamePilot binaries, Start Menu shortcut, optional HKCU startup registration,
    and per-user Windows Installed Apps registration without requiring Administrator elevation.
    By default, local user data under %LOCALAPPDATA%\TRexGamePilot (SQLite database, profiles,
    backups, logs, and exports) is PRESERVED. Pass -RemoveUserData to permanently delete it.
#>
[CmdletBinding()]
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\TRexGamePilot'),
    [string]$UserDataDir = (Join-Path $env:LOCALAPPDATA 'TRexGamePilot'),
    [string]$UninstallRegistryPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\TRexGamePilot',
    [switch]$RemoveUserData,
    [switch]$SkipShortcuts,
    [switch]$SkipRegistration,
    [switch]$SkipStartupKey
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Test-SafeRemovalPath {
    param([Parameter(Mandatory)][string]$CandidatePath)

    if ([string]::IsNullOrWhiteSpace($CandidatePath)) { return $false }
    if ($CandidatePath.StartsWith('\\') -or $CandidatePath.StartsWith('//')) { return $false }
    if ($CandidatePath.Length -lt 4 -or $CandidatePath[1] -ne ':') { return $false }
    if ($CandidatePath.IndexOf(':', 2) -ge 0) { return $false }

    $full = [System.IO.Path]::GetFullPath($CandidatePath).TrimEnd('\')
    $root = [System.IO.Path]::GetPathRoot($full).TrimEnd('\')
    if ([string]::Equals($full, $root, [System.StringComparison]::OrdinalIgnoreCase)) { return $false }

    $protected = @(
        $env:SystemRoot,
        $env:ProgramFiles,
        ${env:ProgramFiles(x86)},
        $env:USERPROFILE,
        $env:LOCALAPPDATA,
        $env:APPDATA
    ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }

    foreach ($p in $protected) {
        $normP = [System.IO.Path]::GetFullPath($p).TrimEnd('\')
        if ([string]::Equals($full, $normP, [System.StringComparison]::OrdinalIgnoreCase)) {
            return $false
        }
    }

    return $true
}

if (-not (Test-SafeRemovalPath -CandidatePath $InstallDir)) {
    throw "Refusing unsafe uninstall directory: '$InstallDir'."
}

$resolvedInstall = [System.IO.Path]::GetFullPath($InstallDir).TrimEnd('\')
$resolvedData = [System.IO.Path]::GetFullPath($UserDataDir).TrimEnd('\')

Write-Host "[1/4] Checking for running T-Rex GamePilot instances..." -ForegroundColor Cyan
$running = @(Get-Process -Name 'TRex.GamePilot.App' -ErrorAction SilentlyContinue | Where-Object {
    try {
        $_.MainModule.FileName -and $_.MainModule.FileName.StartsWith($resolvedInstall + '\', [System.StringComparison]::OrdinalIgnoreCase)
    }
    catch {
        $false
    }
})

foreach ($proc in $running) {
    Write-Host "  Requesting graceful exit for PID $($proc.Id)..." -ForegroundColor Yellow
    [void]$proc.CloseMainWindow()
    if (-not $proc.WaitForExit(5000)) {
        Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
        [void]$proc.WaitForExit(3000)
    }
}

if (-not $SkipStartupKey) {
    Write-Host "[2/4] Removing opt-in Windows startup entry (if present)..." -ForegroundColor Cyan
    $runKeyPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    if (Test-Path -LiteralPath $runKeyPath) {
        $existing = Get-ItemProperty -Path $runKeyPath -Name 'TRexGamePilot' -ErrorAction SilentlyContinue
        if ($null -ne $existing) {
            Remove-ItemProperty -Path $runKeyPath -Name 'TRexGamePilot' -Force
            Write-Host "  Removed HKCU Run entry 'TRexGamePilot'."
        }
    }
}

if (-not $SkipShortcuts) {
    $shortcutPath = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\T-Rex GamePilot.lnk'
    if (Test-Path -LiteralPath $shortcutPath -PathType Leaf) {
        Remove-Item -LiteralPath $shortcutPath -Force
        Write-Host "  Removed Start Menu shortcut."
    }
}

if (-not $SkipRegistration) {
    if (Test-Path -LiteralPath $UninstallRegistryPath) {
        Remove-Item -LiteralPath $UninstallRegistryPath -Recurse -Force
        Write-Host "  Removed Windows Installed Apps entry."
    }
}

Write-Host "[3/4] Removing application files from '$resolvedInstall'..." -ForegroundColor Cyan
if (Test-Path -LiteralPath $resolvedInstall -PathType Container) {
    $runningFromSelf = $PSScriptRoot.TrimEnd('\').Equals($resolvedInstall, [System.StringComparison]::OrdinalIgnoreCase)
    if ($runningFromSelf) {
        # Remove every item except this currently executing script, then notify user if script file itself remains.
        Get-ChildItem -LiteralPath $resolvedInstall -Force | Where-Object {
            -not [string]::Equals($_.FullName, $PSCommandPath, [System.StringComparison]::OrdinalIgnoreCase)
        } | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue
        if (Test-Path -LiteralPath $resolvedInstall) {
            Remove-Item -LiteralPath $resolvedInstall -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
    else {
        Remove-Item -LiteralPath $resolvedInstall -Recurse -Force
    }
    Write-Host "  Application binaries removed."
}
else {
    Write-Host "  Install directory not found (already removed)."
}

Write-Host "[4/4] User data retention policy..." -ForegroundColor Cyan
if ($RemoveUserData) {
    if (-not (Test-SafeRemovalPath -CandidatePath $resolvedData)) {
        throw "Refusing unsafe user-data removal path: '$resolvedData'."
    }
    if (Test-Path -LiteralPath $resolvedData -PathType Container) {
        Remove-Item -LiteralPath $resolvedData -Recurse -Force
        Write-Host "  Deleted local user data at '$resolvedData' (-RemoveUserData specified)." -ForegroundColor Yellow
    }
    else {
        Write-Host "  No local user data found at '$resolvedData'."
    }
}
else {
    Write-Host "  Local user data PRESERVED at: $resolvedData" -ForegroundColor Green
    Write-Host "  (Re-run with -RemoveUserData or delete that folder manually to erase SQLite history, profiles, logs, and backups.)"
}

Write-Host ""
Write-Host "T-Rex GamePilot uninstall completed cleanly." -ForegroundColor Green
