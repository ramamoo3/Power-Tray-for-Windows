<#
.SYNOPSIS
    Installs Power Tray for Windows into %LOCALAPPDATA%\Programs\PowerTray (or a validated custom folder)
    as a standard user (zero admin), records a versioned file ownership manifest, creates a Start Menu
    shortcut, registers an explicit-path uninstaller in Installed Apps, and optionally launches Power Tray.
#>
[CmdletBinding()]
param(
    [string]$SourceDir = "",
    [string]$InstallDir = "",
    [switch]$NoLaunch,
    [switch]$NoShortcut,
    [switch]$SkipRegistry,
    [string]$ExitEventName = ""
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($SourceDir)) {
    $SourceDir = Join-Path (Split-Path -Parent $PSScriptRoot) "dist\PowerTray"
}
if ([string]::IsNullOrWhiteSpace($InstallDir)) {
    $InstallDir = Join-Path $env:LOCALAPPDATA "Programs\PowerTray"
}

$helperPath = Join-Path $PSScriptRoot "PowerTray.InstallHelpers.ps1"
if (-not (Test-Path -LiteralPath $helperPath -PathType Leaf)) {
    throw "Required helper script missing: '$helperPath'."
}
. $helperPath

$srcCheck = Test-PowerTraySafeInstallTarget -InstallDir $InstallDir -SourceDir $SourceDir
if (-not $srcCheck.Valid) {
    throw $srcCheck.Reason
}
$canonicalInstallDir = $srcCheck.CanonicalPath
$canonicalSourceDir = Get-PowerTrayCanonicalPath -Path $SourceDir

$srcExe = Join-Path $canonicalSourceDir "PowerTray.exe"
$srcCli = Join-Path $canonicalSourceDir "PowerTray.Cli.exe"
if (-not (Test-Path -LiteralPath $srcExe -PathType Leaf) -or -not (Test-Path -LiteralPath $srcCli -PathType Leaf)) {
    throw "Power Tray build not found in '$canonicalSourceDir'. Build the release first or download the installer from GitHub Releases."
}

$uninstallerSrc = Join-Path $PSScriptRoot "Uninstall-PowerTray.ps1"
if (-not (Test-Path -LiteralPath $uninstallerSrc -PathType Leaf)) {
    throw "Required uninstaller script missing: '$uninstallerSrc'."
}

Write-Host "Power Tray for Windows — Standard-User Installer (Zero Admin Required)" -ForegroundColor Green
Write-Host "  Source:  $canonicalSourceDir"
Write-Host "  Target:  $canonicalInstallDir"

$installedExe = Join-Path $canonicalInstallDir "PowerTray.exe"
$installedCli = Join-Path $canonicalInstallDir "PowerTray.Cli.exe"
$manifestPath = Join-Path $canonicalInstallDir $script:PowerTrayManifestFileName

# Request graceful shutdown ONLY for a process executing from this exact install directory.
$exitResult = Request-PowerTrayGracefulExit -CanonicalExePath $installedExe -ExitEventName $ExitEventName -TimeoutMs 8000
if (-not $exitResult.Exited) {
    Write-Error $exitResult.Message
    exit 1
}

