# TEST-006: one-command local E2E gate. Needs an interactive desktop session -
# the tests launch the real LuaTools.exe and drive it through UI Automation.
# Usage: .\scripts\run-e2e.ps1 [-Filter "FullyQualifiedName~Navigation"]
param(
    [string]$Filter = "Category=E2E"
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
Push-Location $repo
try {
    Write-Host "Building test assembly..." -ForegroundColor Cyan
    dotnet build tests/LuaTools.Tests/LuaTools.Tests.csproj -v q
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host "Running E2E ($Filter) - windows will flash on screen." -ForegroundColor Cyan
    $env:LUATOOLS_E2E = '1'
    dotnet test tests/LuaTools.Tests/LuaTools.Tests.csproj --no-build --filter $Filter
    exit $LASTEXITCODE
}
finally {
    Remove-Item Env:\LUATOOLS_E2E -ErrorAction SilentlyContinue
    Pop-Location
}
