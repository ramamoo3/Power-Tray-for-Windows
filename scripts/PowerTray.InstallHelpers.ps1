# Shared, testable helper functions for Power Tray install & uninstall scripts (PowerShell 5.1+).
# All filesystem operations use -LiteralPath to safely support spaces, brackets ([ ]), and Unicode.

Set-StrictMode -Version Latest

$script:PowerTrayManifestFileName = "powertray-install-manifest.json"
$script:PowerTrayManifestSchemaVersion = 1

function Get-PowerTrayCanonicalPath {
    param(
        [Parameter(Mandatory = $true)][string]$Path
    )

    if ([string]::IsNullOrWhiteSpace($Path)) {
        throw "Path cannot be empty."
    }
    if ($Path.IndexOfAny([char[]]@('*', '?', "`0", "`r", "`n")) -ge 0) {
        throw "Path contains invalid wildcard or control characters: '$Path'."
    }
    $full = [System.IO.Path]::GetFullPath($Path)
    $root = [System.IO.Path]::GetPathRoot($full)
    if (-not [string]::IsNullOrEmpty($full) -and $full.Length -gt $root.Length) {
        $full = $full.TrimEnd('\', '/')
    }
    return $full
}

function Test-PowerTrayPathIsReparsePoint {
    param(
        [Parameter(Mandatory = $true)][string]$LiteralPath
    )

    if (-not (Test-Path -LiteralPath $LiteralPath)) {
        return $false
    }
    $item = Get-Item -LiteralPath $LiteralPath -Force -ErrorAction Stop
    return (($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0)
}

function Test-PowerTrayNoReparseAncestors {
    param(
        [Parameter(Mandatory = $true)][string]$CanonicalPath
    )

    $root = [System.IO.Path]::GetPathRoot($CanonicalPath)
    $cursor = $CanonicalPath
    while (-not [string]::IsNullOrEmpty($cursor)) {
        if (Test-Path -LiteralPath $cursor) {
            if (Test-PowerTrayPathIsReparsePoint -LiteralPath $cursor) {
                return $false
            }
        }
        if ($cursor.Equals($root, [System.StringComparison]::OrdinalIgnoreCase)) {
            break
        }
        $parent = [System.IO.Path]::GetDirectoryName($cursor)
        if ([string]::IsNullOrEmpty($parent) -or $parent.Equals($cursor, [System.StringComparison]::OrdinalIgnoreCase)) {
            break
        }
        $cursor = $parent
    }
    return $true
}

function Test-PowerTraySubPath {
    param(
        [Parameter(Mandatory = $true)][string]$BaseCanonical,
        [Parameter(Mandatory = $true)][string]$CandidateCanonical
    )

    if ($CandidateCanonical.Equals($BaseCanonical, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $true
    }
    $prefix = $BaseCanonical.TrimEnd('\') + '\'
    return $CandidateCanonical.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)
}

function Test-PowerTraySafeInstallTarget {
    param(
        [Parameter(Mandatory = $true)][string]$InstallDir,
        [string]$SourceDir = ""
    )

    try {
        $canonical = Get-PowerTrayCanonicalPath -Path $InstallDir
    } catch {
        return @{ Valid = $false; CanonicalPath = ""; Reason = $_.Exception.Message }
    }

    $root = [System.IO.Path]::GetPathRoot($canonical)
    if ($canonical.Equals($root, [System.StringComparison]::OrdinalIgnoreCase) -or
        $canonical.TrimEnd('\').Equals($root.TrimEnd('\'), [System.StringComparison]::OrdinalIgnoreCase)) {
        return @{ Valid = $false; CanonicalPath = $canonical; Reason = "Refusing to use a drive root as install directory: '$canonical'." }
    }

    if ($canonical.StartsWith('\\', [System.StringComparison]::Ordinal)) {
        return @{ Valid = $false; CanonicalPath = $canonical; Reason = "Refusing to install to a UNC or device path: '$canonical'." }
    }

    $forbiddenRoots = @()
    foreach ($candidateEnv in @(
        $env:USERPROFILE,
        $env:LOCALAPPDATA,
        $(if ($env:LOCALAPPDATA) { Join-Path $env:LOCALAPPDATA "Programs" }),
        $env:APPDATA,
        $env:WINDIR,
        $env:SystemRoot,
        $env:ProgramFiles,
        ${env:ProgramFiles(x86)},
        $env:TEMP,
        $env:TMP
    )) {
        if (-not [string]::IsNullOrWhiteSpace($candidateEnv)) {
            try { $forbiddenRoots += (Get-PowerTrayCanonicalPath -Path $candidateEnv) } catch {}
        }
    }

    foreach ($bad in $forbiddenRoots) {
        if ($canonical.Equals($bad, [System.StringComparison]::OrdinalIgnoreCase)) {
            return @{ Valid = $false; CanonicalPath = $canonical; Reason = "Refusing to use system/profile root directory: '$canonical'." }
        }
    }

    # Prevent direct installation inside Windows system directories.
    foreach ($sysRoot in @($env:WINDIR, $env:SystemRoot)) {
        if (-not [string]::IsNullOrWhiteSpace($sysRoot)) {
            try {
                $sysCanon = Get-PowerTrayCanonicalPath -Path $sysRoot
                if (Test-PowerTraySubPath -BaseCanonical $sysCanon -CandidateCanonical $canonical) {
                    return @{ Valid = $false; CanonicalPath = $canonical; Reason = "Refusing to use a Windows system subdirectory: '$canonical'." }
                }
            } catch {}
        }
    }

    if (-not (Test-PowerTrayNoReparseAncestors -CanonicalPath $canonical)) {
        return @{ Valid = $false; CanonicalPath = $canonical; Reason = "Install path contains a symlink or reparse point: '$canonical'." }
    }

    if (-not [string]::IsNullOrWhiteSpace($SourceDir)) {
        try {
            $srcCanon = Get-PowerTrayCanonicalPath -Path $SourceDir
            if ((Test-PowerTraySubPath -BaseCanonical $srcCanon -CandidateCanonical $canonical) -or
                (Test-PowerTraySubPath -BaseCanonical $canonical -CandidateCanonical $srcCanon)) {
                return @{ Valid = $false; CanonicalPath = $canonical; Reason = "Install directory overlaps source directory ('$srcCanon' vs '$canonical')." }
            }
        } catch {
            return @{ Valid = $false; CanonicalPath = $canonical; Reason = "Invalid source directory: $($_.Exception.Message)" }
        }
    }

    return @{ Valid = $true; CanonicalPath = $canonical; Reason = "" }
}

function Test-PowerTrayOwnedEntryPath {
    param(
        [Parameter(Mandatory = $true)][string]$CanonicalRoot,
        [Parameter(Mandatory = $true)][string]$RelativePath
    )

    if ([string]::IsNullOrWhiteSpace($RelativePath)) {
        return @{ Valid = $false; FullPath = ""; Reason = "Empty manifest entry." }
    }
    if ($RelativePath.IndexOfAny([char[]]@('*', '?', ':', "`0", "`r", "`n")) -ge 0) {
        return @{ Valid = $false; FullPath = ""; Reason = "Manifest entry contains illegal characters: '$RelativePath'." }
    }
    if ([System.IO.Path]::IsPathRooted($RelativePath)) {
        return @{ Valid = $false; FullPath = ""; Reason = "Manifest entry must be relative: '$RelativePath'." }
    }

    $normalizedRel = $RelativePath.Replace('/', '\').TrimStart('\')
    $segments = $normalizedRel.Split('\')
    foreach ($seg in $segments) {
        if ($seg -eq ".." -or $seg -eq "." -or [string]::IsNullOrWhiteSpace($seg)) {
            return @{ Valid = $false; FullPath = ""; Reason = "Manifest entry contains traversal or empty segment: '$RelativePath'." }
        }
    }

    $combined = [System.IO.Path]::GetFullPath((Join-Path $CanonicalRoot $normalizedRel))
    $rootPrefix = $CanonicalRoot.TrimEnd('\') + '\'
    if (-not $combined.StartsWith($rootPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
        return @{ Valid = $false; FullPath = ""; Reason = "Manifest entry escapes install root: '$RelativePath'." }
    }

    # Verify no intermediate or target segment under CanonicalRoot is a reparse point.
    $cursor = $CanonicalRoot
    foreach ($seg in $segments) {
        $cursor = Join-Path $cursor $seg
        if (Test-Path -LiteralPath $cursor) {
            if (Test-PowerTrayPathIsReparsePoint -LiteralPath $cursor) {
                return @{ Valid = $false; FullPath = $combined; Reason = "Refusing to traverse or delete reparse point: '$RelativePath'." }
            }
        }
    }

    return @{ Valid = $true; FullPath = $combined; Reason = "" }
}

function New-PowerTrayManifestObject {
    param(
        [Parameter(Mandatory = $true)][string]$Version,
        [Parameter(Mandatory = $true)][string]$CanonicalInstallDir,
        [Parameter(Mandatory = $true)][string[]]$OwnedRelativeFiles
    )

    $unique = @($OwnedRelativeFiles |
        ForEach-Object { $_.Replace('/', '\').TrimStart('\') } |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
        Sort-Object -Unique)

    return [ordered]@{
        schemaVersion  = $script:PowerTrayManifestSchemaVersion
        appId          = "PowerTray"
        version        = $Version
        installedAtUtc = (Get-Date).ToUniversalTime().ToString("o")
        installDir     = $CanonicalInstallDir
        files          = $unique
    }
}

function Read-PowerTrayInstallManifest {
    param(
        [Parameter(Mandatory = $true)][string]$ManifestPath
    )

    if (-not (Test-Path -LiteralPath $ManifestPath)) {
        return @{ Status = "Missing"; Manifest = $null; Error = "Install manifest not found." }
    }
    if (Test-PowerTrayPathIsReparsePoint -LiteralPath $ManifestPath) {
        return @{ Status = "Corrupt"; Manifest = $null; Error = "Install manifest is a reparse point and will not be trusted." }
    }

    try {
        $raw = Get-Content -LiteralPath $ManifestPath -Raw -Encoding UTF8 -ErrorAction Stop
        if ([string]::IsNullOrWhiteSpace($raw)) {
            return @{ Status = "Corrupt"; Manifest = $null; Error = "Install manifest is empty." }
        }
        $obj = $raw | ConvertFrom-Json -ErrorAction Stop
        if ($null -eq $obj -or $null -eq $obj.PSObject.Properties["schemaVersion"]) {
            return @{ Status = "Corrupt"; Manifest = $null; Error = "Install manifest missing schemaVersion." }
        }
        if ([int]$obj.schemaVersion -ne $script:PowerTrayManifestSchemaVersion) {
            return @{ Status = "UnsupportedSchema"; Manifest = $null; Error = "Unsupported install manifest schemaVersion: $($obj.schemaVersion)." }
        }
        if ([string]$obj.appId -ne "PowerTray") {
            return @{ Status = "Corrupt"; Manifest = $null; Error = "Install manifest appId mismatch." }
        }
        if ($null -eq $obj.PSObject.Properties["files"] -or $null -eq $obj.files) {
            return @{ Status = "Corrupt"; Manifest = $null; Error = "Install manifest missing files list." }
        }
        return @{ Status = "Valid"; Manifest = $obj; Error = "" }
    } catch {
        return @{ Status = "Corrupt"; Manifest = $null; Error = "Install manifest could not be parsed: $($_.Exception.Message)" }
    }
}

function Get-PowerTrayProcessesForExe {
    param(
        [Parameter(Mandatory = $true)][string]$CanonicalExePath
    )

    $matched = @()
    $all = Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -eq "PowerTray" }
    foreach ($p in $all) {
        $procPath = $null
        try {
            $procPath = $p.MainModule.FileName
        } catch {
            try {
                $cim = Get-CimInstance -ClassName Win32_Process -Filter "ProcessId = $($p.Id)" -ErrorAction SilentlyContinue
                if ($cim) { $procPath = $cim.ExecutablePath }
            } catch {}
        }
        if (-not [string]::IsNullOrWhiteSpace($procPath)) {
            try {
                $canonProc = Get-PowerTrayCanonicalPath -Path $procPath
                if ($canonProc.Equals($CanonicalExePath, [System.StringComparison]::OrdinalIgnoreCase)) {
                    $matched += $p
                }
            } catch {}
        }
    }
    return $matched
}

function Request-PowerTrayGracefulExit {
    param(
        [Parameter(Mandatory = $true)][string]$CanonicalExePath,
        [string]$ExitEventName = "",
        [int]$TimeoutMs = 8000
    )

    if ([string]::IsNullOrWhiteSpace($ExitEventName)) {
        $ExitEventName = "Local\PowerTray.RequestExit.$env:USERNAME"
    }

    $targets = @(Get-PowerTrayProcessesForExe -CanonicalExePath $CanonicalExePath)
    if ($targets.Count -eq 0) {
        return @{ Exited = $true; Message = "No matching Power Tray process running." }
    }

    try {
        $ev = [System.Threading.EventWaitHandle]::OpenExisting($ExitEventName)
        try {
            $null = $ev.Set()
        } finally {
            $ev.Dispose()
        }
    } catch {
        foreach ($p in $targets) {
            try { $null = $p.CloseMainWindow() } catch {}
        }
    }

    $deadline = [DateTime]::UtcNow.AddMilliseconds($TimeoutMs)
    while ([DateTime]::UtcNow -lt $deadline) {
        $remaining = @(Get-PowerTrayProcessesForExe -CanonicalExePath $CanonicalExePath)
        if ($remaining.Count -eq 0) {
            return @{ Exited = $true; Message = "Power Tray exited gracefully." }
        }
        Start-Sleep -Milliseconds 200
    }

    $still = @(Get-PowerTrayProcessesForExe -CanonicalExePath $CanonicalExePath)
    if ($still.Count -eq 0) {
        return @{ Exited = $true; Message = "Power Tray exited gracefully." }
    }

    return @{
        Exited  = $false
        Message = "Power Tray ($CanonicalExePath) did not exit gracefully within $([Math]::Round($TimeoutMs / 1000))s (it may be busy or waiting for fan Auto confirmation). Resolve any pending recovery in the tray and retry — Power Tray will NOT force-kill it."
    }
}

function Invoke-PowerTrayRestoreGate {
    param(
        [Parameter(Mandatory = $true)][string]$CanonicalInstallDir,
        [Parameter(Mandatory = $true)][string]$CliRelativePath,
        [int]$TimeoutMs = 30000
    )

    $check = Test-PowerTrayOwnedEntryPath -CanonicalRoot $CanonicalInstallDir -RelativePath $CliRelativePath
    if (-not $check.Valid) {
        return @{ Succeeded = $false; ExitCode = -1; Output = ""; Error = "Invalid CLI path: $($check.Reason)" }
    }

    $cliFull = $check.FullPath
    if (-not (Test-Path -LiteralPath $cliFull -PathType Leaf)) {
        return @{ Succeeded = $false; ExitCode = -1; Output = ""; Error = "Recovery CLI not found at '$cliFull'. Aborting uninstall to preserve binaries and recovery journal." }
    }

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $cliFull
    $psi.Arguments = "restore"
    $psi.WorkingDirectory = $CanonicalInstallDir
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true

    try {
        $proc = [System.Diagnostics.Process]::Start($psi)
        if ($null -eq $proc) {
            return @{ Succeeded = $false; ExitCode = -1; Output = ""; Error = "Could not start PowerTray.Cli.exe restore." }
        }
        $stdoutTask = $proc.StandardOutput.ReadToEndAsync()
        $stderrTask = $proc.StandardError.ReadToEndAsync()
        if (-not $proc.WaitForExit($TimeoutMs)) {
            return @{ Succeeded = $false; ExitCode = -1; Output = ""; Error = "PowerTray.Cli.exe restore timed out after $([Math]::Round($TimeoutMs / 1000))s." }
        }
        $proc.WaitForExit()
        $exitCode = $proc.ExitCode
        $stdout = $stdoutTask.GetAwaiter().GetResult()
        $stderr = $stderrTask.GetAwaiter().GetResult()
        $combined = ($stdout + "`n" + $stderr).Trim()
        return @{
            Succeeded = ($exitCode -eq 0)
            ExitCode  = $exitCode
            Output    = $combined
            Error     = $(if ($exitCode -eq 0) { "" } else { "PowerTray.Cli.exe restore exited with code $exitCode." })
        }
    } catch {
        return @{ Succeeded = $false; ExitCode = -1; Output = ""; Error = "Failed to execute PowerTray.Cli.exe restore: $($_.Exception.Message)" }
    }
}

function Remove-PowerTrayManifestFiles {
    param(
        [Parameter(Mandatory = $true)][string]$CanonicalInstallDir,
        [Parameter(Mandatory = $true)][string[]]$OwnedRelativeFiles,
        [Parameter(Mandatory = $true)][string]$ManifestPath
    )

    $validated = @()
    $errors = @()
    $removedCount = 0
    $skippedCount = 0
    $candidateDirs = New-Object System.Collections.Generic.HashSet[string]([System.StringComparer]::OrdinalIgnoreCase)

    foreach ($rel in $OwnedRelativeFiles) {
        $check = Test-PowerTrayOwnedEntryPath -CanonicalRoot $CanonicalInstallDir -RelativePath $rel
        if (-not $check.Valid) {
            $errors += "Rejected unsafe manifest entry '$rel': $($check.Reason)"
            continue
        }
        $validated += $check.FullPath
    }

    if ($errors.Count -gt 0) {
        return @{ Succeeded = $false; RemovedCount = 0; SkippedCount = 0; Leftovers = $errors; DirectoryRemoved = $false }
    }

    foreach ($fullPath in $validated) {
        if (-not (Test-Path -LiteralPath $fullPath)) {
            $skippedCount++
            continue
        }
        if (Test-PowerTrayPathIsReparsePoint -LiteralPath $fullPath) {
            $errors += "Preserved reparse point: '$fullPath'"
            continue
        }
        try {
            Remove-Item -LiteralPath $fullPath -Force -ErrorAction Stop
            $removedCount++
            $parent = [System.IO.Path]::GetDirectoryName($fullPath)
            while (-not [string]::IsNullOrEmpty($parent) -and (Test-PowerTraySubPath -BaseCanonical $CanonicalInstallDir -CandidateCanonical $parent)) {
                $null = $candidateDirs.Add($parent)
                if ($parent.Equals($CanonicalInstallDir, [System.StringComparison]::OrdinalIgnoreCase)) { break }
                $parent = [System.IO.Path]::GetDirectoryName($parent)
            }
        } catch {
            $errors += "Could not delete '$fullPath': $($_.Exception.Message)"
        }
    }

    # Remove manifest only when every owned file succeeded.
    if ($errors.Count -eq 0 -and (Test-Path -LiteralPath $ManifestPath -PathType Leaf)) {
        try {
            Remove-Item -LiteralPath $ManifestPath -Force -ErrorAction Stop
            $null = $candidateDirs.Add($CanonicalInstallDir)
        } catch {
            $errors += "Could not remove manifest '$ManifestPath': $($_.Exception.Message)"
        }
    }

    # Remove empty directories strictly bottom-up; never remove non-empty directories.
    $dirRemoved = $false
    $sortedDirs = @($candidateDirs | Sort-Object { $_.Length } -Descending)
    foreach ($d in $sortedDirs) {
        if (-not (Test-Path -LiteralPath $d -PathType Container)) { continue }
        if (Test-PowerTrayPathIsReparsePoint -LiteralPath $d) { continue }
        $children = @(Get-ChildItem -LiteralPath $d -Force -ErrorAction SilentlyContinue)
        if ($children.Count -eq 0) {
            try {
                Remove-Item -LiteralPath $d -Force -ErrorAction Stop
                if ($d.Equals($CanonicalInstallDir, [System.StringComparison]::OrdinalIgnoreCase)) {
                    $dirRemoved = $true
                }
            } catch {
                $errors += "Could not remove empty directory '$d': $($_.Exception.Message)"
            }
        }
    }

    return @{
        Succeeded        = ($errors.Count -eq 0)
        RemovedCount     = $removedCount
        SkippedCount     = $skippedCount
        Leftovers        = $errors
        DirectoryRemoved = $dirRemoved
    }
}

function Format-PowerTrayUninstallString {
    param(
        [Parameter(Mandatory = $true)][string]$UninstallerScriptFullPath,
        [Parameter(Mandatory = $true)][string]$CanonicalInstallDir
    )

    return "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$UninstallerScriptFullPath`" -InstallDir `"$CanonicalInstallDir`""
}
