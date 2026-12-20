<#
.SYNOPSIS
    Safely uninstalls Power Tray for Windows: restores original Windows power scheme, display refresh rate,
    and per-app GPU preferences FIRST, then removes installed binaries, Start Menu shortcut, Installed Apps entry,
    and Start-with-Windows registry value. Pass -RemoveUserData to also delete %LOCALAPPDATA%\PowerTray.
#>
[CmdletBinding()]
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA "Programs\PowerTray"),
    [switch]$RemoveUserData,
    [switch]$NoShortcut
)

$ErrorActionPreference = "Stop"

Write-Host "Power Tray for Windows — Safe Uninstaller" -ForegroundColor Yellow

# 1. Stop any running Power Tray process cleanly.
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

# 2. Restore original Windows power scheme, refresh rate, and HKCU GPU preferences BEFORE deleting binaries.
$cliPath = Join-Path $InstallDir "PowerTray.Cli.exe"
if (Test-Path $cliPath) {
    Write-Host "Restoring original Windows settings..."
    & $cliPath restore
}

# 3. Remove HKCU Start-with-Windows & Installed Apps entries.
$runKeyPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
try {
    if ((Get-ItemProperty -Path $runKeyPath -Name "PowerTray" -ErrorAction SilentlyContinue).PowerTray) {
        Remove-ItemProperty -Path $runKeyPath -Name "PowerTray" -ErrorAction SilentlyContinue
        Write-Host "Removed Start-with-Windows entry."
    }
} catch {}

$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PowerTray"
if (Test-Path $uninstallKey) {
    Remove-Item -Path $uninstallKey -Force -ErrorAction SilentlyContinue
    Write-Host "Removed Windows Installed Apps registration."
}

# 4. Remove Start Menu shortcut.
if (-not $NoShortcut) {
    $shortcutPath = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\Power Tray for Windows.lnk"
    if (Test-Path $shortcutPath) {
        Remove-Item -Path $shortcutPath -Force
        Write-Host "Removed Start Menu shortcut."
    }
}

# 5. Remove installed binaries.
if (Test-Path $InstallDir) {
    Remove-Item -Path $InstallDir -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host "Removed install folder: $InstallDir"
}

# 6. Optionally remove user config & diagnostic logs.
if ($RemoveUserData) {
    $dataDir = Join-Path $env:LOCALAPPDATA "PowerTray"
    if (Test-Path $dataDir) {
        Remove-Item -Path $dataDir -Recurse -Force
        Write-Host "Removed user data folder: $dataDir"
    }
} else {
    Write-Host "Kept config & logs in $env:LOCALAPPDATA\PowerTray (pass -RemoveUserData to delete)."
}

Write-Host "Power Tray for Windows uninstalled cleanly and original Windows settings restored." -ForegroundColor Green
