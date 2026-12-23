[CmdletBinding()]
param(
    [string]$SolutionPath = '',
    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'
if (-not $SolutionPath) {
    $solution = Get-ChildItem -Path (Get-Location) -Filter '*.sln' -File -Recurse | Select-Object -First 1
    if (-not $solution) { throw 'No .sln file found. Pass -SolutionPath explicitly.' }
    $SolutionPath = $solution.FullName
}
if (-not (Test-Path -LiteralPath $SolutionPath -PathType Leaf)) { throw "Solution not found: $SolutionPath" }

Write-Host "Quality gate: $SolutionPath" -ForegroundColor Cyan
if (-not $NoRestore) {
    dotnet restore $SolutionPath
    if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed with exit code $LASTEXITCODE" }
}

dotnet build $SolutionPath -c Release --no-restore
if ($LASTEXITCODE -ne 0) { throw "Release build failed with exit code $LASTEXITCODE" }

dotnet test $SolutionPath -c Release --no-build
if ($LASTEXITCODE -ne 0) { throw "Tests failed with exit code $LASTEXITCODE" }

Write-Host 'Restore/build/test quality gate passed.' -ForegroundColor Green
