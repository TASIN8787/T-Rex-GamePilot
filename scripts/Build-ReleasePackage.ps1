<#
.SYNOPSIS
    Builds, audits, and packages a reproducible Release win-x64 distribution for T-Rex GamePilot.
.DESCRIPTION
    Executes Release x64 self-contained publish (via Properties\PublishProfiles\win-x64.pubxml),
    audits all shipped binaries against legal redistribution rules (0 kernel drivers, 0 PDBs,
    0 prohibited/non-redistributable companion binaries), verifies bundled license notices,
    optionally signs binaries ONLY when explicit external certificate parameters are provided,
    and produces a versioned ZIP archive + SHA256SUMS.txt manifest under artifacts\release\.
#>
[CmdletBinding()]
param(
    [string]$Version = '',
    [string]$OutputRoot = '',
    [switch]$SkipTests,
    [switch]$SkipInstaller,
    [string]$InnoSetupCompilerPath = '',
    [string]$SignToolPath = '',
    [string]$CertThumbprint = '',
    [string]$TimestampUrl = 'http://timestamp.digicert.com'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$buildPropsPath = Join-Path $repoRoot 'Directory.Build.props'

if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$propsXml = Get-Content -LiteralPath $buildPropsPath
    $Version = ($propsXml.Project.PropertyGroup.Version | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1).Trim()
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    throw "Could not resolve version from Directory.Build.props."
}

if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    $OutputRoot = Join-Path $repoRoot 'artifacts\release'
}

$publishDir = Join-Path $repoRoot 'artifacts\publish\win-x64'
$bundleName = "TRexGamePilot-$Version-win-x64"
$stageDir = Join-Path $repoRoot "artifacts\stage\$bundleName"
$stageAppDir = Join-Path $stageDir 'app'
$zipPath = Join-Path $OutputRoot "$bundleName.zip"
$checksumPath = Join-Path $OutputRoot 'SHA256SUMS.txt'
$auditReportPath = Join-Path $OutputRoot "$bundleName-binary-audit.txt"

Write-Host "=== T-Rex GamePilot Release Packager ($bundleName) ===" -ForegroundColor Cyan

