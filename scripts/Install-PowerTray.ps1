<#
.SYNOPSIS
    Installs Power Tray for Windows into %LOCALAPPDATA%\Programs\PowerTray (standard user, zero admin),
    creates a Start Menu shortcut, registers it in Windows Settings -> Apps -> Installed Apps,
    and optionally launches Power Tray.
#>
[CmdletBinding()]
param(
    [string]$SourceDir = (Join-Path (Split-Path -Parent $PSScriptRoot) "dist\PowerTray"),
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA "Programs\PowerTray"),
    [switch]$NoLaunch,
    [switch]$NoShortcut
)

$ErrorActionPreference = "Stop"

$srcExe = Join-Path $SourceDir "PowerTray.exe"
$srcCli = Join-Path $SourceDir "PowerTray.Cli.exe"
if (-not (Test-Path $srcExe) -or -not (Test-Path $srcCli)) {
    throw "Power Tray build not found in '$SourceDir'. Build the release first or download the installer from GitHub Releases."
}

Write-Host "Power Tray for Windows — Standard-User Installer (Zero Admin Required)" -ForegroundColor Green
Write-Host "  Source:  $SourceDir"
Write-Host "  Target:  $InstallDir"

# Stop any running PowerTray instances cleanly before updating binaries.
$running = Get-Process -Name "PowerTray" -ErrorAction SilentlyContinue
if ($running) {
    Write-Host "Stopping running Power Tray instance(s)..."
    foreach ($p in $running) {
        try { $null = $p.CloseMainWindow() } catch {}
    }
    Start-Sleep -Milliseconds 1200
    $stillRunning = Get-Process -Name "PowerTray" -ErrorAction SilentlyContinue
    if ($stillRunning) {
        $stillRunning | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep -Milliseconds 500
    }
}

# Copy binaries + uninstaller into permanent standard-user folder.
if (-not (Test-Path $InstallDir)) {
    New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
}
Copy-Item -Path (Join-Path $SourceDir "*") -Destination $InstallDir -Recurse -Force

$uninstallerSrc = Join-Path $PSScriptRoot "Uninstall-PowerTray.ps1"
$uninstallerDst = Join-Path $InstallDir "Uninstall-PowerTray.ps1"
if (Test-Path $uninstallerSrc) {
    Copy-Item -Path $uninstallerSrc -Destination $uninstallerDst -Force
}

$installedExe = Join-Path $InstallDir "PowerTray.exe"
$installedCli = Join-Path $InstallDir "PowerTray.Cli.exe"
$versionRaw = ((& $installedCli --version) 2>$null) -replace '^PowerTray\.Cli\s+', ''
if ([string]::IsNullOrWhiteSpace($versionRaw)) { $versionRaw = "1.0.0" }
Write-Host "Installed version: $versionRaw"

# Register in HKCU Uninstall so Power Tray appears in Windows Settings -> Apps -> Installed Apps.
$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PowerTray"
New-Item -Path $uninstallKey -Force | Out-Null
$sizeKb = [int][Math]::Ceiling(((Get-ChildItem $InstallDir -Recurse -File | Measure-Object -Property Length -Sum).Sum) / 1KB)
Set-ItemProperty -Path $uninstallKey -Name "DisplayName" -Value "Power Tray for Windows"
Set-ItemProperty -Path $uninstallKey -Name "DisplayVersion" -Value $versionRaw
Set-ItemProperty -Path $uninstallKey -Name "Publisher" -Value "Power Tray for Windows Contributors"
Set-ItemProperty -Path $uninstallKey -Name "DisplayIcon" -Value "$installedExe,0"
Set-ItemProperty -Path $uninstallKey -Name "InstallLocation" -Value $InstallDir
Set-ItemProperty -Path $uninstallKey -Name "URLInfoAbout" -Value "https://github.com/ramamoo3/Power-Tray-for-Windows"
Set-ItemProperty -Path $uninstallKey -Name "UninstallString" -Value "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$uninstallerDst`""
Set-ItemProperty -Path $uninstallKey -Name "EstimatedSize" -Type DWord -Value $sizeKb
Set-ItemProperty -Path $uninstallKey -Name "NoModify" -Type DWord -Value 1
Set-ItemProperty -Path $uninstallKey -Name "NoRepair" -Type DWord -Value 1

# Create Start Menu shortcut with embedded lightning-bolt icon.
if (-not $NoShortcut) {
    $startMenuDir = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"
    if (Test-Path $startMenuDir) {
        $shortcutPath = Join-Path $startMenuDir "Power Tray for Windows.lnk"
        $shell = New-Object -ComObject WScript.Shell
        $sc = $shell.CreateShortcut($shortcutPath)
        $sc.TargetPath = $installedExe
        $sc.WorkingDirectory = $InstallDir
        $sc.IconLocation = "$installedExe,0"
        $sc.Description = "Power Tray for Windows - Safe Windows Power Manager & Hardware Analytics"
        $sc.Save()
        Write-Host "Start Menu shortcut created: $shortcutPath"
    }
}

# If Start-with-Windows is already enabled, keep it pointing at the permanent path.
$runKeyPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
try {
    $existingRun = (Get-ItemProperty -Path $runKeyPath -Name "PowerTray" -ErrorAction SilentlyContinue).PowerTray
    if ($existingRun) {
        Set-ItemProperty -Path $runKeyPath -Name "PowerTray" -Value "`"$installedExe`" --minimized"
        Write-Host "Updated Start-with-Windows Run entry."
    }
} catch {}

if (-not $NoLaunch) {
    Write-Host "Launching Power Tray for Windows..."
    Start-Process -FilePath $installedExe -WorkingDirectory $InstallDir
}

Write-Host "Done! Power Tray for Windows is installed and registered in Start Menu & Installed Apps." -ForegroundColor Green
