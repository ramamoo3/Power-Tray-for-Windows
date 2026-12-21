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

function Remove-CSharpComments {
    param([string]$Code)
    # Preserve verbatim/quoted string & char literals while removing /* ... */ and // ... comments.
    $pattern = '(@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|''(?:\\.|[^''\\])*'')|(/\*[\s\S]*?\*/|//[^\r\n]*)'
    return [System.Text.RegularExpressions.Regex]::Replace($Code, $pattern, {
        param($m)
        if ($m.Groups[1].Success) { return $m.Groups[1].Value }
        return ''
    })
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
$csCount = 0
$opcodeStatus = "skipped"

if (Test-Path -LiteralPath $srcDir) {
    foreach ($manifest in @(Get-ChildItem -LiteralPath $srcDir -Recurse -File -Filter *.manifest)) {
        $raw = [System.IO.File]::ReadAllText($manifest.FullName)
        $noComments = [System.Text.RegularExpressions.Regex]::Replace($raw, '(?s)<!--.*?-->', '')
        if ($noComments -match '(?i)requireAdministrator|highestAvailable') {
            $elevHits += $manifest.FullName
        }
    }

    if ($elevHits.Count -gt 0) {
        Write-Error ("Elevated application manifest is prohibited in v1: " + ($elevHits -join ", "))
        exit 1
    }

    # Golden call-site allowlists across src/**/*.cs (excluding bin/obj/.git).
    $httpAllowlist = @("src/PowerTray.Core/ReleaseUpdateService.cs")
    $nvmlAllowlist = @("src/PowerTray.Windows/Win32GpuMonitor.cs")
    $violations = @()

    $csFiles = @(Get-ChildItem -LiteralPath $srcDir -Recurse -File -Filter *.cs | Where-Object {
        $relCheck = $_.FullName.Substring($resolvedRoot.Length)
        $relCheck -notmatch '(^|[\\/])(obj|bin|\.git)([\\/]|$)'
    })
    $csCount = $csFiles.Count

    foreach ($cs in $csFiles) {
        $rel = $cs.FullName.Substring($resolvedRoot.Length).TrimStart('\', '/').Replace('\', '/')
        $raw = [System.IO.File]::ReadAllText($cs.FullName)
        $code = Remove-CSharpComments -Code $raw

        if ($code -match '\b(HidD_\w+|HidP_\w+|IOCTL_HID_\w+)\b|hid\.dll' -and
            $rel -ne 'src/PowerTray.Windows/Win32ThermalFanReader.cs') {
            $violations += "Native HID access outside the Blade thermal adapter: $rel"
        }
        if ($code -match '\bTrySendAuditedWrite\b' -and
            $rel -notin @('src/PowerTray.Windows/Win32ThermalFanReader.cs','src/PowerTray.Windows/Win32ThermalFanReader.OemControls.cs')) {
            $violations += "Unexpected device write path: $rel"
        }
        if ($rel -eq 'src/PowerTray.Windows/Win32ThermalFanReader.cs' -and
            $code -notmatch 'if\s*\(\s*!RazerEcProtocol\.IsCoolingWrite\(command\)\s*\)') {
            $violations += "Cooling-only write filter missing: $rel"
        }
        if ($rel -like 'src/PowerTray.Windows/*' -and $code -match 'RazerAuditedWriteCommand\.(SetBatteryCareLimit|SetKeyboardBrightness|SetLidLogoPower)') {
            $violations += "Non-cooling vendor write in Windows adapter: $rel"
        }
        if ($code -match '\b(HttpClient|SocketsHttpHandler|HttpMessageInvoker)\b' -and ($httpAllowlist -notcontains $rel)) {
            $violations += "HTTP client API outside allowlist: $rel"
        }
        if ($code -match '\b(WebClient|HttpWebRequest)\b') {
            $violations += "Prohibited legacy HTTP API (WebClient/HttpWebRequest): $rel"
        }
        if ($code -match '(nvml\.dll|\bnvmlInit)') {
            if ($nvmlAllowlist -notcontains $rel) {
                $violations += "NVML reference outside D0-only allowlist: $rel"
            }
        }
    }

    if ($violations.Count -gt 0) {
        Write-Error ("Static call-site allowlist violation(s):`n - " + ($violations -join "`n - "))
        exit 1
    }

    # Verify RazerAuditedWriteCommand enum contains ONLY the 5 audited standard-user SET opcodes.
    $ecPath = Join-Path $resolvedRoot "src\PowerTray.Core\RazerEcProtocol.cs"
    if (Test-Path -LiteralPath $ecPath -PathType Leaf) {
        $ecRaw = [System.IO.File]::ReadAllText($ecPath)
        $ecCode = Remove-CSharpComments -Code $ecRaw
        $enumMatch = [System.Text.RegularExpressions.Regex]::Match($ecCode, 'enum\s+RazerAuditedWriteCommand[^{]*\{([^}]*)\}')
        if (-not $enumMatch.Success) {
            Write-Error "Could not locate enum RazerAuditedWriteCommand in RazerEcProtocol.cs."
            exit 1
        }
        $body = $enumMatch.Groups[1].Value
        $foundOpcodes = @([System.Text.RegularExpressions.Regex]::Matches($body, '0x[0-9a-fA-F]+') | ForEach-Object { $_.Value.ToLowerInvariant() } | Sort-Object -Unique)
        $expectedOpcodes = @("0x0300", "0x0303", "0x0712", "0x0d01", "0x0d02")
        $forbiddenOpcodes = @("0x0004", "0x0d07", "0x070f")
        foreach ($bad in $forbiddenOpcodes) {
            if ($foundOpcodes -contains $bad) {
                Write-Error "Prohibited Razer EC SET opcode $bad found in RazerAuditedWriteCommand!"
                exit 1
            }
        }
        $diff = Compare-Object -ReferenceObject $expectedOpcodes -DifferenceObject $foundOpcodes
        if ($null -ne $diff) {
            Write-Error ("RazerAuditedWriteCommand opcode set mismatch! Expected: " + ($expectedOpcodes -join ", ") + " | Found: " + ($foundOpcodes -join ", "))
            exit 1
        }
        $opcodeStatus = "5/5-allowlisted"
    }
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

Write-Host "Static safety audit PASSED (files=$($projectFiles.Count), cs=$csCount, pkgs=0, unsafe=0, elev=0, callSites=ok, ecWriteEnum=$opcodeStatus)."
exit 0
