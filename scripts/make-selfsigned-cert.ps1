# SUP-004 dev tool: mint a self-signed code-signing certificate and export the
# .pfx + base64 for the SIGNING_CERT_B64 secret. Self-signed binaries still show
# "unknown publisher" - this proves the signing PIPELINE works; trusted
# signatures need a CA cert (SignPath Foundation is free for approved OSS).
# Usage: .\scripts\make-selfsigned-cert.ps1 [-Name "LuaTools Dev"] [-OutDir .\out]
param(
    [string]$Name = "LuaTools Dev",
    [string]$OutDir = "$env:TEMP\luatools-sign",
    [string]$Password = "luatools-dev"
)

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $OutDir | Out-Null

$cert = New-SelfSignedCertificate `
    -Type CodeSigningCert `
    -Subject "CN=$Name" `
    -KeyExportPolicy Exportable `
    -KeySpec Signature `
    -KeyLength 2048 `
    -HashAlgorithm sha256 `
    -CertStoreLocation "Cert:\CurrentUser\My" `
    -NotAfter (Get-Date).AddYears(3)

$secure = ConvertTo-SecureString -String $Password -Force -AsPlainText
$pfxPath = Join-Path $OutDir "signing.pfx"
Export-PfxCertificate -Cert $cert -FilePath $pfxPath -Password $secure | Out-Null

$b64 = [Convert]::ToBase64String([IO.File]::ReadAllBytes($pfxPath))
$b64Path = Join-Path $OutDir "signing.pfx.b64.txt"
Set-Content -Path $b64Path -Value $b64 -NoNewline

$pubPath = Join-Path $OutDir "signing-public.cer"
Export-Certificate -Cert $cert -FilePath $pubPath | Out-Null

Write-Host "Thumbprint : $($cert.Thumbprint)"
Write-Host "PFX        : $pfxPath"
Write-Host "Base64     : $b64Path  (paste into secret SIGNING_CERT_B64)"
Write-Host "Password   : $Password  (secret SIGNING_CERT_PASSWORD)"
Write-Host "Public cert: $pubPath  (import into TrustedPublisher to silence warnings)"