Push-Location $repoRoot
try {
    Write-Host "[1/6] Restoring solution for win-x64..." -ForegroundColor Cyan
    & dotnet restore 'T-Rex.GamePilot.sln' -r win-x64
    if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed with exit code $LASTEXITCODE." }

    if (-not $SkipTests) {
        Write-Host "[2/6] Running Release unit tests..." -ForegroundColor Cyan
        & dotnet test 'tests\TRex.GamePilot.Core.Tests\TRex.GamePilot.Core.Tests.csproj' -c Release --no-restore
        if ($LASTEXITCODE -ne 0) { throw "dotnet test failed with exit code $LASTEXITCODE." }
    }
    else {
        Write-Host "[2/6] Skipping tests (-SkipTests)." -ForegroundColor DarkGray
    }

    if (Test-Path -LiteralPath $publishDir) { Remove-Item -LiteralPath $publishDir -Recurse -Force }
    if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
    New-Item -ItemType Directory -Path $OutputRoot -Force | Out-Null

    Write-Host "[3/6] Publishing Release x64 self-contained payload (win-x64.pubxml)..." -ForegroundColor Cyan
    & dotnet publish 'src\TRex.GamePilot.App\TRex.GamePilot.App.csproj' -c Release -p:Platform=x64 -p:PublishProfile=win-x64 -o $publishDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }

    Write-Host "[4/6] Running shipped-binary legal & hygiene audit..." -ForegroundColor Cyan
    $publishedFiles = @(Get-ChildItem -LiteralPath $publishDir -Recurse -File)
    $violations = New-Object System.Collections.Generic.List[string]

    $prohibitedPatterns = @(
        'WinRing0',
        'PawnIO',
        'OpenRGB',
        'FanControl',
        'HWiNFO',
        'PresentMon',
        'xunit',
        'DesignTimeDataProvider',
        'Core\.Tests'
    )

    foreach ($file in $publishedFiles) {
        if ($file.Extension -ieq '.sys') {
            $violations.Add("Prohibited kernel driver (.sys): $($file.Name)")
        }
        if ($file.Extension -ieq '.pdb') {
            $violations.Add("Unexpected debug symbols (.pdb) in Release publish: $($file.Name)")
        }
        foreach ($pat in $prohibitedPatterns) {
            if ($file.Name -match $pat) {
                $violations.Add("Prohibited/non-redistributable binary match ($pat): $($file.Name)")
            }
        }
    }

    $requiredFiles = @(
        'TRex.GamePilot.App.exe',
        'TRex.GamePilot.App.pri',
        'App.xbf',
        'MainWindow.xbf',
        'Themes\DesignTokens.xbf',
        'Views\OverviewPage.xbf',
        'Assets\TRexAppIcon.ico',
        'Assets\TRexAppIcon.png',
        'LICENSE',
        'THIRD_PARTY_NOTICES.md',
        'licenses\APACHE-2.0-LICENSE.txt',
        'licenses\COMMUNITYTOOLKIT-MVVM-LICENSE.txt',
        'licenses\HIDSHARP-APACHE-2.0-LICENSE.txt',
        'licenses\MICROSOFT-WINDOWS-APP-SDK-LICENSE.txt',
        'licenses\MICROSOFT-WINDOWS-APP-SDK-NOTICE.txt',
        'licenses\MIT-DOTNET-LICENSE.txt',
        'licenses\MPL-2.0-LICENSE.txt'
    )

    foreach ($req in $requiredFiles) {
        $reqPath = Join-Path $publishDir $req
        if (-not (Test-Path -LiteralPath $reqPath -PathType Leaf)) {
            $violations.Add("Missing required package file: $req")
        }
    }

    if ($violations.Count -gt 0) {
        Write-Host "BINARY AUDIT FAILED:" -ForegroundColor Red
        $violations | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
        throw "Shipped-binary legal/hygiene audit failed with $($violations.Count) violation(s)."
    }

    $exePath = Join-Path $publishDir 'TRex.GamePilot.App.exe'
    $signingStatus = 'Unsigned (NotSigned — no code-signing certificate supplied)'

    if (-not [string]::IsNullOrWhiteSpace($CertThumbprint)) {
        if ([string]::IsNullOrWhiteSpace($SignToolPath) -or -not (Test-Path -LiteralPath $SignToolPath -PathType Leaf)) {
            throw "CertThumbprint was provided but SignToolPath '$SignToolPath' was not found."
        }
        Write-Host "  Signing TRex.GamePilot.App.exe with provided certificate thumbprint..." -ForegroundColor Yellow
        $signArgs = @('sign', '/sha1', $CertThumbprint, '/fd', 'SHA256', '/tr', $TimestampUrl, '/td', 'SHA256', $exePath)
        & $SignToolPath @signArgs
        if ($LASTEXITCODE -ne 0) { throw "signtool failed with exit code $LASTEXITCODE." }
        $sig = Get-AuthenticodeSignature -LiteralPath $exePath
        $signingStatus = "$($sig.Status) ($($sig.SignerCertificate.Subject))"
    }
    else {
        $sig = Get-AuthenticodeSignature -LiteralPath $exePath
        $signingStatus = "Unsigned ($($sig.Status) — no code-signing certificate supplied)"
        Write-Host "  SIGNING STATUS: $signingStatus" -ForegroundColor Yellow
    }

    Write-Host "[5/6] Staging release package & README-INSTALL.txt..." -ForegroundColor Cyan
    New-Item -ItemType Directory -Path $stageAppDir -Force | Out-Null
    Copy-Item -Path (Join-Path $publishDir '*') -Destination $stageAppDir -Recurse -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot 'LICENSE') -Destination (Join-Path $stageDir 'LICENSE') -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot 'docs\THIRD_PARTY_NOTICES.md') -Destination (Join-Path $stageDir 'THIRD_PARTY_NOTICES.md') -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot 'docs\licenses') -Destination (Join-Path $stageDir 'licenses') -Recurse -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot 'scripts\Install-TRexGamePilot.ps1') -Destination (Join-Path $stageDir 'Install-TRexGamePilot.ps1') -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot 'scripts\Uninstall-TRexGamePilot.ps1') -Destination (Join-Path $stageDir 'Uninstall-TRexGamePilot.ps1') -Force

    $installReadme = @"
T-Rex GamePilot $Version (Windows 11 x64 — Self-Contained Release Bundle)
==========================================================================

1. VERIFY INTEGRITY (RECOMMENDED)
   Compare SHA-256 checksums against SHA256SUMS.txt before installing:
     Get-FileHash .\$bundleName.zip -Algorithm SHA256

