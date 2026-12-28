<#
.SYNOPSIS
    Disposable fixture tests for Power Tray's PowerShell installer & uninstaller scripts.
    Runs 100% in isolated temporary directories with -SkipRegistry and -NoShortcut.
    Never touches real Program Files, AppData\Local\PowerTray, registry keys, shortcuts, or live processes.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"
$scriptDir = $PSScriptRoot
$helperPath = Join-Path $scriptDir "PowerTray.InstallHelpers.ps1"
$installScript = Join-Path $scriptDir "Install-PowerTray.ps1"
$uninstallScript = Join-Path $scriptDir "Uninstall-PowerTray.ps1"
. $helperPath

$passed = 0
$failed = 0

function Assert-True {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) { throw "ASSERT FAILED: $Message" }
}

function Run-Test {
    param([string]$Name, [scriptblock]$Body)
    try {
        & $Body
        $script:passed++
        Write-Host "[PASS] $Name" -ForegroundColor Green
    } catch {
        $script:failed++
        Write-Host "[FAIL] $Name" -ForegroundColor Red
        Write-Host "       $($_.Exception.Message)" -ForegroundColor DarkRed
    }
}

function Invoke-UninstallerProcess {
    param([string[]]$Arguments)
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = "powershell.exe"
    $psi.Arguments = ($Arguments -join " ")
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $p = [System.Diagnostics.Process]::Start($psi)
    $null = $p.StandardOutput.ReadToEnd()
    $null = $p.StandardError.ReadToEnd()
    $p.WaitForExit()
    return $p.ExitCode
}

$rootTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("PowerTrayInstallTests_" + [Guid]::NewGuid().ToString("N"))
$null = [System.IO.Directory]::CreateDirectory($rootTmp)

