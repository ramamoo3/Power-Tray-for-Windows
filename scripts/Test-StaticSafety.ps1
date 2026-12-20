param(
    [string]$RootDir = (Split-Path -Parent $PSScriptRoot),
    [switch]$SkipPsSyntaxCheck
)

$ErrorActionPreference = "Stop"

if (-not (Test-Path -LiteralPath $RootDir)) {
    Write-Error "RootDir does not exist: $RootDir"
    exit 1
}

$resolvedRoot = (Resolve-Path -LiteralPath $RootDir).Path

function Get-ProjectFiles {
    param([string]$BaseDir)
    Get-ChildItem -LiteralPath $BaseDir -Recurse -File | Where-Object {
        $ext = $_.Extension.ToLowerInvariant()
        if ($ext -ne '.csproj' -and $ext -ne '.props' -and $ext -ne '.targets') {
            return $false
        }
        $rel = $_.FullName.Substring($BaseDir.Length)
        $rel -notmatch '(^|[\\/])(obj|bin|\.git)([\\/]|$)'
    }
}

$projectFiles = @(Get-ProjectFiles -BaseDir $resolvedRoot)
$pkgHits = @()
$unsafeHits = @()

foreach ($file in $projectFiles) {
    $raw = [System.IO.File]::ReadAllText($file.FullName)
    $noComments = [System.Text.RegularExpressions.Regex]::Replace($raw, '(?s)<!--.*?-->', '')
    if ($noComments -match '(?i)<\s*(PackageReference|PackageVersion|GlobalPackageReference)\b') {
        $pkgHits += $file.FullName
    }
    if ($noComments -match '(?i)<\s*AllowUnsafeBlocks\b[^>]*>\s*true\s*</\s*AllowUnsafeBlocks\s*>') {
        $unsafeHits += $file.FullName
    }
}

if ($pkgHits.Count -gt 0) {
    Write-Error ("Third-party package reference element found in MSBuild file(s): " + ($pkgHits -join ", "))
    exit 1
}

if ($unsafeHits.Count -gt 0) {
    Write-Error ("AllowUnsafeBlocks=true is prohibited in MSBuild file(s): " + ($unsafeHits -join ", "))
    exit 1
}

$srcDir = Join-Path $resolvedRoot "src"
$elevHits = @()
if (Test-Path -LiteralPath $srcDir) {
    foreach ($manifest in @(Get-ChildItem -LiteralPath $srcDir -Recurse -File -Filter *.manifest)) {
        $raw = [System.IO.File]::ReadAllText($manifest.FullName)
        $noComments = [System.Text.RegularExpressions.Regex]::Replace($raw, '(?s)<!--.*?-->', '')
        if ($noComments -match '(?i)requireAdministrator|highestAvailable') {
            $elevHits += $manifest.FullName
        }
    }
}

if ($elevHits.Count -gt 0) {
    Write-Error ("Elevated application manifest is prohibited in v1: " + ($elevHits -join ", "))
    exit 1
}

if (-not $SkipPsSyntaxCheck) {
    $scriptsDir = Join-Path $resolvedRoot "scripts"
    if (Test-Path -LiteralPath $scriptsDir) {
        foreach ($psFile in @(Get-ChildItem -LiteralPath $scriptsDir -File -Filter *.ps1 | Sort-Object Name)) {
            $tokens = $null
            $errs = $null
            $null = [System.Management.Automation.Language.Parser]::ParseFile($psFile.FullName, [ref]$tokens, [ref]$errs)
            if ($errs.Count -gt 0) {
                Write-Error ("PowerShell syntax error in $($psFile.Name): " + (($errs | ForEach-Object { $_.Message }) -join "; "))
                exit 1
            }
        }
    }
}

Write-Host "Static safety audit PASSED (files=$($projectFiles.Count), pkgs=0, unsafe=0, elev=0)."
exit 0
