# SUP-004: push the signing secrets to this repo's GitHub remote and flip the
# SIGNING_ENABLED variable so release.yml's `sign` job activates.
# Needs: GitHub CLI installed (`winget install GitHub.cli`) + `gh auth login`.
# Usage: .\scripts\set-signing-secrets.ps1 [-PfxPath <path>] [-PfxPassword <pass>]
param(
    [string]$PfxPath = "$env:TEMP\luatools-sign\signing.pfx",
    [string]$PfxPassword = "luatools-dev"
)

$ErrorActionPreference = 'Stop'
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
    throw "GitHub CLI not found. Install: winget install GitHub.cli ; then: gh auth login"
}
if (-not (Test-Path $PfxPath)) {
    throw "PFX not found at $PfxPath - run .\scripts\make-selfsigned-cert.ps1 first"
}

$b64 = [Convert]::ToBase64String([IO.File]::ReadAllBytes($PfxPath))
$b64 | gh secret set SIGNING_CERT_B64
$PfxPassword | gh secret set SIGNING_CERT_PASSWORD
gh variable set SIGNING_ENABLED --body "true"

Write-Host "Done. Next published release will sign .exe/.msi/.dll assets."
Write-Host "Verify: gh secret list ; gh variable list"
