<#
.SYNOPSIS
    Standard-user per-user installer and transactional upgrader for T-Rex GamePilot (Windows 11 x64).
.DESCRIPTION
    Installs or upgrades T-Rex GamePilot under %LOCALAPPDATA%\Programs\TRexGamePilot without requiring
    Administrator elevation. Preserves all local user data under %LOCALAPPDATA%\TRexGamePilot and
    automatically rolls back to the previous installation if upgrade staging or verification fails.
#>
[CmdletBinding()]
param(
    [string]$SourceAppDir = '',
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\TRexGamePilot'),
    [string]$UninstallRegistryPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\TRexGamePilot',
    [switch]$SkipShortcuts,
    [switch]$SkipRegistration
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($SourceAppDir)) {
    $SourceAppDir = Join-Path $PSScriptRoot 'app'
}

function Test-SafeInstallPath {
    param([Parameter(Mandatory)][string]$CandidatePath)

    if ([string]::IsNullOrWhiteSpace($CandidatePath)) { return $false }
    if ($CandidatePath.StartsWith('\\') -or $CandidatePath.StartsWith('//')) { return $false }
    if ($CandidatePath.Length -lt 4 -or $CandidatePath[1] -ne ':') { return $false }
    if ($CandidatePath.IndexOf(':', 2) -ge 0) { return $false }

    $full = [System.IO.Path]::GetFullPath($CandidatePath).TrimEnd('\')
    $root = [System.IO.Path]::GetPathRoot($full).TrimEnd('\')
    if ([string]::Equals($full, $root, [System.StringComparison]::OrdinalIgnoreCase)) { return $false }

    $blockedPrefixes = @(
        $env:SystemRoot,
        (Join-Path $env:SystemRoot 'System32'),
        $env:ProgramFiles,
        ${env:ProgramFiles(x86)}
    ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }

    foreach ($blocked in $blockedPrefixes) {
        $normBlocked = [System.IO.Path]::GetFullPath($blocked).TrimEnd('\')
        if ([string]::Equals($full, $normBlocked, [System.StringComparison]::OrdinalIgnoreCase)) {
            return $false
        }
    }

    return $true
}

if (-not (Test-SafeInstallPath -CandidatePath $InstallDir)) {
    throw "Refusing unsafe or system-root install directory: '$InstallDir'. Use a standard local folder such as '%LOCALAPPDATA%\Programs\TRexGamePilot'."
}

$resolvedSource = [System.IO.Path]::GetFullPath($SourceAppDir)
$resolvedInstall = [System.IO.Path]::GetFullPath($InstallDir).TrimEnd('\')
$sourceExe = Join-Path $resolvedSource 'TRex.GamePilot.App.exe'

if (-not (Test-Path -LiteralPath $sourceExe -PathType Leaf)) {
    throw "Installer payload incomplete: '$sourceExe' was not found. Extract the full release archive before running Install-TRexGamePilot.ps1."
}

# Check whether an existing instance from the target install directory is currently running.
$runningFromTarget = @(Get-Process -Name 'TRex.GamePilot.App' -ErrorAction SilentlyContinue | Where-Object {
    try {
        $_.MainModule.FileName -and $_.MainModule.FileName.StartsWith($resolvedInstall + '\', [System.StringComparison]::OrdinalIgnoreCase)
    }
    catch {
        $false
    }
})

if ($runningFromTarget.Count -gt 0) {
    throw "T-Rex GamePilot is currently running from '$resolvedInstall'. Close GamePilot (including from the system tray) and re-run Install-TRexGamePilot.ps1."
}

$parentDir = Split-Path -Path $resolvedInstall -Parent
if (-not (Test-Path -LiteralPath $parentDir)) {
    New-Item -ItemType Directory -Path $parentDir -Force | Out-Null
}

$stagingDir = "$resolvedInstall.staging"
$backupDir = "$resolvedInstall.previous"
$isUpgrade = Test-Path -LiteralPath $resolvedInstall -PathType Container
$movedExistingToBackup = $false

# Clean up stale staging directory from any interrupted prior attempt.
if (Test-Path -LiteralPath $stagingDir) {
    Remove-Item -LiteralPath $stagingDir -Recurse -Force
}

try {
    Write-Host "[1/4] Staging T-Rex GamePilot payload into '$stagingDir'..." -ForegroundColor Cyan
    New-Item -ItemType Directory -Path $stagingDir -Force | Out-Null

    Copy-Item -Path (Join-Path $resolvedSource '*') -Destination $stagingDir -Recurse -Force

    # Copy bundled uninstaller & top-level notices into the installed folder for self-contained uninstall.
    foreach ($helperName in @('Uninstall-TRexGamePilot.ps1', 'LICENSE', 'THIRD_PARTY_NOTICES.md', 'README-INSTALL.txt')) {
        $helperSource = Join-Path $PSScriptRoot $helperName
        if (Test-Path -LiteralPath $helperSource -PathType Leaf) {
            Copy-Item -LiteralPath $helperSource -Destination (Join-Path $stagingDir $helperName) -Force
        }
    }

    $stagedLicenses = Join-Path $PSScriptRoot 'licenses'
    if (Test-Path -LiteralPath $stagedLicenses -PathType Container) {
        $targetLicenses = Join-Path $stagingDir 'licenses'
        if (-not (Test-Path -LiteralPath $targetLicenses)) {
            Copy-Item -LiteralPath $stagedLicenses -Destination $targetLicenses -Recurse -Force
        }
    }

    # Integrity verification before swapping installation folders.
    $stagedExe = Join-Path $stagingDir 'TRex.GamePilot.App.exe'
    $stagedLicense = Join-Path $stagingDir 'LICENSE'
    $stagedNotices = Join-Path $stagingDir 'THIRD_PARTY_NOTICES.md'

    if (-not (Test-Path -LiteralPath $stagedExe -PathType Leaf)) {
        throw "Staged executable missing after copy: '$stagedExe'."
    }
    if (-not (Test-Path -LiteralPath $stagedLicense -PathType Leaf) -or -not (Test-Path -LiteralPath $stagedNotices -PathType Leaf)) {
        throw "Required legal notice files (LICENSE / THIRD_PARTY_NOTICES.md) are missing from staged payload."
    }

    $srcHash = (Get-FileHash -LiteralPath $sourceExe -Algorithm SHA256).Hash
    $dstHash = (Get-FileHash -LiteralPath $stagedExe -Algorithm SHA256).Hash
    if (-not [string]::Equals($srcHash, $dstHash, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "SHA-256 verification failed between source and staged TRex.GamePilot.App.exe ($srcHash != $dstHash)."
    }

    Write-Host "[2/4] Activating installation in '$resolvedInstall'..." -ForegroundColor Cyan
    if ($isUpgrade) {
        if (Test-Path -LiteralPath $backupDir) {
            Remove-Item -LiteralPath $backupDir -Recurse -Force
        }
        Move-Item -LiteralPath $resolvedInstall -Destination $backupDir -Force
        $movedExistingToBackup = $true
    }

    Move-Item -LiteralPath $stagingDir -Destination $resolvedInstall -Force

    # Verify activated executable exists before discarding rollback backup.
    $installedExe = Join-Path $resolvedInstall 'TRex.GamePilot.App.exe'
    if (-not (Test-Path -LiteralPath $installedExe -PathType Leaf)) {
        throw "Activated executable verification failed at '$installedExe'."
    }

    if ($movedExistingToBackup -and (Test-Path -LiteralPath $backupDir)) {
        Remove-Item -LiteralPath $backupDir -Recurse -Force
        $movedExistingToBackup = $false
    }
}
catch {
    Write-Warning "Installation failed: $($_.Exception.Message)"
    if (Test-Path -LiteralPath $stagingDir) {
        Remove-Item -LiteralPath $stagingDir -Recurse -Force -ErrorAction SilentlyContinue
    }
    if ($movedExistingToBackup -and (Test-Path -LiteralPath $backupDir)) {
        if (Test-Path -LiteralPath $resolvedInstall) {
            Remove-Item -LiteralPath $resolvedInstall -Recurse -Force -ErrorAction SilentlyContinue
        }
        Move-Item -LiteralPath $backupDir -Destination $resolvedInstall -Force
        Write-Warning "ROLLED BACK: Previous T-Rex GamePilot installation restored intact at '$resolvedInstall'."
    }
    throw
}

$installedExe = Join-Path $resolvedInstall 'TRex.GamePilot.App.exe'
$installedIcon = Join-Path $resolvedInstall 'Assets\TRexAppIcon.ico'
$installedUninstaller = Join-Path $resolvedInstall 'Uninstall-TRexGamePilot.ps1'
$fileVersionInfo = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($installedExe)
$displayVersion = if (-not [string]::IsNullOrWhiteSpace($fileVersionInfo.ProductVersion)) {
    $fileVersionInfo.ProductVersion
} else {
    '1.0.0-rc.1'
}

if (-not $SkipShortcuts) {
    Write-Host "[3/4] Creating per-user Start Menu shortcut..." -ForegroundColor Cyan
    $startMenuDir = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'
    if (Test-Path -LiteralPath $startMenuDir) {
        $shortcutPath = Join-Path $startMenuDir 'T-Rex GamePilot.lnk'
        $shell = New-Object -ComObject WScript.Shell
        try {
            $shortcut = $shell.CreateShortcut($shortcutPath)
            $shortcut.TargetPath = $installedExe
            $shortcut.WorkingDirectory = $resolvedInstall
            $shortcut.Description = 'T-Rex GamePilot — Local-First Windows 11 Gaming PC Control Centre'
            if (Test-Path -LiteralPath $installedIcon -PathType Leaf) {
                $shortcut.IconLocation = "$installedIcon,0"
            }
            $shortcut.Save()
        }
        finally {
            [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($shell)
        }
    }
}
else {
    Write-Host "[3/4] Skipping Start Menu shortcut (-SkipShortcuts)." -ForegroundColor DarkGray
}

if (-not $SkipRegistration) {
    Write-Host "[4/4] Registering per-user Windows Installed Apps entry..." -ForegroundColor Cyan
    $totalBytes = (Get-ChildItem -LiteralPath $resolvedInstall -Recurse -File | Measure-Object -Property Length -Sum).Sum
    $estimatedSizeKb = [int][math]::Ceiling($totalBytes / 1KB)
    $uninstallCmd = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$installedUninstaller`""

    New-Item -Path $UninstallRegistryPath -Force | Out-Null
    Set-ItemProperty -Path $UninstallRegistryPath -Name 'DisplayName' -Value 'T-Rex GamePilot' -Type String
    Set-ItemProperty -Path $UninstallRegistryPath -Name 'DisplayVersion' -Value $displayVersion -Type String
    Set-ItemProperty -Path $UninstallRegistryPath -Name 'Publisher' -Value 'T-Rex GamePilot Contributors' -Type String
    Set-ItemProperty -Path $UninstallRegistryPath -Name 'InstallLocation' -Value $resolvedInstall -Type String
    Set-ItemProperty -Path $UninstallRegistryPath -Name 'UninstallString' -Value $uninstallCmd -Type String
    if (Test-Path -LiteralPath $installedIcon -PathType Leaf) {
        Set-ItemProperty -Path $UninstallRegistryPath -Name 'DisplayIcon' -Value $installedIcon -Type String
    }
    Set-ItemProperty -Path $UninstallRegistryPath -Name 'EstimatedSize' -Value $estimatedSizeKb -Type DWord
    Set-ItemProperty -Path $UninstallRegistryPath -Name 'NoModify' -Value 1 -Type DWord
    Set-ItemProperty -Path $UninstallRegistryPath -Name 'NoRepair' -Value 1 -Type DWord
}
else {
    Write-Host "[4/4] Skipping Windows Installed Apps registration (-SkipRegistration)." -ForegroundColor DarkGray
}

$modeLabel = if ($isUpgrade) { 'Upgraded' } else { 'Installed' }
Write-Host ""
Write-Host "$modeLabel T-Rex GamePilot $displayVersion successfully." -ForegroundColor Green
Write-Host "  Install folder : $resolvedInstall"
Write-Host "  User data      : $(Join-Path $env:LOCALAPPDATA 'TRexGamePilot') (preserved across upgrades)"
Write-Host "  Uninstall      : $installedUninstaller"