try {
    # Compile a tiny stub .exe used as fake PowerTray.Cli.exe / PowerTray.exe in fixture dirs.
    $stubCliPath = Join-Path $rootTmp "PowerTray.Cli.stub.exe"
    $stubCode = @"
using System;
using System.IO;
public class Program {
    public static int Main(string[] args) {
        if (args.Length > 0 && args[0] == "--version") {
            Console.WriteLine("PowerTray.Cli 1.2.0-test");
            return 0;
        }
        string modeFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cli-exit-code.txt");
        if (File.Exists(modeFile)) {
            int code = 0;
            int.TryParse(File.ReadAllText(modeFile).Trim(), out code);
            Console.WriteLine("stub restore exit " + code);
            return code;
        }
        return 0;
    }
}
"@
    Add-Type -TypeDefinition $stubCode -OutputAssembly $stubCliPath -OutputType ConsoleApplication

    # Build a fake source payload
    $srcDir = Join-Path $rootTmp "payload"
    $srcSub = Join-Path $srcDir "sub"
    $null = [System.IO.Directory]::CreateDirectory($srcSub)
    Copy-Item -LiteralPath $stubCliPath -Destination (Join-Path $srcDir "PowerTray.Cli.exe")
    Copy-Item -LiteralPath $stubCliPath -Destination (Join-Path $srcDir "PowerTray.exe")
    [System.IO.File]::WriteAllText((Join-Path $srcDir "dummy.dll"), "payload-v1")
    [System.IO.File]::WriteAllText((Join-Path $srcSub "nested.txt"), "nested-payload")

    # 1. PowerShell syntax check across all scripts
    Run-Test "All PowerShell scripts parse cleanly with zero syntax errors" {
        foreach ($f in @($helperPath, $installScript, $uninstallScript)) {
            $tokens = $null
            $errs = $null
            $null = [System.Management.Automation.Language.Parser]::ParseFile($f, [ref]$tokens, [ref]$errs)
            Assert-True ($errs.Count -eq 0) "Syntax errors in '$f': $($errs | Out-String)"
        }
    }

    # 2. Path validation rejects dangerous targets
    Run-Test "Test-PowerTraySafeInstallTarget rejects roots, profile/system dirs, overlap & wildcards" {
        Assert-True (-not (Test-PowerTraySafeInstallTarget -InstallDir "C:\").Valid) "Drive root must be rejected."
        Assert-True (-not (Test-PowerTraySafeInstallTarget -InstallDir $env:USERPROFILE).Valid) "USERPROFILE must be rejected."
        Assert-True (-not (Test-PowerTraySafeInstallTarget -InstallDir $env:LOCALAPPDATA).Valid) "LOCALAPPDATA must be rejected."
        Assert-True (-not (Test-PowerTraySafeInstallTarget -InstallDir (Join-Path $env:LOCALAPPDATA "Programs")).Valid) "Programs root must be rejected."
        Assert-True (-not (Test-PowerTraySafeInstallTarget -InstallDir $env:WINDIR).Valid) "WINDIR must be rejected."
        Assert-True (-not (Test-PowerTraySafeInstallTarget -InstallDir (Join-Path $env:WINDIR "Temp\PT")).Valid) "Windows subdir must be rejected."
        Assert-True (-not (Test-PowerTraySafeInstallTarget -InstallDir (Join-Path $srcDir "inside") -SourceDir $srcDir).Valid) "Overlap with source must be rejected."
        Assert-True (-not (Test-PowerTraySafeInstallTarget -InstallDir (Join-Path $rootTmp "bad*dir")).Valid) "Wildcard must be rejected."
        Assert-True (-not (Test-PowerTrayOwnedEntryPath -CanonicalRoot $rootTmp -RelativePath "..\escape.txt").Valid) "Traversal must be rejected."
        Assert-True (-not (Test-PowerTrayOwnedEntryPath -CanonicalRoot $rootTmp -RelativePath "C:\abs.txt").Valid) "Absolute manifest entry must be rejected."
    }

    # 3. UninstallString quotes explicit -InstallDir
    Run-Test "Format-PowerTrayUninstallString quotes script path and explicit -InstallDir" {
        $dir = Join-Path $rootTmp "My App [Café]"
        $uninst = Join-Path $dir "Uninstall-PowerTray.ps1"
        $cmd = Format-PowerTrayUninstallString -UninstallerScriptFullPath $uninst -CanonicalInstallDir $dir
        Assert-True ($cmd.Contains("-File `"$uninst`"")) "Script path must be quoted."
        Assert-True ($cmd.Contains("-InstallDir `"$dir`"")) "Explicit -InstallDir must be quoted."
    }

    # 4. Install + Uninstall in path with spaces, brackets & Unicode; preserve unrelated root/nested sentinels & second copy
    Run-Test "Custom install [spaces, brackets, Unicode] uninstalls owned files while preserving sentinels & sibling copy" {
        $customDir = Join-Path $rootTmp "Power Tray [Café Test]"
        $siblingDir = Join-Path $rootTmp "Sibling Default Copy"
        $null = [System.IO.Directory]::CreateDirectory($siblingDir)
        $siblingSentinel = Join-Path $siblingDir "keep-me.txt"
        [System.IO.File]::WriteAllText($siblingSentinel, "sibling-copy")

        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $installScript `
            -SourceDir $srcDir -InstallDir $customDir -NoLaunch -NoShortcut -SkipRegistry `
            -ExitEventName ("Local\PowerTray.TestExit." + [Guid]::NewGuid().ToString("N")) | Out-Null
        Assert-True ($LASTEXITCODE -eq 0) "Install failed with exit code $LASTEXITCODE."

        $manifestFile = Join-Path $customDir "powertray-install-manifest.json"
        Assert-True (Test-Path -LiteralPath $manifestFile) "Manifest must be created."
        $rootSentinel = Join-Path $customDir "my-unrelated-file.txt"
        $nestedSentinelDir = Join-Path $customDir "sub"
        $nestedSentinel = Join-Path $nestedSentinelDir "user-notes.txt"
        [System.IO.File]::WriteAllText($rootSentinel, "keep-root")
        [System.IO.File]::WriteAllText($nestedSentinel, "keep-nested")

        $dataDir = Join-Path $rootTmp "fake-data-keep"
        $null = [System.IO.Directory]::CreateDirectory($dataDir)
        $dataFile = Join-Path $dataDir "config.json"
        [System.IO.File]::WriteAllText($dataFile, "{}")

        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $customDir "Uninstall-PowerTray.ps1") `
            -InstallDir $customDir -NoShortcut -SkipRegistry -DataDir $dataDir `
            -ExitEventName ("Local\PowerTray.TestExit." + [Guid]::NewGuid().ToString("N")) | Out-Null
        Assert-True ($LASTEXITCODE -eq 0) "Uninstall failed with exit code $LASTEXITCODE."
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $customDir "dummy.dll"))) "Owned dummy.dll must be removed."
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $nestedSentinelDir "nested.txt"))) "Owned nested.txt must be removed."
        Assert-True (-not (Test-Path -LiteralPath $manifestFile)) "Manifest must be removed after clean uninstall."
        Assert-True (Test-Path -LiteralPath $rootSentinel) "Root sentinel MUST survive uninstall."
        Assert-True (Test-Path -LiteralPath $nestedSentinel) "Nested sentinel MUST survive uninstall."
        Assert-True (Test-Path -LiteralPath $siblingSentinel) "Sibling default copy MUST never be touched."
        Assert-True (Test-Path -LiteralPath $dataFile) "User data must survive without -RemoveUserData."

        # Repeat uninstall on empty/missing target is safe (idempotent).
        $missingDir = Join-Path $rootTmp "does-not-exist-yet"
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $uninstallScript `
            -InstallDir $missingDir -NoShortcut -SkipRegistry | Out-Null
        Assert-True ($LASTEXITCODE -eq 0) "Idempotent uninstall on missing dir must return 0."
    }

    # 5. Failed CLI restore (exit 1) keeps binaries, manifest & user data even with -RemoveUserData
    Run-Test "CLI restore exit 1 aborts uninstall & preserves binaries, manifest and -RemoveUserData" {
        $dir = Join-Path $rootTmp "FailRestoreApp"
        $dataDir = Join-Path $rootTmp "FailRestoreData"
        $null = [System.IO.Directory]::CreateDirectory($dataDir)
        $journalFile = Join-Path $dataDir "recovery-journal.json"
        [System.IO.File]::WriteAllText($journalFile, "{pending}")

        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $installScript `
            -SourceDir $srcDir -InstallDir $dir -NoLaunch -NoShortcut -SkipRegistry `
            -ExitEventName ("Local\PowerTray.TestExit." + [Guid]::NewGuid().ToString("N")) | Out-Null
        [System.IO.File]::WriteAllText((Join-Path $dir "cli-exit-code.txt"), "1")

        $code1 = Invoke-UninstallerProcess @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$(Join-Path $dir 'Uninstall-PowerTray.ps1')`"", "-InstallDir", "`"$dir`"", "-RemoveUserData", "-NoShortcut", "-SkipRegistry", "-DataDir", "`"$dataDir`"", "-ExitEventName", ("Local\PowerTray.TestExit." + [Guid]::NewGuid().ToString("N")))
        Assert-True ($code1 -ne 0) "Uninstall MUST exit nonzero when CLI restore returns 1 (got $code1)."
        Assert-True (Test-Path -LiteralPath (Join-Path $dir "PowerTray.Cli.exe")) "CLI MUST stay preserved for retry."
        Assert-True (Test-Path -LiteralPath (Join-Path $dir "powertray-install-manifest.json")) "Manifest MUST stay preserved."
        Assert-True (Test-Path -LiteralPath $journalFile) "Recovery journal in -RemoveUserData MUST stay preserved on failure."

        # Retry after CLI succeeds (exit 0) -> removes owned files AND dataDir!
        [System.IO.File]::WriteAllText((Join-Path $dir "cli-exit-code.txt"), "0")
        $code2 = Invoke-UninstallerProcess @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$(Join-Path $dir 'Uninstall-PowerTray.ps1')`"", "-InstallDir", "`"$dir`"", "-RemoveUserData", "-NoShortcut", "-SkipRegistry", "-DataDir", "`"$dataDir`"", "-ExitEventName", ("Local\PowerTray.TestExit." + [Guid]::NewGuid().ToString("N")))
        Assert-True ($code2 -eq 0) "Retry uninstall should succeed after CLI exit 0 (got $code2)."
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $dir "PowerTray.Cli.exe"))) "CLI should be removed after successful restore."
        Assert-True (-not (Test-Path -LiteralPath $dataDir)) "DataDir should be removed after restore exit 0 + -RemoveUserData."
    }

    # 6. Missing CLI aborts uninstall safely
    Run-Test "Missing CLI aborts uninstall & preserves all files and data" {
        $dir = Join-Path $rootTmp "MissingCliApp"
        $dataDir = Join-Path $rootTmp "MissingCliData"
        $null = [System.IO.Directory]::CreateDirectory($dataDir)
        [System.IO.File]::WriteAllText((Join-Path $dataDir "journal.json"), "{keep}")

        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $installScript `
            -SourceDir $srcDir -InstallDir $dir -NoLaunch -NoShortcut -SkipRegistry `
            -ExitEventName ("Local\PowerTray.TestExit." + [Guid]::NewGuid().ToString("N")) | Out-Null
        Remove-Item -LiteralPath (Join-Path $dir "PowerTray.Cli.exe") -Force

        $code = Invoke-UninstallerProcess @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$(Join-Path $dir 'Uninstall-PowerTray.ps1')`"", "-InstallDir", "`"$dir`"", "-RemoveUserData", "-NoShortcut", "-SkipRegistry", "-DataDir", "`"$dataDir`"", "-ExitEventName", ("Local\PowerTray.TestExit." + [Guid]::NewGuid().ToString("N")))
        Assert-True ($code -ne 0) "Missing CLI MUST exit nonzero (got $code)."
        Assert-True (Test-Path -LiteralPath (Join-Path $dir "dummy.dll")) "Owned files MUST survive missing CLI."
        Assert-True (Test-Path -LiteralPath (Join-Path $dataDir "journal.json")) "DataDir MUST survive missing CLI."
    }

    # 7. Missing & malformed manifest rejected cleanly
    Run-Test "Missing or corrupt manifest aborts uninstall without deleting files" {
        $dir = Join-Path $rootTmp "BadManifestApp"
        $null = [System.IO.Directory]::CreateDirectory($dir)
        $keep = Join-Path $dir "keep.txt"
        [System.IO.File]::WriteAllText($keep, "safe")
        Copy-Item -LiteralPath $uninstallScript -Destination (Join-Path $dir "Uninstall-PowerTray.ps1")
        Copy-Item -LiteralPath $helperPath -Destination (Join-Path $dir "PowerTray.InstallHelpers.ps1")

        $code1 = Invoke-UninstallerProcess @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$(Join-Path $dir 'Uninstall-PowerTray.ps1')`"", "-InstallDir", "`"$dir`"", "-NoShortcut", "-SkipRegistry")
        Assert-True ($code1 -ne 0 -and (Test-Path -LiteralPath $keep)) "Missing manifest must abort cleanly."

        [System.IO.File]::WriteAllText((Join-Path $dir "powertray-install-manifest.json"), "{broken json")
        $code2 = Invoke-UninstallerProcess @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$(Join-Path $dir 'Uninstall-PowerTray.ps1')`"", "-InstallDir", "`"$dir`"", "-NoShortcut", "-SkipRegistry")
        Assert-True ($code2 -ne 0 -and (Test-Path -LiteralPath $keep)) "Corrupt manifest must abort cleanly."
    }

    # 8. Reparse-point escape detection refuses deletion (real junction if permitted, mocked detector otherwise)
    Run-Test "Reparse-point escape inside install dir is refused before deleting target" {
        $outsideDir = Join-Path $rootTmp "OutsideSecret"
        $null = [System.IO.Directory]::CreateDirectory($outsideDir)
        $outsideFile = Join-Path $outsideDir "precious.txt"
        [System.IO.File]::WriteAllText($outsideFile, "do-not-delete")

        $installJuncDir = Join-Path $rootTmp "JunctionTestApp"
        $null = [System.IO.Directory]::CreateDirectory($installJuncDir)
        $linkPath = Join-Path $installJuncDir "escape"
        $usedRealJunction = $false
        try {
            $null = New-Item -ItemType Junction -Path $linkPath -Target $outsideDir -ErrorAction Stop
            $usedRealJunction = $true
        } catch {
            # Fallback inside restricted sandbox: simulate a detected reparse point via helper override.
            $null = [System.IO.Directory]::CreateDirectory($linkPath)
            [System.IO.File]::WriteAllText((Join-Path $linkPath "precious.txt"), "do-not-delete")
        }

        $manifestObj = New-PowerTrayManifestObject -Version "1.2.0" -CanonicalInstallDir $installJuncDir -OwnedRelativeFiles @("escape\precious.txt")
        $mPath = Join-Path $installJuncDir "powertray-install-manifest.json"
        [System.IO.File]::WriteAllText($mPath, ($manifestObj | ConvertTo-Json -Depth 4))

        if ($usedRealJunction) {
            $res = Remove-PowerTrayManifestFiles -CanonicalInstallDir $installJuncDir -OwnedRelativeFiles @("escape\precious.txt") -ManifestPath $mPath
            Assert-True (-not $res.Succeeded) "Real junction escape must be rejected."
            Assert-True (Test-Path -LiteralPath $outsideFile) "Outside target file MUST NOT be deleted."
        } else {
            $origFn = ${function:Test-PowerTrayPathIsReparsePoint}
            try {
                function Test-PowerTrayPathIsReparsePoint { param([string]$LiteralPath) return ($LiteralPath.EndsWith("\escape")) }
                $res = Remove-PowerTrayManifestFiles -CanonicalInstallDir $installJuncDir -OwnedRelativeFiles @("escape\precious.txt") -ManifestPath $mPath
                Assert-True (-not $res.Succeeded) "Simulated reparse-point escape must be rejected."
                Assert-True (Test-Path -LiteralPath (Join-Path $linkPath "precious.txt")) "Target behind reparse point MUST NOT be deleted."
            } finally {
                Set-Item -Path Function:\Test-PowerTrayPathIsReparsePoint -Value $origFn
            }
            Write-Host "       (Note: OS sandbox denied real NTFS junction; verified via reparse-point predicate hook.)" -ForegroundColor DarkGray
        }
    }

    # 9. Verify Inno Setup script removes blanket filesandordirs & blind UninstallRun and adds InitializeUninstall gate
    Run-Test "Inno Setup script gates uninstall on restore exit code and removes filesandordirs rule" {
        $iss = Get-Content -LiteralPath (Join-Path (Split-Path -Parent $scriptDir) "installer\PowerTray.iss") -Raw
        Assert-True ($iss -notmatch '(?m)^\[UninstallDelete\]') "Inno must NOT use [UninstallDelete] filesandordirs."
        Assert-True ($iss -notmatch '(?m)^\[UninstallRun\]') "Inno must NOT have duplicate blind [UninstallRun]."
        Assert-True ($iss.Contains("function InitializeUninstall(): Boolean;")) "Inno must define InitializeUninstall() gate."
        Assert-True ($iss.Contains("ResultCode <> 0")) "Inno must check restore exit code."
        Assert-True ($iss -notmatch 'CloseApplications=force') "Inno must not force-close running app."
    }

    # 10. Explicit -ForceSkipFailedRestore escape hatch works for deferred/failed restore and missing CLI
    Run-Test "ForceSkipFailedRestore allows uninstall on restore exit 1 and missing CLI while preserving sentinels & data" {
        $dir = Join-Path $rootTmp "ForceFailApp"
        $dataDir = Join-Path $rootTmp "ForceFailData"
        $null = [System.IO.Directory]::CreateDirectory($dataDir)
        $journalFile = Join-Path $dataDir "recovery-journal.json"
        [System.IO.File]::WriteAllText($journalFile, "{deferred}")

        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $installScript `
            -SourceDir $srcDir -InstallDir $dir -NoLaunch -NoShortcut -SkipRegistry `
            -ExitEventName ("Local\PowerTray.TestExit." + [Guid]::NewGuid().ToString("N")) | Out-Null
        [System.IO.File]::WriteAllText((Join-Path $dir "cli-exit-code.txt"), "1")
        $sentinel = Join-Path $dir "user-keep.txt"
        [System.IO.File]::WriteAllText($sentinel, "keep")

        $code1 = Invoke-UninstallerProcess @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$(Join-Path $dir 'Uninstall-PowerTray.ps1')`"", "-InstallDir", "`"$dir`"", "-ForceSkipFailedRestore", "-RemoveUserData", "-NoShortcut", "-SkipRegistry", "-DataDir", "`"$dataDir`"", "-ExitEventName", ("Local\PowerTray.TestExit." + [Guid]::NewGuid().ToString("N")))
        Assert-True ($code1 -eq 0) "ForceSkipFailedRestore should allow uninstall on CLI exit 1 (got $code1)."
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $dir "dummy.dll"))) "Owned dummy.dll should be removed."
        Assert-True (Test-Path -LiteralPath $sentinel) "Unrelated sentinel must survive forced uninstall."
        Assert-True (Test-Path -LiteralPath $journalFile) "Failed restore must preserve the journal even with -RemoveUserData."

        # Also test missing CLI with -ForceSkipFailedRestore
        $dir2 = Join-Path $rootTmp "ForceMissingCliApp"
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $installScript `
            -SourceDir $srcDir -InstallDir $dir2 -NoLaunch -NoShortcut -SkipRegistry `
            -ExitEventName ("Local\PowerTray.TestExit." + [Guid]::NewGuid().ToString("N")) | Out-Null
        Remove-Item -LiteralPath (Join-Path $dir2 "PowerTray.Cli.exe") -Force
        $code2 = Invoke-UninstallerProcess @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$(Join-Path $dir2 'Uninstall-PowerTray.ps1')`"", "-InstallDir", "`"$dir2`"", "-ForceSkipFailedRestore", "-NoShortcut", "-SkipRegistry", "-ExitEventName", ("Local\PowerTray.TestExit." + [Guid]::NewGuid().ToString("N")))
        Assert-True ($code2 -eq 0) "ForceSkipFailedRestore should allow uninstall when CLI is missing (got $code2)."
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $dir2 "dummy.dll"))) "Owned files should be removed when CLI missing + forced."
    }

    # 11. Verify Inno Setup timeout, tray-stop coordination, AppMutex and abandon-and-warn escape hatch
    Run-Test "Inno Setup script uses restore timeout and interactive/silent force override" {
        $iss = Get-Content -LiteralPath (Join-Path (Split-Path -Parent $scriptDir) "installer\PowerTray.iss") -Raw
        Assert-True ($iss.Contains("AppMutex=Local\PowerTray.SingleInstance.{username}")) "Inno must declare AppMutex to coordinate with running tray."
        Assert-True ($iss.Contains("restore --stop-tray --timeout-seconds 25")) "Inno must pass --stop-tray --timeout-seconds 25 to CLI restore."
        Assert-True ($iss.Contains("MB_YESNO or MB_DEFBUTTON2")) "Inno must default interactive abandon prompt to No."
        Assert-True ($iss.Contains("/FORCEUNINSTALL")) "Inno must support /FORCEUNINSTALL for silent overrides."
    }

    # 12. Audit Wave 1 / F02 (Probe 25): First install refuses pre-existing unowned file & dir collisions without writing a byte
    Run-Test "F02 (Probe 25): First install refuses pre-existing file/directory collisions and leaves them byte-identical" {
        $collisionDir = Join-Path $rootTmp "FirstInstallCollision"
        $null = [System.IO.Directory]::CreateDirectory($collisionDir)
        $personalDummy = Join-Path $collisionDir "dummy.dll"
        [System.IO.File]::WriteAllText($personalDummy, "USER_PERSONAL_FILE_DO_NOT_OVERWRITE")

        $rc = Invoke-UninstallerProcess @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$installScript`"", "-SourceDir", "`"$srcDir`"", "-InstallDir", "`"$collisionDir`"", "-NoLaunch", "-NoShortcut", "-SkipRegistry")
        Assert-True ($rc -ne 0) "First install into folder with colliding file MUST fail (got exit $rc)."
        Assert-True ([System.IO.File]::ReadAllText($personalDummy) -eq "USER_PERSONAL_FILE_DO_NOT_OVERWRITE") "Pre-existing colliding file MUST remain byte-identical."
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $collisionDir "powertray-install-manifest.json"))) "Failed collision install MUST NOT write a manifest."
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $collisionDir "PowerTray.exe"))) "Failed collision install MUST NOT copy partial payload."

        # Also test file blocking required subdirectory ("sub" exists as a leaf file when payload needs "sub\nested.txt").
        $fileBlockDir = Join-Path $rootTmp "FileBlocksSubdir"
        $null = [System.IO.Directory]::CreateDirectory($fileBlockDir)
        $blockingFile = Join-Path $fileBlockDir "sub"
        [System.IO.File]::WriteAllText($blockingFile, "USER_FILE_NAMED_SUB")
        $rc2 = Invoke-UninstallerProcess @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$installScript`"", "-SourceDir", "`"$srcDir`"", "-InstallDir", "`"$fileBlockDir`"", "-NoLaunch", "-NoShortcut", "-SkipRegistry")
        Assert-True ($rc2 -ne 0) "First install with file blocking payload subdirectory MUST fail (got exit $rc2)."
        Assert-True ([System.IO.File]::ReadAllText($blockingFile) -eq "USER_FILE_NAMED_SUB") "Blocking file must stay untouched."
    }

    # 13. Audit Wave 1 / F03 (Probe 26): -RemoveUserData refuses unowned directories and deletes ONLY allowlisted app files
    Run-Test "F03 (Probe 26): -RemoveUserData rejects unowned -DataDir and preserves unrelated files inside owned data dirs" {
        $unrelatedDir = Join-Path $rootTmp "UnrelatedUserFolder"
        $null = [System.IO.Directory]::CreateDirectory($unrelatedDir)
        $unrelatedFile = Join-Path $unrelatedDir "example.txt"
        [System.IO.File]::WriteAllText($unrelatedFile, "DO_NOT_DELETE_USER_DATA")

        $checkUnrelated = Test-PowerTrayOwnedDataDir -DataDir $unrelatedDir
        Assert-True (-not $checkUnrelated.Valid) "Test-PowerTrayOwnedDataDir MUST reject an unrelated directory without Power Tray markers."

        $appDir = Join-Path $rootTmp "F03OwnedApp"
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $installScript `
            -SourceDir $srcDir -InstallDir $appDir -NoLaunch -NoShortcut -SkipRegistry `
            -ExitEventName ("Local\PowerTray.TestExit." + [Guid]::NewGuid().ToString("N")) | Out-Null
        Assert-True ($LASTEXITCODE -eq 0) "Setup install for F03 failed."

        # Attempting uninstall with unowned -DataDir MUST fail pre-flight and preserve BOTH example.txt and installed binaries.
        $rcBad = Invoke-UninstallerProcess @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$(Join-Path $appDir 'Uninstall-PowerTray.ps1')`"", "-InstallDir", "`"$appDir`"", "-RemoveUserData", "-NoShortcut", "-SkipRegistry", "-DataDir", "`"$unrelatedDir`"", "-ExitEventName", ("Local\PowerTray.TestExit." + [Guid]::NewGuid().ToString("N")))
        Assert-True ($rcBad -ne 0) "Uninstall with unowned -DataDir MUST exit nonzero (got $rcBad)."
        Assert-True ([System.IO.File]::ReadAllText($unrelatedFile) -eq "DO_NOT_DELETE_USER_DATA") "Unrelated user file MUST survive rejected -RemoveUserData."
        Assert-True (Test-Path -LiteralPath (Join-Path $appDir "PowerTray.exe")) "Pre-flight rejection must leave install intact."

        # Now test an owned data dir that ALSO contains unrelated personal files -> ONLY allowlisted Power Tray files are deleted!
        $mixedData = Join-Path $rootTmp "F03MixedData"
        $mixedLogs = Join-Path $mixedData "logs"
        $null = [System.IO.Directory]::CreateDirectory($mixedLogs)
        [System.IO.File]::WriteAllText((Join-Path $mixedData "config.json"), "{}")
        [System.IO.File]::WriteAllText((Join-Path $mixedData "config.json.1234.tmp"), "{}")
        [System.IO.File]::WriteAllText((Join-Path $mixedLogs "powertray.log"), "log")
        $keepNote = Join-Path $mixedData "keep-notes.txt"
        $keepOtherLog = Join-Path $mixedLogs "my-other.log"
        [System.IO.File]::WriteAllText($keepNote, "PERSONAL_NOTES")
        [System.IO.File]::WriteAllText($keepOtherLog, "OTHER_APP_LOG")

        $rcGood = Invoke-UninstallerProcess @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$(Join-Path $appDir 'Uninstall-PowerTray.ps1')`"", "-InstallDir", "`"$appDir`"", "-RemoveUserData", "-NoShortcut", "-SkipRegistry", "-DataDir", "`"$mixedData`"", "-ExitEventName", ("Local\PowerTray.TestExit." + [Guid]::NewGuid().ToString("N")))
        Assert-True ($rcGood -eq 0) "Uninstall with valid mixed data dir should succeed (got $rcGood)."
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $mixedData "config.json"))) "Owned config.json must be removed."
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $mixedData "config.json.1234.tmp"))) "Owned atomic tmp must be removed."
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $mixedLogs "powertray.log"))) "Owned powertray.log must be removed."
        Assert-True ([System.IO.File]::ReadAllText($keepNote) -eq "PERSONAL_NOTES") "Unrelated keep-notes.txt inside data dir MUST survive."
        Assert-True ([System.IO.File]::ReadAllText($keepOtherLog) -eq "OTHER_APP_LOG") "Unrelated logs\my-other.log inside data dir MUST survive."
    }

    # 14. Audit Wave 4 / F41: Locked payload during uninstall preserves CLI, helpers, uninstaller & manifest so normal retry works
    Run-Test "F41: Locked payload during uninstall preserves recovery CLI/helpers/manifest and succeeds on normal retry" {
        $lockDir = Join-Path $rootTmp "F41LockedUninstall"
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $installScript `
            -SourceDir $srcDir -InstallDir $lockDir -NoLaunch -NoShortcut -SkipRegistry `
            -ExitEventName ("Local\PowerTray.TestExit." + [Guid]::NewGuid().ToString("N")) | Out-Null
        Assert-True ($LASTEXITCODE -eq 0) "Setup install for F41 failed."

        $sentinel = Join-Path $lockDir "user-keep.txt"
        [System.IO.File]::WriteAllText($sentinel, "KEEP_ME_F41")

        # Hold an exclusive file lock on a Phase 1 payload file (PowerTray.exe) during uninstall.
        $lockedPath = Join-Path $lockDir "PowerTray.exe"
        $lockStream = [System.IO.File]::Open($lockedPath, [System.IO.FileMode]::Open, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
        try {
            $rcLocked = Invoke-UninstallerProcess @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$(Join-Path $lockDir 'Uninstall-PowerTray.ps1')`"", "-InstallDir", "`"$lockDir`"", "-NoShortcut", "-SkipRegistry", "-ExitEventName", ("Local\PowerTray.TestExit." + [Guid]::NewGuid().ToString("N")))
            Assert-True ($rcLocked -ne 0) "Uninstall with locked PowerTray.exe MUST exit non-zero (got $rcLocked)."
            Assert-True (Test-Path -LiteralPath (Join-Path $lockDir "PowerTray.Cli.exe")) "Recovery CLI MUST survive failed Phase 1 uninstall."
            Assert-True (Test-Path -LiteralPath (Join-Path $lockDir "Uninstall-PowerTray.ps1")) "Uninstaller script MUST survive failed Phase 1 uninstall."
            Assert-True (Test-Path -LiteralPath (Join-Path $lockDir "PowerTray.InstallHelpers.ps1")) "Helper library MUST survive failed Phase 1 uninstall."
            Assert-True (Test-Path -LiteralPath (Join-Path $lockDir "powertray-install-manifest.json")) "Ownership manifest MUST survive failed Phase 1 uninstall."
            Assert-True ([System.IO.File]::ReadAllText($sentinel) -eq "KEEP_ME_F41") "Unrelated sibling file MUST survive."
        } finally {
            $lockStream.Dispose()
        }

        # Release the lock and retry normally (NO -ForceSkipFailedRestore required!).
        $rcRetry = Invoke-UninstallerProcess @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$(Join-Path $lockDir 'Uninstall-PowerTray.ps1')`"", "-InstallDir", "`"$lockDir`"", "-NoShortcut", "-SkipRegistry", "-ExitEventName", ("Local\PowerTray.TestExit." + [Guid]::NewGuid().ToString("N")))
        Assert-True ($rcRetry -eq 0) "Normal retry after unlocking payload MUST succeed (got $rcRetry)."
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $lockDir "PowerTray.exe"))) "PowerTray.exe must be removed on retry."
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $lockDir "PowerTray.Cli.exe"))) "PowerTray.Cli.exe must be removed on clean retry."
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $lockDir "powertray-install-manifest.json"))) "Manifest must be removed on clean retry."
        Assert-True ([System.IO.File]::ReadAllText($sentinel) -eq "KEEP_ME_F41") "Unrelated sibling file MUST still survive clean retry."
    }
}
finally {
    try {
        $junc = Join-Path $rootTmp "JunctionTestApp\escape"
        if (Test-Path -LiteralPath $junc) {
            [System.IO.Directory]::Delete($junc, $false)
        }
    } catch {}
    if (Test-Path -LiteralPath $rootTmp) {
        Remove-Item -LiteralPath $rootTmp -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "----------------------------------------------------------------"
Write-Host "INSTALLER FIXTURE TESTS: $passed passed, $failed failed"
if ($failed -ne 0) { exit 1 }
exit 0
