<#
.SYNOPSIS
Safely archives temporary manual-test database and WebView2 folders into
unique holding folders and restores the original SmartWeighing backups.

.NOTES
- Does NOT use deletion or force-stop commands.
- Best-effort process check only: Windows may still permit Rename-Item when
  external processes hold open handles with FILE_SHARE_DELETE. Close the
  SmartWeighing desktop app normally AND close all external SQLite tools,
  File Explorer windows in target folders, and sync activity before running.
#>

$ErrorActionPreference = 'Stop'

$repoRoot     = if ($PSScriptRoot) { $PSScriptRoot } else { 'C:\Users\LOQ\OneDrive\Desktop\IFC\IFC-' }
$releaseDir   = Join-Path $repoRoot 'SmartWeighing\SmartWeighing.Desktop\bin\Release\net10.0-windows'
$wvDir        = Join-Path $releaseDir 'SmartWeighing.Desktop.exe.WebView2'
$wvBackup     = Join-Path $releaseDir 'SmartWeighing.Desktop.exe.WebView2.backup'

$localRoot    = $env:LOCALAPPDATA
$dbDir        = Join-Path $localRoot 'SmartWeighing'
$dbFile       = Join-Path $dbDir 'weighpos.db'
$dbBackup     = Join-Path $localRoot 'SmartWeighing.backup'
$dbBackupFile = Join-Path $dbBackup 'weighpos.db'

$stamp         = Get-Date -Format 'yyyyMMdd-HHmmss'
$dbHoldingName = "SmartWeighing.test-archive-$stamp"
$wvHoldingName = "SmartWeighing.Desktop.exe.WebView2.test-archive-$stamp"
$dbHoldingPath = Join-Path $localRoot $dbHoldingName
$wvHoldingPath = Join-Path $releaseDir $wvHoldingName

function Get-PathStateLabel([string]$Path) {
  if (Test-Path -LiteralPath $Path) { return 'EXISTS' }
  return 'CLEAR '
}

function Show-RestorePathState {
  Write-Output 'Current folder locations:'
  Write-Output "  [$(Get-PathStateLabel $dbDir)]         Live DB path:         $dbDir"
  Write-Output "  [$(Get-PathStateLabel $dbBackup)]      Original DB backup:   $dbBackup"
  Write-Output "  [$(Get-PathStateLabel $dbHoldingPath)] Test DB holding:      $dbHoldingPath"
  Write-Output "  [$(Get-PathStateLabel $wvDir)]         Live WebView2 path:   $wvDir"
  Write-Output "  [$(Get-PathStateLabel $wvBackup)]      Original WV2 backup:  $wvBackup"
  Write-Output "  [$(Get-PathStateLabel $wvHoldingPath)] Test WV2 holding:     $wvHoldingPath"
}

# -- Preflight 1 (Best-effort only) ----------------------------------------
Write-Output 'NOTE: Process check is best-effort for SmartWeighing processes only.'
Write-Output 'Confirm SmartWeighing.Desktop.exe was closed normally AND all external SQLite viewers/scripts, File Explorer tabs in target folders, and OneDrive/sync activity on weighpos.db or .WebView2 are closed before restoring.'

$running = Get-CimInstance Win32_Process -Filter "Name = 'SmartWeighing.Desktop.exe' OR (Name = 'dotnet.exe' AND CommandLine LIKE '%SmartWeighing.Desktop%') OR (Name = 'msedgewebview2.exe' AND CommandLine LIKE '%SmartWeighing.Desktop.exe%')"
if ($running) {
  $running | Select-Object ProcessId, Name, ExecutablePath, CommandLine | Format-List
  throw 'Stopped in preflight: close SmartWeighing.Desktop.exe normally before restoring.'
}

# -- Preflight 2: Check BOTH original backups, BOTH live folders, and BOTH holding paths
if (-not (Test-Path -LiteralPath $dbBackup -PathType Container) -or -not (Test-Path -LiteralPath $dbBackupFile -PathType Leaf)) {
  throw "Stopped in preflight: Original DB backup missing at '$dbBackupFile'."
}
if (-not (Test-Path -LiteralPath $wvBackup -PathType Container)) {
  throw "Stopped in preflight: Original WebView2 backup missing at '$wvBackup'."
}
if (Test-Path -LiteralPath $dbHoldingPath) {
  throw "Stopped in preflight: Holding folder already exists at '$dbHoldingPath'."
}
if (Test-Path -LiteralPath $wvHoldingPath) {
  throw "Stopped in preflight: Holding folder already exists at '$wvHoldingPath'."
}

