# Signs the OptiScaler NR build archive with the same update key the app already trusts.
# Writes the two lines for the GitHub release notes into a text file next to the archive.
# It does NOT publish anything and never prints the private key.
# Usage: .\sign-dlss-build.ps1 -Zip "C:\path\OptiScaler-NR-RU.zip"
param([Parameter(Mandatory = $true)][string]$Zip)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security

if (-not (Test-Path -LiteralPath $Zip -PathType Leaf)) { throw "archive not found: $Zip" }
$keyFile = Join-Path (Join-Path $env:USERPROFILE '.game-optimizer') 'update-signing-key.bin'
if (-not (Test-Path -LiteralPath $keyFile)) { throw "private key not found: $keyFile" }
$pubFile = Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) 'update-key.txt'
if (-not (Test-Path -LiteralPath $pubFile)) { throw "public key not found: $pubFile" }

# The signed value is the prefix plus the archive SHA-256 (same rule the app checks)
$sha = (Get-FileHash -LiteralPath $Zip -Algorithm SHA256).Hash.ToLowerInvariant()
$msg = [Text.Encoding]::UTF8.GetBytes("GO-DLSS-BUILD-v1`n" + $sha)
$shaAlg = [System.Security.Cryptography.SHA256]::Create()
$hash = $null
try { $hash = $shaAlg.ComputeHash($msg) } finally { $shaAlg.Dispose() }
$oid = [System.Security.Cryptography.CryptoConfig]::MapNameToOID('SHA256')

$rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider
$rsa.PersistKeyInCsp = $false
try {
    $privXml = [Text.Encoding]::UTF8.GetString([System.Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($keyFile), $null, 'CurrentUser'))
    $rsa.FromXmlString($privXml)
    $privXml = $null
    $sigBytes = $rsa.SignHash($hash, $oid)
} finally {
    $rsa.Dispose()
}

# Check the new signature with the PUBLIC key before anything is written
$pub = New-Object System.Security.Cryptography.RSACryptoServiceProvider
$pub.PersistKeyInCsp = $false
try {
    $pub.FromXmlString([IO.File]::ReadAllText($pubFile, [Text.Encoding]::UTF8).Trim())
    if (-not $pub.VerifyHash($hash, $oid, $sigBytes)) { throw 'signature does not verify with the public key - nothing written' }
} finally {
    $pub.Dispose()
}

$sig = [Convert]::ToBase64String($sigBytes)
$notesFile = $Zip + '.release-notes.txt'
$text = "NR-SHA256: $sha`r`nNR-SIGNATURE: $sig`r`n"
[IO.File]::WriteAllText($notesFile, $text, (New-Object Text.UTF8Encoding $false))
"Signed and verified. Archive SHA-256: $sha"
"Release-notes lines written to: $notesFile"
"Nothing was published."