2. STANDARD-USER INSTALL (NO ADMINISTRATOR RIGHTS REQUIRED)
   Extract this entire archive to a local folder, then run:
     powershell -NoProfile -ExecutionPolicy Bypass -File .\Install-TRexGamePilot.ps1

   Default install location : %LOCALAPPDATA%\Programs\TRexGamePilot
   Local user data location : %LOCALAPPDATA%\TRexGamePilot (SQLite DB, profiles, logs, backups)

3. PORTABLE RUN (OPTIONAL)
   You may also run .\app\TRex.GamePilot.App.exe directly.
   To isolate test data without touching %LOCALAPPDATA%\TRexGamePilot, pass:
     .\app\TRex.GamePilot.App.exe --data-dir="C:\Path\To\LocalDataFolder"

4. UPGRADING
   Close T-Rex GamePilot (including from the system tray) and run Install-TRexGamePilot.ps1
   from the new release folder. Your %LOCALAPPDATA%\TRexGamePilot data is preserved, and if
   file staging fails, the previous installation is automatically restored.

5. UNINSTALL & DATA RETENTION
   Uninstall via Windows "Installed apps" or run:
     powershell -NoProfile -ExecutionPolicy Bypass -File "%LOCALAPPDATA%\Programs\TRexGamePilot\Uninstall-TRexGamePilot.ps1"
   By default, your local SQLite data and profiles are PRESERVED.
   Add -RemoveUserData to delete %LOCALAPPDATA%\TRexGamePilot as well.

6. CODE SIGNING & WINDOWS SMARTSCREEN DISCLOSURE
   Signing status: $signingStatus
   Because this release candidate is currently unsigned, Windows SmartScreen may display an
   "Unknown publisher" prompt on first launch. Verify SHA256SUMS.txt from the official release
   before proceeding.

7. LICENSING & PRIVACY
   T-Rex GamePilot is licensed under the MIT License (see LICENSE).
   All third-party notices and verbatim licenses are included in THIRD_PARTY_NOTICES.md and licenses\.
   Zero accounts, zero ads, zero telemetry upload, zero kernel drivers, and zero silent updates.