$hasLiveDb = Test-Path -LiteralPath $dbDir
$hasLiveWv = Test-Path -LiteralPath $wvDir
if ($hasLiveDb -and -not (Test-Path -LiteralPath $dbDir -PathType Container)) {
  throw "Stopped in preflight: '$dbDir' exists but is not a directory."
}
if ($hasLiveWv -and -not (Test-Path -LiteralPath $wvDir -PathType Container)) {
  throw "Stopped in preflight: '$wvDir' exists but is not a directory."
}

Write-Output 'Restore preflight passed (no matching SmartWeighing processes detected; both original backups verified and holding paths clear).'

$completedMoves = [System.Collections.Generic.List[string]]::new()
$stage = 'init'
$archivedDb = $false
$archivedWv = $false

try {
  # -- Phase A: Archive temporary test folders to holding folders ----------
  if ($hasLiveDb) {
    $stage = 'archive-db'
    if (-not (Test-Path -LiteralPath $dbDir -PathType Container)) {
      throw "Pre-move check failed: live test DB folder missing at '$dbDir'."
    }
    if (Test-Path -LiteralPath $dbHoldingPath) {
      throw "Pre-move check failed: holding destination occupied at '$dbHoldingPath'."
    }
    Rename-Item -LiteralPath $dbDir -NewName $dbHoldingName
    $archivedDb = $true
    $completedMoves.Add("Archived test DB: '$dbDir' -> '$dbHoldingPath'")
  }

  if ($hasLiveWv) {
    $stage = 'archive-wv'
    if (-not (Test-Path -LiteralPath $wvDir -PathType Container)) {
      throw "Pre-move check failed: live test WebView2 folder missing at '$wvDir'."
    }
    if (Test-Path -LiteralPath $wvHoldingPath) {
      throw "Pre-move check failed: holding destination occupied at '$wvHoldingPath'."
    }
    Rename-Item -LiteralPath $wvDir -NewName $wvHoldingName
    $archivedWv = $true
    $completedMoves.Add("Archived test WebView2: '$wvDir' -> '$wvHoldingPath'")
  }

  # -- Phase B gate: Confirm BOTH live paths are clear before restoring ----
  $stage = 'verify-destinations-clear'
  if ((Test-Path -LiteralPath $dbDir) -or (Test-Path -LiteralPath $wvDir)) {
    throw "Stopped before restoring backups: a destination path is still occupied ('$dbDir' or '$wvDir')."
  }

  # -- Phase B: Restore original DB and WebView2 (rechecking before each) --
  $stage = 'restore-db'
  if (-not (Test-Path -LiteralPath $dbBackup -PathType Container) -or -not (Test-Path -LiteralPath $dbBackupFile -PathType Leaf)) {
    throw "Pre-move check failed: original DB backup missing at '$dbBackupFile'."
  }
  if (Test-Path -LiteralPath $dbDir) {
    throw "Pre-move check failed: destination '$dbDir' became occupied."
  }
  Rename-Item -LiteralPath $dbBackup -NewName 'SmartWeighing'
  $completedMoves.Add("Restored original DB: '$dbBackup' -> '$dbDir'")

  $stage = 'restore-wv'
  if (-not (Test-Path -LiteralPath $wvBackup -PathType Container)) {
    throw "Pre-move check failed: original WebView2 backup missing at '$wvBackup'."
  }
  if (Test-Path -LiteralPath $wvDir) {
    throw "Pre-move check failed: destination '$wvDir' became occupied."
  }
  Rename-Item -LiteralPath $wvBackup -NewName 'SmartWeighing.Desktop.exe.WebView2'
  $completedMoves.Add("Restored original WebView2: '$wvBackup' -> '$wvDir'")

  # -- Post-restore verification -------------------------------------------
  $stage = 'verify-restore'
  if (-not (Test-Path -LiteralPath $dbFile -PathType Leaf)) {
    throw "Verification failed: restored DB file missing at '$dbFile'."
  }
  if (-not (Test-Path -LiteralPath $wvDir -PathType Container)) {
    throw "Verification failed: restored WebView2 folder missing at '$wvDir'."
  }
  if ((Test-Path -LiteralPath $dbBackup) -or (Test-Path -LiteralPath $wvBackup)) {
    throw 'Verification failed: an original .backup folder still exists at backup path.'
  }

  Write-Output 'Restore verified successfully:'
  Get-Item -LiteralPath $dbFile | Select-Object FullName, Length, LastWriteTime
  Write-Output "Original WebView2 profile restored: $wvDir"
  if ($archivedDb) { Write-Output "Test DB archived in holding folder:       $dbHoldingPath" }
  if ($archivedWv) { Write-Output "Test WebView2 archived in holding folder: $wvHoldingPath" }
}
catch {
  Write-Warning "Restore stopped at stage '$stage': $($_.Exception.Message)"
  Write-Output 'Logged moves before failure (historical only; live path check below governs recovery):'
  if ($completedMoves.Count -eq 0) {
    Write-Output '  None.'
  } else {
    $completedMoves | ForEach-Object { Write-Output "  $_" }
  }
  Show-RestorePathState

  $dbLiveNow  = Test-Path -LiteralPath $dbDir
  $dbBakNow   = Test-Path -LiteralPath $dbBackup
  $dbBakValid = Test-Path -LiteralPath $dbBackupFile -PathType Leaf
  $dbHoldNow  = Test-Path -LiteralPath $dbHoldingPath
  $wvLiveNow  = Test-Path -LiteralPath $wvDir
  $wvBakNow   = Test-Path -LiteralPath $wvBackup
  $wvHoldNow  = Test-Path -LiteralPath $wvHoldingPath

  Write-Output ''
  Write-Output 'State-checked manual recovery commands (do NOT blindly re-run the full restore script):'
  if ($dbBakValid -and $wvBakNow -and $dbLiveNow -and $wvLiveNow -and -not $dbHoldNow -and -not $wvHoldNow) {
    Write-Output '  [Observed State: Neither test folder archived; both original backups untouched]'
    Write-Output '  - Close external DB/profile tools and retry Restore-Originals.ps1.'
  }
  elseif ($dbBakValid -and $wvBakNow -and $dbHoldNow -and -not $dbLiveNow -and $wvLiveNow -and -not $wvHoldNow) {
    Write-Output '  [Observed State: Only test DB archived; live test WebView2 still present; both original backups untouched]'
    Write-Output '  - Option 1 (finish restore after closing external tools using live WebView2):'
    Write-Output "      if ((Test-Path -LiteralPath '$wvDir') -and -not (Test-Path -LiteralPath '$wvHoldingPath')) { Rename-Item -LiteralPath '$wvDir' -NewName '$wvHoldingName' }"
    Write-Output "      if ((-not (Test-Path -LiteralPath '$dbDir')) -and (Test-Path -LiteralPath '$dbBackupFile')) { Rename-Item -LiteralPath '$dbBackup' -NewName 'SmartWeighing' }"
    Write-Output "      if ((-not (Test-Path -LiteralPath '$wvDir')) -and (Test-Path -LiteralPath '$wvBackup')) { Rename-Item -LiteralPath '$wvBackup' -NewName 'SmartWeighing.Desktop.exe.WebView2' }"
    Write-Output '  - Option 2 (return archived test DB to live path and stay on test state):'
    Write-Output "      if ((Test-Path -LiteralPath '$dbHoldingPath') -and -not (Test-Path -LiteralPath '$dbDir')) { Rename-Item -LiteralPath '$dbHoldingPath' -NewName 'SmartWeighing' }"
  }
  elseif ($dbBakValid -and $wvBakNow -and -not $dbLiveNow -and -not $wvLiveNow) {
    Write-Output '  [Observed State: Both live destinations CLEAR; both original backups ready to restore]'
    Write-Output "      if ((-not (Test-Path -LiteralPath '$dbDir')) -and (Test-Path -LiteralPath '$dbBackupFile')) { Rename-Item -LiteralPath '$dbBackup' -NewName 'SmartWeighing' }"
    Write-Output "      if ((-not (Test-Path -LiteralPath '$wvDir')) -and (Test-Path -LiteralPath '$wvBackup')) { Rename-Item -LiteralPath '$wvBackup' -NewName 'SmartWeighing.Desktop.exe.WebView2' }"
  }
  elseif (-not $dbBakNow -and $dbLiveNow -and $wvBakNow -and -not $wvLiveNow) {
    Write-Output "  [Observed State: Original DB already at '$dbDir'; WebView2 backup still waiting]"
    Write-Output '  - Close any tool holding WebView2 locks, verify destination is CLEAR, then run ONLY:'
    Write-Output "      if ((Test-Path -LiteralPath '$wvBackup') -and -not (Test-Path -LiteralPath '$wvDir')) { Rename-Item -LiteralPath '$wvBackup' -NewName 'SmartWeighing.Desktop.exe.WebView2' }"
    Write-Output "  - Confirm original DB file exists: Test-Path -LiteralPath '$dbFile' -PathType Leaf"
  }
  elseif (-not $dbBakNow -and -not $wvBakNow -and $dbLiveNow -and $wvLiveNow) {
    Write-Output '  [Observed State: Both backups moved to live paths, but post-restore verification failed]'
    Write-Output "  - Verify '$dbFile' exists and inspect '$dbDir' / '$wvDir' manually before launching the app."
  }
  else {
    Write-Output '  [Observed State: Unexpected or mixed folder combination (for example both live and backup exist)]'
    Write-Output '  - Do NOT rename folders automatically. Inspect the printed locations above manually.'
  }
  throw
}
