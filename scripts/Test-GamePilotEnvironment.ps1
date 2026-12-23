[CmdletBinding()]
param()

$ErrorActionPreference = 'Continue'
Write-Host "T-Rex GamePilot Environment Audit" -ForegroundColor Cyan
Write-Host "Computer: $env:COMPUTERNAME"
Write-Host "OS: $([System.Environment]::OSVersion.VersionString)"
Write-Host "PowerShell: $($PSVersionTable.PSVersion)"

function Show-CommandVersion([string]$Name, [string[]]$Arguments = @('--version')) {
    $cmd = Get-Command $Name -ErrorAction SilentlyContinue
    if (-not $cmd) {
        Write-Host ("{0}: NOT FOUND" -f $Name) -ForegroundColor Yellow
        return
    }
    try {
        $result = & $cmd.Source @Arguments 2>&1 | Select-Object -First 4
        Write-Host ("{0}: {1}" -f $Name, ($result -join ' ')) -ForegroundColor Green
    } catch {
        Write-Host ("{0}: found, but version check failed: {1}" -f $Name, $_.Exception.Message) -ForegroundColor Yellow
    }
}

Show-CommandVersion 'dotnet' @('--version')
Show-CommandVersion 'git' @('--version')
Show-CommandVersion 'winget' @('--version')
Show-CommandVersion 'winapp' @('--version')
Show-CommandVersion 'agy' @('--version')

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if ($dotnet) {
    Write-Host "`nInstalled .NET SDKs:" -ForegroundColor Cyan
    & dotnet --list-sdks
    Write-Host "`n.NET runtime information:" -ForegroundColor Cyan
    & dotnet --info | Select-Object -First 22
}

$vswhereCandidates = @(
    "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe",
    "$env:ProgramFiles\Microsoft Visual Studio\Installer\vswhere.exe"
)
$vswhere = $vswhereCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if ($vswhere) {
    Write-Host "`nVisual Studio installations:" -ForegroundColor Cyan
    & $vswhere -all -products '*' -format text
} else {
    Write-Host "vswhere: not found; check Visual Studio Installer manually." -ForegroundColor Yellow
}

Write-Host "`nThis script is read-only. It does not install or modify tools." -ForegroundColor Cyan