"@
    Set-Content -LiteralPath (Join-Path $stageDir 'README-INSTALL.txt') -Value $installReadme -Encoding UTF8

    Write-Host "[6/7] Creating portable ZIP archive..." -ForegroundColor Cyan
    if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
    Compress-Archive -Path (Join-Path $stageDir '*') -DestinationPath $zipPath -CompressionLevel Optimal

    $setupExeName = "TRexGamePilot-Setup-$Version-x64.exe"
    $setupExePath = Join-Path $OutputRoot $setupExeName
    $builtSetupExe = $false

    if (-not $SkipInstaller) {
        Write-Host "[7/7] Building standard Windows Setup Wizard ($setupExeName) via Inno Setup 6..." -ForegroundColor Cyan
        $isccCandidates = @(
            $InnoSetupCompilerPath,
            (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
            "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
            "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
        ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }

        $isccExe = $isccCandidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
        if (-not $isccExe) {
            $cmd = Get-Command 'iscc' -ErrorAction SilentlyContinue
            if ($cmd) { $isccExe = $cmd.Source }
        }

        $issScript = Join-Path $repoRoot 'installer\TRexGamePilot.iss'
        if ($isccExe -and (Test-Path -LiteralPath $issScript -PathType Leaf)) {
            if (Test-Path -LiteralPath $setupExePath) { Remove-Item -LiteralPath $setupExePath -Force }
            & $isccExe "/DMyAppVersion=$Version" "/DPublishDir=$publishDir" "/DOutputDirPath=$OutputRoot" $issScript
            if ($LASTEXITCODE -ne 0) { throw "Inno Setup compiler (ISCC.exe) failed with exit code $LASTEXITCODE." }

            if (-not [string]::IsNullOrWhiteSpace($CertThumbprint) -and (Test-Path -LiteralPath $SignToolPath -PathType Leaf)) {
                $signSetupArgs = @('sign', '/sha1', $CertThumbprint, '/fd', 'SHA256', '/tr', $TimestampUrl, '/td', 'SHA256', $setupExePath)
                & $SignToolPath @signSetupArgs
                if ($LASTEXITCODE -ne 0) { throw "signtool failed signing setup.exe with exit code $LASTEXITCODE." }
            }
            $builtSetupExe = Test-Path -LiteralPath $setupExePath -PathType Leaf
        }
        else {
            Write-Warning "Inno Setup 6 (ISCC.exe) not found — skipped $setupExeName (portable ZIP still generated)."
        }
    }
    else {
        Write-Host "[7/7] Skipping Inno Setup installer (-SkipInstaller)." -ForegroundColor DarkGray
    }

    $hashTargets = New-Object System.Collections.Generic.List[hashtable]
    if ($builtSetupExe) {
        $hashTargets.Add(@{ Path = $setupExePath; Label = $setupExeName })
    }
    $hashTargets.Add(@{ Path = $zipPath; Label = "$bundleName.zip" })
    $hashTargets.Add(@{ Path = (Join-Path $stageAppDir 'TRex.GamePilot.App.exe'); Label = "$bundleName/app/TRex.GamePilot.App.exe" })
    $hashTargets.Add(@{ Path = (Join-Path $stageDir 'Install-TRexGamePilot.ps1'); Label = "$bundleName/Install-TRexGamePilot.ps1" })
    $hashTargets.Add(@{ Path = (Join-Path $stageDir 'Uninstall-TRexGamePilot.ps1'); Label = "$bundleName/Uninstall-TRexGamePilot.ps1" })

    $checksumLines = foreach ($item in $hashTargets) {
        $h = (Get-FileHash -LiteralPath $item.Path -Algorithm SHA256).Hash.ToLowerInvariant()
        "$h  $($item.Label)"
    }
    Set-Content -LiteralPath $checksumPath -Value $checksumLines -Encoding UTF8

    $nonMsBinaries = @($publishedFiles | Where-Object {
        $_.Extension -in '.exe', '.dll', '.sys', '.winmd' -and
        $_.Name -notmatch '^(System\.|Microsoft\.|api-ms-|msvcp|vcruntime|ucrtbase|concrt|clr|coreclr|host|mscord|mscorlib|netstandard|WindowsBase|TRex\.|D3D|Direct|dcomp|dwm|Dwm|CoreMessaging|CoreUIComponents|WinRT|WUXC|MRM|Mrm|PushNotifications|WindowsAppRuntime|Workloads|Marshal|marshal|createdump|dbgshim|diasym)'
    } | Sort-Object Name)

    $zipSizeMb = [math]::Round((Get-Item -LiteralPath $zipPath).Length / 1MB, 2)
    $setupSizeLine = if ($builtSetupExe) {
        $setupMb = [math]::Round((Get-Item -LiteralPath $setupExePath).Length / 1MB, 2)
        "Setup Installer: $setupExePath ($setupMb MB)"
    } else {
        "Setup Installer: Skipped / ISCC not installed"
    }
    $uncompressedMb = [math]::Round(($publishedFiles | Measure-Object -Property Length -Sum).Sum / 1MB, 2)

    $auditSummary = @(
        "T-Rex GamePilot Release Binary Audit — $bundleName",
        "Generated UTC : $((Get-Date).ToUniversalTime().ToString('O'))",
        "Signing Status: $signingStatus",
        "Published Files: $($publishedFiles.Count) ($uncompressedMb MB uncompressed)",
        $setupSizeLine,
        "Archive Path   : $zipPath ($zipSizeMb MB compressed)",
        "Kernel Drivers (.sys): 0",
        "Debug Symbols (.pdb) : 0",
        "Prohibited Companion Binaries: 0",
        "",
        "Non-Microsoft / Third-Party & Runtime Helper Binaries Audited ($($nonMsBinaries.Count)):"
    ) + ($nonMsBinaries | ForEach-Object { "  - $($_.Name) ($([math]::Round($_.Length / 1KB, 1)) KB)" })

    Set-Content -LiteralPath $auditReportPath -Value $auditSummary -Encoding UTF8

    Write-Host ""
    Write-Host "PACKAGE READY:" -ForegroundColor Green
    if ($builtSetupExe) {
        $setupMb = [math]::Round((Get-Item -LiteralPath $setupExePath).Length / 1MB, 2)
        Write-Host "  Setup EXE : $setupExePath ($setupMb MB)"
    }
    Write-Host "  ZIP       : $zipPath ($zipSizeMb MB)"
    Write-Host "  Checksums : $checksumPath"
    Write-Host "  Audit Log : $auditReportPath"
    Write-Host "  Signing   : $signingStatus"
}
finally {
    Pop-Location
}
