[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$WorkspacePath,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$KitRoot = Split-Path -Parent $PSScriptRoot
$Target = [System.IO.Path]::GetFullPath($WorkspacePath)
if (-not (Test-Path -LiteralPath $Target -PathType Container)) {
    throw "Workspace folder does not exist: $Target. Create the project folder first."
}

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
function Copy-KitTreeSafely([string]$SourceRoot, [string]$DestinationRoot) {
    New-Item -ItemType Directory -Force -Path $DestinationRoot | Out-Null
    Get-ChildItem -LiteralPath $SourceRoot -File -Recurse | ForEach-Object {
        $relative = $_.FullName.Substring($SourceRoot.Length).TrimStart('\', '/')
        $destination = Join-Path $DestinationRoot $relative
        $parent = Split-Path -Parent $destination
        New-Item -ItemType Directory -Force -Path $parent | Out-Null
        if (Test-Path -LiteralPath $destination) {
            if (-not $Force) {
                Write-Warning "Keeping existing file: $destination"
                return
            }
            $backup = "$destination.backup-$stamp"
            Copy-Item -LiteralPath $destination -Destination $backup -Force
            Write-Host "Backed up: $backup" -ForegroundColor Yellow
        }
        Copy-Item -LiteralPath $_.FullName -Destination $destination -Force
        Write-Host "Installed: $destination" -ForegroundColor Green
    }
}

$sourceAgents = Join-Path $KitRoot 'AGENTS.md'
$targetAgents = Join-Path $Target 'AGENTS.md'
if (Test-Path -LiteralPath $targetAgents) {
    if ($Force) {
        Copy-Item -LiteralPath $targetAgents -Destination "$targetAgents.backup-$stamp" -Force
        Copy-Item -LiteralPath $sourceAgents -Destination $targetAgents -Force
        Write-Host 'Updated AGENTS.md (previous version backed up).' -ForegroundColor Green
    } else {
        Write-Warning 'Keeping existing AGENTS.md. Merge the kit instructions manually if needed.'
    }
} else {
    Copy-Item -LiteralPath $sourceAgents -Destination $targetAgents
    Write-Host "Installed: $targetAgents" -ForegroundColor Green
}

Copy-KitTreeSafely -SourceRoot (Join-Path $KitRoot '.agents') -DestinationRoot (Join-Path $Target '.agents')
Copy-KitTreeSafely -SourceRoot (Join-Path $KitRoot 'docs') -DestinationRoot (Join-Path $Target 'docs')
Copy-KitTreeSafely -SourceRoot (Join-Path $KitRoot 'assets') -DestinationRoot (Join-Path $Target 'assets')

Write-Host 'Kit installation completed.' -ForegroundColor Green
Write-Host "Workspace: $Target"
Write-Host 'Open this folder in Antigravity, verify the skills are discovered, then execute Phase 00 only.' -ForegroundColor Cyan
