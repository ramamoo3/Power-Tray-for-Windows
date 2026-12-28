<#
.SYNOPSIS
    Safely uninstalls Power Tray for Windows using a validated file ownership manifest:
      1. Validates target directory identity and rejects unsafe roots/reparse points.
      2. Requests graceful exit only for processes running from this exact install folder (no force-kill).
      3. Runs PowerTray.Cli.exe restore synchronously BEFORE removing ANY file, registry entry, or user data.
      4. Deletes ONLY manifest-owned files via literal paths and removes empty directories bottom-up.
    Pass -RemoveUserData to delete validated app-owned user data ONLY after recovery succeeds.
#>
[CmdletBinding()]
param(
    [string]$InstallDir = "",
    [switch]$RemoveUserData,
    [switch]$ForceSkipFailedRestore,
    [switch]$NoShortcut,
    [switch]$SkipRegistry,
    [string]$DataDir = "",
    [string]$ExitEventName = ""
)

$ErrorActionPreference = "Stop"

$helperPath = Join-Path $PSScriptRoot "PowerTray.InstallHelpers.ps1"
if (-not (Test-Path -LiteralPath $helperPath -PathType Leaf)) {
    Write-Error "Required helper script missing: '$helperPath'. Refusing to uninstall blindly."
    exit 1
}
. $helperPath

# Default to the installed script's own directory so custom installs never target another copy.
if ([string]::IsNullOrWhiteSpace($InstallDir)) {
    $InstallDir = $PSScriptRoot
}

$targetCheck = Test-PowerTraySafeInstallTarget -InstallDir $InstallDir
if (-not $targetCheck.Valid) {
    Write-Error $targetCheck.Reason
    exit 1
}
$canonicalInstallDir = $targetCheck.CanonicalPath

if ($RemoveUserData) {
    $preDataTarget = if ([string]::IsNullOrWhiteSpace($DataDir)) { Join-Path $env:LOCALAPPDATA "PowerTray" } else { $DataDir }
    $preDataCheck = Test-PowerTrayOwnedDataDir -DataDir $preDataTarget
    if (-not $preDataCheck.Valid) {
        Write-Error "Refusing uninstall with unsafe or unowned -DataDir: $($preDataCheck.Reason)"
        exit 1
    }
}

Write-Host "Power Tray for Windows — Safe Uninstaller" -ForegroundColor Yellow
Write-Host "  Target: $canonicalInstallDir"

if (-not (Test-Path -LiteralPath $canonicalInstallDir -PathType Container)) {
    Write-Host "Install directory does not exist (nothing to remove): $canonicalInstallDir"
    exit 0
}

# Validate install manifest BEFORE stopping anything or deleting files.
$manifestPath = Join-Path $canonicalInstallDir $script:PowerTrayManifestFileName
$mRead = Read-PowerTrayInstallManifest -ManifestPath $manifestPath
if ($mRead.Status -ne "Valid") {
    Write-Error "Refusing unsafe removal ($($mRead.Status)): $($mRead.Error). For a legacy install without a manifest, run '$canonicalInstallDir\PowerTray.Cli.exe restore' first and remove only known Power Tray files manually."
    exit 1
}

try {
    $manifestDirCanon = Get-PowerTrayCanonicalPath -Path ([string]$mRead.Manifest.installDir)
    if (-not $manifestDirCanon.Equals($canonicalInstallDir, [System.StringComparison]::OrdinalIgnoreCase)) {
        Write-Error "Install manifest belongs to '$manifestDirCanon', not '$canonicalInstallDir'. Refusing to uninstall the wrong directory."
        exit 1
    }
} catch {
    Write-Error "Install manifest contains an invalid installDir: $($_.Exception.Message)"
    exit 1
}

# Verify registry InstallLocation matches when cleaning registry entries.
$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PowerTray"
$registryMatches = $false
if (-not $SkipRegistry -and (Test-Path $uninstallKey)) {
    try {
        $regLoc = (Get-ItemProperty -Path $uninstallKey -Name "InstallLocation" -ErrorAction SilentlyContinue).InstallLocation
        if (-not [string]::IsNullOrWhiteSpace($regLoc)) {
            $regCanon = Get-PowerTrayCanonicalPath -Path $regLoc
            $registryMatches = $regCanon.Equals($canonicalInstallDir, [System.StringComparison]::OrdinalIgnoreCase)
        }
    } catch {}
}

$installedExe = Join-Path $canonicalInstallDir "PowerTray.exe"