# Read any existing manifest to preserve ownership across upgrades and avoid overwriting unrelated collisions.
$existingOwned = New-Object System.Collections.Generic.HashSet[string]([System.StringComparer]::OrdinalIgnoreCase)
if (Test-Path -LiteralPath $manifestPath) {
    $mRead = Read-PowerTrayInstallManifest -ManifestPath $manifestPath
    if ($mRead.Status -ne "Valid") {
        throw "Existing install manifest in '$canonicalInstallDir' is invalid ($($mRead.Status)): $($mRead.Error). Refusing to overwrite."
    }
    foreach ($f in $mRead.Manifest.files) {
        $null = $existingOwned.Add(([string]$f).Replace('/', '\').TrimStart('\'))
    }
}

# Enumerate actual staged payload files (relative paths).
$payloadEntries = @()
$srcFiles = Get-ChildItem -LiteralPath $canonicalSourceDir -Recurse -File -Force
foreach ($sf in $srcFiles) {
    if (($sf.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw "Refusing to copy reparse point from source payload: '$($sf.FullName)'."
    }
    $rel = $sf.FullName.Substring($canonicalSourceDir.Length).TrimStart('\', '/')
    $payloadEntries += @{ Source = $sf.FullName; Relative = $rel }
}
$payloadEntries += @{ Source = $uninstallerSrc; Relative = "Uninstall-PowerTray.ps1" }
$payloadEntries += @{ Source = $helperPath; Relative = "PowerTray.InstallHelpers.ps1" }

# Refuse to silently overwrite pre-existing unrelated files on an initial or shared destination.
if (Test-Path -LiteralPath $canonicalInstallDir -PathType Container) {
    foreach ($entry in $payloadEntries) {
        $check = Test-PowerTrayOwnedEntryPath -CanonicalRoot $canonicalInstallDir -RelativePath $entry.Relative
        if (-not $check.Valid) {
            throw $check.Reason
        }
        if ((Test-Path -LiteralPath $check.FullPath -PathType Leaf) -and -not $existingOwned.Contains($entry.Relative)) {
            if ($existingOwned.Count -gt 0) {
                throw "Refusing to overwrite unrelated file collision at '$($check.FullPath)'."
            }
        }
    }
}

if (-not (Test-Path -LiteralPath $canonicalInstallDir)) {
    $null = [System.IO.Directory]::CreateDirectory($canonicalInstallDir)
}

$ownedNow = New-Object System.Collections.Generic.HashSet[string]([System.StringComparer]::OrdinalIgnoreCase)
foreach ($f in $existingOwned) { $null = $ownedNow.Add($f) }

foreach ($entry in $payloadEntries) {
    $check = Test-PowerTrayOwnedEntryPath -CanonicalRoot $canonicalInstallDir -RelativePath $entry.Relative
    if (-not $check.Valid) {
        throw $check.Reason
    }
    $destParent = [System.IO.Path]::GetDirectoryName($check.FullPath)
    if (-not (Test-Path -LiteralPath $destParent)) {
        $null = [System.IO.Directory]::CreateDirectory($destParent)
    }
    Copy-Item -LiteralPath $entry.Source -Destination $check.FullPath -Force
    $null = $ownedNow.Add($entry.Relative.Replace('/', '\').TrimStart('\'))
}

$versionRaw = ((& $installedCli --version) 2>$null) -replace '^PowerTray\.Cli\s+', ''
if ([string]::IsNullOrWhiteSpace($versionRaw)) { $versionRaw = "1.6.2" }
Write-Host "Installed version: $versionRaw"

# Write manifest atomically after staged copy completes.
$manifestObj = New-PowerTrayManifestObject -Version $versionRaw -CanonicalInstallDir $canonicalInstallDir -OwnedRelativeFiles @($ownedNow)
$manifestTemp = "$manifestPath.$PID.tmp"
$manifestJson = $manifestObj | ConvertTo-Json -Depth 4
[System.IO.File]::WriteAllText($manifestTemp, $manifestJson, (New-Object System.Text.UTF8Encoding($false)))
Move-Item -LiteralPath $manifestTemp -Destination $manifestPath -Force

$uninstallerDst = Join-Path $canonicalInstallDir "Uninstall-PowerTray.ps1"

if (-not $SkipRegistry) {
    $uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PowerTray"
    New-Item -Path $uninstallKey -Force | Out-Null
    $totalBytes = 0L
    foreach ($rel in $ownedNow) {
        $p = Join-Path $canonicalInstallDir $rel
        if (Test-Path -LiteralPath $p -PathType Leaf) {
            $totalBytes += (Get-Item -LiteralPath $p -Force).Length
        }
    }
    $sizeKb = [int][Math]::Ceiling($totalBytes / 1KB)
    $uninstallCmd = Format-PowerTrayUninstallString -UninstallerScriptFullPath $uninstallerDst -CanonicalInstallDir $canonicalInstallDir

    Set-ItemProperty -Path $uninstallKey -Name "DisplayName" -Value "Power Tray for Windows"
    Set-ItemProperty -Path $uninstallKey -Name "DisplayVersion" -Value $versionRaw
    Set-ItemProperty -Path $uninstallKey -Name "Publisher" -Value "Power Tray for Windows Contributors"
    Set-ItemProperty -Path $uninstallKey -Name "DisplayIcon" -Value "$installedExe,0"
    Set-ItemProperty -Path $uninstallKey -Name "InstallLocation" -Value $canonicalInstallDir
    Set-ItemProperty -Path $uninstallKey -Name "URLInfoAbout" -Value "https://github.com/ramamoo3/Power-Tray-for-Windows"
    Set-ItemProperty -Path $uninstallKey -Name "UninstallString" -Value $uninstallCmd
    Set-ItemProperty -Path $uninstallKey -Name "EstimatedSize" -Type DWord -Value $sizeKb
    Set-ItemProperty -Path $uninstallKey -Name "NoModify" -Type DWord -Value 1
    Set-ItemProperty -Path $uninstallKey -Name "NoRepair" -Type DWord -Value 1

    # Update Start-with-Windows Run entry only if it already exists.
    $runKeyPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
    try {
        $existingRun = (Get-ItemProperty -Path $runKeyPath -Name "PowerTray" -ErrorAction SilentlyContinue).PowerTray
        if ($existingRun) {
            Set-ItemProperty -Path $runKeyPath -Name "PowerTray" -Value "`"$installedExe`" --minimized"
            Write-Host "Updated Start-with-Windows Run entry."
        }
    } catch {}
}

if (-not $NoShortcut) {
    $startMenuDir = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"
    if (Test-Path -LiteralPath $startMenuDir) {
        $shortcutPath = Join-Path $startMenuDir "Power Tray for Windows.lnk"
        $shell = New-Object -ComObject WScript.Shell
        $sc = $shell.CreateShortcut($shortcutPath)
        $sc.TargetPath = $installedExe
        $sc.WorkingDirectory = $canonicalInstallDir
        $sc.IconLocation = "$installedExe,0"
        $sc.Description = "Power Tray for Windows - Safe Windows Power Manager & Hardware Analytics"
        $sc.Save()
        Write-Host "Start Menu shortcut created: $shortcutPath"
    }
}

if (-not $NoLaunch) {
    Write-Host "Launching Power Tray for Windows..."
    Start-Process -FilePath $installedExe -WorkingDirectory $canonicalInstallDir
}

Write-Host "Done! Power Tray for Windows v$versionRaw is installed in '$canonicalInstallDir'." -ForegroundColor Green
