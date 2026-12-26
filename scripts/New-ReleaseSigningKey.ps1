<#
.SYNOPSIS
    Generates a free, permanent NIST P-256 (ECDSA) key pair for signing Power Tray SHA256SUMS.txt releases.
    Works natively on both PowerShell 7+ (pwsh) and Windows PowerShell 5.1 (.NET Framework 4.8) with zero external tools.

.DESCRIPTION
    Writes the private key (PKCS#8 PEM) and public key (SPKI PEM) outside the git repository
    (default: %USERPROFILE%\.powertray-signing\) and restricts NTFS ACLs on the private key to the current user only.
    Never commit the private key to source control.
#>
[CmdletBinding()]
param(
    [string]$OutputDir = "",
    [switch]$Force
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $env:USERPROFILE ".powertray-signing"
}

$privPath = Join-Path $OutputDir "release-signing-private.pem"
$pubPath  = Join-Path $OutputDir "release-signing-public.pem"

if ((-not $Force) -and ((Test-Path -LiteralPath $privPath) -or (Test-Path -LiteralPath $pubPath))) {
    throw "Signing key files already exist in '$OutputDir'. Pass -Force only if you intentionally want to rotate/overwrite them."
}

if (-not (Test-Path -LiteralPath $OutputDir)) {
    $null = [System.IO.Directory]::CreateDirectory($OutputDir)
}

function ConvertTo-PemString {
    param(
        [Parameter(Mandatory = $true)][string]$Label,
        [Parameter(Mandatory = $true)][byte[]]$DerBytes
    )
    $b64 = [Convert]::ToBase64String($DerBytes)
    $sb = New-Object System.Text.StringBuilder
    $null = $sb.AppendLine("-----BEGIN $Label-----")
    for ($i = 0; $i -lt $b64.Length; $i += 64) {
        $len = [Math]::Min(64, $b64.Length - $i)
        $null = $sb.AppendLine($b64.Substring($i, $len))
    }
    $null = $sb.Append("-----END $Label-----")
    return $sb.ToString()
}

$privPem = $null
$pubPem = $null

$hasModernPem = $null -ne ([System.Security.Cryptography.ECDsa].GetMethod("ExportPkcs8PrivateKeyPem", [Type[]]@()))
if ($hasModernPem) {
    $ecdsa = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
    try {
        $privPem = $ecdsa.ExportPkcs8PrivateKeyPem().Trim()
        $pubPem  = $ecdsa.ExportSubjectPublicKeyInfoPem().Trim()
    }
    finally {
        $ecdsa.Dispose()
    }
}
else {
    # Windows PowerShell 5.1 (.NET Framework 4.8) native CNG NIST P-256 export -> RFC 5958 PKCS#8 & RFC 5480 SPKI PEM.
    $cngParams = New-Object System.Security.Cryptography.CngKeyCreationParameters
    $cngParams.ExportPolicy = [System.Security.Cryptography.CngExportPolicies]::AllowPlaintextExport
    $cngKey = [System.Security.Cryptography.CngKey]::Create([System.Security.Cryptography.CngAlgorithm]::ECDsaP256, $null, $cngParams)
    try {
        [byte[]]$blob = $cngKey.Export([System.Security.Cryptography.CngKeyBlobFormat]::EccPrivateBlob)
        # EccPrivateBlob for P-256: 8-byte header ("ECS2" + uint32(32)) + X(32) + Y(32) + D(32) = 104 bytes.
        if ($blob.Length -ne 104 -or $blob[0] -ne 0x45 -or $blob[1] -ne 0x43 -or $blob[2] -ne 0x53 -or $blob[3] -ne 0x32) {
            throw "Unexpected CNG EccPrivateBlob format (length=$($blob.Length))."
        }

        [byte[]]$x = New-Object byte[] 32
        [byte[]]$y = New-Object byte[] 32
        [byte[]]$d = New-Object byte[] 32
        [Array]::Copy($blob, 8,  $x, 0, 32)
        [Array]::Copy($blob, 40, $y, 0, 32)
        [Array]::Copy($blob, 72, $d, 0, 32)

        # Uncompressed EC point: 0x04 || X || Y (65 bytes)
        [byte[]]$uncompressed = New-Object byte[] 65
        $uncompressed[0] = 0x04
        [Array]::Copy($x, 0, $uncompressed, 1, 32)
        [Array]::Copy($y, 0, $uncompressed, 33, 32)

        # SPKI DER (91 bytes): SEQUENCE(89) { AlgId(id-ecPublicKey, prime256v1), BIT STRING(00 || 04 || X || Y) }
        [byte[]]$spkiPrefix = @(
            0x30, 0x59,
            0x30, 0x13,
            0x06, 0x07, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x02, 0x01,
            0x06, 0x08, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x03, 0x01, 0x07,
            0x03, 0x42, 0x00
        )
        [byte[]]$spkiDer = New-Object byte[] ($spkiPrefix.Length + $uncompressed.Length)
        [Array]::Copy($spkiPrefix, 0, $spkiDer, 0, $spkiPrefix.Length)
        [Array]::Copy($uncompressed, 0, $spkiDer, $spkiPrefix.Length, $uncompressed.Length)

        # PKCS#8 DER (138 bytes): SEQUENCE(135) { v=0, AlgId, OCTET STRING(ECPrivateKey { v=1, D(32), [1] pubkey(65) }) }
        [byte[]]$pkcs8Prefix = @(
            0x30, 0x81, 0x87,
            0x02, 0x01, 0x00,
            0x30, 0x13,
            0x06, 0x07, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x02, 0x01,
            0x06, 0x08, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x03, 0x01, 0x07,
            0x04, 0x6D,
            0x30, 0x6B,
            0x02, 0x01, 0x01,
            0x04, 0x20
        )
        [byte[]]$pkcs8Mid = @(0xA1, 0x44, 0x03, 0x42, 0x00)
        [byte[]]$pkcs8Der = New-Object byte[] ($pkcs8Prefix.Length + 32 + $pkcs8Mid.Length + 65)
        $off = 0
        [Array]::Copy($pkcs8Prefix, 0, $pkcs8Der, $off, $pkcs8Prefix.Length); $off += $pkcs8Prefix.Length
        [Array]::Copy($d, 0, $pkcs8Der, $off, 32); $off += 32
        [Array]::Copy($pkcs8Mid, 0, $pkcs8Der, $off, $pkcs8Mid.Length); $off += $pkcs8Mid.Length
        [Array]::Copy($uncompressed, 0, $pkcs8Der, $off, 65)

        $privPem = ConvertTo-PemString -Label "PRIVATE KEY" -DerBytes $pkcs8Der
        $pubPem  = ConvertTo-PemString -Label "PUBLIC KEY"  -DerBytes $spkiDer

        # Zero sensitive raw arrays immediately.
        [Array]::Clear($blob, 0, $blob.Length)
        [Array]::Clear($d, 0, $d.Length)
        [Array]::Clear($pkcs8Der, 0, $pkcs8Der.Length)
    }
    finally {
        $cngKey.Dispose()
    }
}

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($privPath, $privPem + "`n", $utf8NoBom)
[System.IO.File]::WriteAllText($pubPath,  $pubPem  + "`n", $utf8NoBom)

# Lock private key file permissions to the current user only on Windows.
if ($env:OS -eq "Windows_NT") {
    $currentUser = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
    $null = & icacls.exe $privPath /inheritance:r /grant:r "${currentUser}:(F)" 2>$null
}

Write-Host "Generated ECDSA P-256 release signing key pair:" -ForegroundColor Green
Write-Host "  Private key (KEEP SECRET, NEVER COMMIT): $privPath"
Write-Host "  Public key  (safe to pin in source):     $pubPath"