# Keep the tray and ordinary CLI writers out until file removal is complete.
$removalLease = [System.Threading.Mutex]::new($false, "Local\PowerTray.Removing.$([Environment]::UserName)")
try {
# 1. Request graceful shutdown ONLY for processes running from this exact install directory.
$exitResult = Request-PowerTrayGracefulExit -CanonicalExePath $installedExe -ExitEventName $ExitEventName -TimeoutMs 8000
if (-not $exitResult.Exited) {
    Write-Error $exitResult.Message
    exit 1
}

# 2. Gate removal (including -RemoveUserData) on synchronous PowerTray.Cli.exe restore exit code 0!
Write-Host "Restoring original settings via PowerTray.Cli.exe restore..."
$restore = Invoke-PowerTrayRestoreGate -CanonicalInstallDir $canonicalInstallDir -CliRelativePath "PowerTray.Cli.exe" -TimeoutMs 30000
if (-not [string]::IsNullOrWhiteSpace($restore.Output)) {
    Write-Host $restore.Output
}
if (-not $restore.Succeeded) {
    if (-not $ForceSkipFailedRestore) {
        Write-Error "Uninstall aborted because settings restoration did not complete: $($restore.Error)`nBinaries, registration, recovery journal, and user data were preserved so you can fix the issue and retry.`nIf the hardware is absent and you need to uninstall anyway, re-run with -ForceSkipFailedRestore (warning: persistent firmware settings such as a Battery Care charge limit may remain active until reset)."
        exit 1
    }
    Write-Warning "WARNING: Proceeding with uninstall despite incomplete restore (-ForceSkipFailedRestore): $($restore.Error)"
    Write-Warning "Persistent firmware settings (such as a Razer Battery Care charge limit) may remain active until the device is reconnected and reset."
    if ($RemoveUserData) {
        Write-Warning "Preserving recovery data because the restore did not complete."
        $RemoveUserData = $false
    }
}

# 3. Remove ONLY manifest-owned files and empty directories bottom-up.
$ownedFiles = @($mRead.Manifest.files | ForEach-Object { [string]$_ })
$cleanup = Remove-PowerTrayManifestFiles -CanonicalInstallDir $canonicalInstallDir -OwnedRelativeFiles $ownedFiles -ManifestPath $manifestPath
if (-not $cleanup.Succeeded) {
    Write-Warning "Uninstall incomplete — some files could not be removed:"
    foreach ($left in $cleanup.Leftovers) {
        Write-Warning "  - $left"
    }
    exit 1
}

# 4. Remove matching HKCU Start-with-Windows & Installed Apps entries only.
if (-not $SkipRegistry) {
    $runKeyPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
    try {
        $existingRun = [string](Get-ItemProperty -Path $runKeyPath -Name "PowerTray" -ErrorAction SilentlyContinue).PowerTray
        if (-not [string]::IsNullOrWhiteSpace($existingRun) -and $existingRun.IndexOf($installedExe, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) {
            Remove-ItemProperty -Path $runKeyPath -Name "PowerTray" -ErrorAction SilentlyContinue
            Write-Host "Removed matching Start-with-Windows entry."
        }
    } catch {}

    if ($registryMatches -and (Test-Path $uninstallKey)) {
        Remove-Item -Path $uninstallKey -Force -ErrorAction SilentlyContinue
        Write-Host "Removed matching Windows Installed Apps registration."
    }
}

# 5. Remove Start Menu shortcut only if it targets this exact install directory.
if (-not $NoShortcut) {
    $shortcutPath = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\Power Tray for Windows.lnk"
    if (Test-Path -LiteralPath $shortcutPath -PathType Leaf) {
        try {
            $shell = New-Object -ComObject WScript.Shell
            $sc = $shell.CreateShortcut($shortcutPath)
            if (-not [string]::IsNullOrWhiteSpace($sc.TargetPath) -and (Get-PowerTrayCanonicalPath -Path $sc.TargetPath).Equals($installedExe, [System.StringComparison]::OrdinalIgnoreCase)) {
                Remove-Item -LiteralPath $shortcutPath -Force
                Write-Host "Removed matching Start Menu shortcut."
            }
        } catch {}
    }
}

# 6. Optionally remove ONLY allowlisted app-owned user data ONLY after recovery succeeded (F03).
if ($RemoveUserData) {
    $targetDataDir = if ([string]::IsNullOrWhiteSpace($DataDir)) { Join-Path $env:LOCALAPPDATA "PowerTray" } else { $DataDir }
    $dataCheck = Test-PowerTrayOwnedDataDir -DataDir $targetDataDir
    if (-not $dataCheck.Valid) {
        Write-Error "Skipped user data removal: $($dataCheck.Reason)"
        exit 1
    }
    if ($dataCheck.Exists) {
        $dataCleanup = Remove-PowerTrayOwnedUserData -CanonicalDataDir $dataCheck.CanonicalPath
        if (-not $dataCleanup.Succeeded) {
            Write-Warning "User data removal encountered errors:"
            foreach ($e in $dataCleanup.Errors) { Write-Warning "  - $e" }
            exit 1
        }
        if ($dataCleanup.DirectoryRemoved) {
            Write-Host "Removed owned app data folder: $($dataCheck.CanonicalPath)"
        } else {
            Write-Host "Removed $($dataCleanup.RemovedCount) Power Tray data file(s); preserved $($dataCleanup.PreservedCount) unrelated item(s) in '$($dataCheck.CanonicalPath)'."
        }
    }
} else {
    Write-Host "Kept config & logs in $env:LOCALAPPDATA\PowerTray (pass -RemoveUserData to delete)."
}

if (-not $restore.Succeeded) {
    Write-Warning "Power Tray removed with unresolved settings. Recovery data was retained."
} elseif ($cleanup.DirectoryRemoved) {
    Write-Host "Power Tray for Windows uninstalled cleanly and original settings restored." -ForegroundColor Green
} else {
    Write-Host "Power Tray owned files removed and original settings restored. Unrelated files in '$canonicalInstallDir' were preserved." -ForegroundColor Green
}
} finally {
    $removalLease.Dispose()
}
exit 0
