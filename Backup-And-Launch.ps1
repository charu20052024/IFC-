<#
.SYNOPSIS
Safely backs up the existing SmartWeighing SQLite database folder and
Release WebView2 profile by renaming them, verifies the backups, and launches
the Release desktop executable against a clean test database.

.NOTES
- Does NOT use deletion or force-stop commands.
- Best-effort process check only: Windows may still permit Rename-Item when
  external processes hold open handles with FILE_SHARE_DELETE. Close all
  external SQLite tools, File Explorer windows in target folders, and sync
  activity on weighpos.db or .WebView2 before running this script.
#>

$ErrorActionPreference = 'Stop'

$repoRoot     = if ($PSScriptRoot) { $PSScriptRoot } else { 'C:\Users\LOQ\OneDrive\Desktop\IFC\IFC-' }
$releaseDir   = Join-Path $repoRoot 'SmartWeighing\SmartWeighing.Desktop\bin\Release\net10.0-windows'
$releaseExe   = Join-Path $releaseDir 'SmartWeighing.Desktop.exe'
$wvDir        = Join-Path $releaseDir 'SmartWeighing.Desktop.exe.WebView2'
$wvBackup     = Join-Path $releaseDir 'SmartWeighing.Desktop.exe.WebView2.backup'

$localRoot    = $env:LOCALAPPDATA
$dbDir        = Join-Path $localRoot 'SmartWeighing'
$dbFile       = Join-Path $dbDir 'weighpos.db'
$dbBackup     = Join-Path $localRoot 'SmartWeighing.backup'
$dbBackupFile = Join-Path $dbBackup 'weighpos.db'

function Get-PathStateLabel([string]$Path) {
  if (Test-Path -LiteralPath $Path) { return 'EXISTS' }
  return 'CLEAR '
}

function Show-BackupPathState {
  Write-Output 'Current folder locations:'
  Write-Output "  [$(Get-PathStateLabel $dbDir)]       Live DB dir:         $dbDir"
  Write-Output "  [$(Get-PathStateLabel $dbBackup)]    Backup DB dir:       $dbBackup"
  Write-Output "  [$(Get-PathStateLabel $wvDir)]       Live WebView2 dir:   $wvDir"
  Write-Output "  [$(Get-PathStateLabel $wvBackup)]    Backup WebView2 dir: $wvBackup"
}

# -- Preflight 1 (Best-effort only) ----------------------------------------
Write-Output 'NOTE: Process check is best-effort for SmartWeighing processes only.'
Write-Output 'Confirm all external SQLite viewers/scripts, File Explorer tabs in target folders, and OneDrive/sync activity on weighpos.db or .WebView2 are closed before continuing.'

$running = Get-CimInstance Win32_Process -Filter "Name = 'SmartWeighing.Desktop.exe' OR (Name = 'dotnet.exe' AND CommandLine LIKE '%SmartWeighing.Desktop%') OR (Name = 'msedgewebview2.exe' AND CommandLine LIKE '%SmartWeighing.Desktop.exe%')"
if ($running) {
  $running | Select-Object ProcessId, Name, ExecutablePath, CommandLine | Format-List
  throw 'Stopped in preflight: close the running SmartWeighing process normally before backing up.'
}

# -- Preflight 2: Check ALL expected source & backup destination paths -----
if (-not (Test-Path -LiteralPath $releaseExe -PathType Leaf)) {
  throw "Stopped in preflight: Release executable missing at '$releaseExe'."
}
if (-not (Test-Path -LiteralPath $dbDir -PathType Container) -or -not (Test-Path -LiteralPath $dbFile -PathType Leaf)) {
  throw "Stopped in preflight: Original database missing at '$dbFile'."
}
if (-not (Test-Path -LiteralPath $wvDir -PathType Container)) {
  throw "Stopped in preflight: Original WebView2 profile missing at '$wvDir'."
}
if (Test-Path -LiteralPath $dbBackup) {
  throw "Stopped in preflight: Backup destination already occupied at '$dbBackup'."
}
if (Test-Path -LiteralPath $wvBackup) {
  throw "Stopped in preflight: Backup destination already occupied at '$wvBackup'."
}

Write-Output 'Preflight passed (no matching SmartWeighing processes detected; sources present and backup destinations clear).'

$completedMoves = [System.Collections.Generic.List[string]]::new()
$stage = 'init'

try {
  # -- Move 1: Recheck source and destination immediately before Rename-Item -
  $stage = 'move-db'
  if (-not (Test-Path -LiteralPath $dbDir -PathType Container) -or -not (Test-Path -LiteralPath $dbFile -PathType Leaf)) {
    throw "Pre-move check failed: source DB missing at '$dbFile'."
  }
  if (Test-Path -LiteralPath $dbBackup) {
    throw "Pre-move check failed: backup destination became occupied at '$dbBackup'."
  }
  Rename-Item -LiteralPath $dbDir -NewName 'SmartWeighing.backup'
  $completedMoves.Add("Moved DB: '$dbDir' -> '$dbBackup'")

  # -- Move 2: Recheck source and destination immediately before Rename-Item -
  $stage = 'move-wv'
  if (-not (Test-Path -LiteralPath $wvDir -PathType Container)) {
    throw "Pre-move check failed: source WebView2 folder missing at '$wvDir'."
  }
  if (Test-Path -LiteralPath $wvBackup) {
    throw "Pre-move check failed: backup destination became occupied at '$wvBackup'."
  }
  Rename-Item -LiteralPath $wvDir -NewName 'SmartWeighing.Desktop.exe.WebView2.backup'
  $completedMoves.Add("Moved WebView2: '$wvDir' -> '$wvBackup'")

  # -- Post-backup verification (guarded inside try/catch; no auto-move) ---
  $stage = 'verify-backup'
  if (-not (Test-Path -LiteralPath $dbBackupFile -PathType Leaf)) {
    throw "Verification failed: expected backup DB file missing at '$dbBackupFile'."
  }
  if (-not (Test-Path -LiteralPath $wvBackup -PathType Container)) {
    throw "Verification failed: expected backup WebView2 folder missing at '$wvBackup'."
  }
  if ((Test-Path -LiteralPath $dbDir) -or (Test-Path -LiteralPath $wvDir)) {
    throw 'Verification failed: one or both live paths remain occupied after backup moves.'
  }

  # -- Release launch (guarded inside try/catch) ---------------------------
  $stage = 'launch-app'
  Start-Process -FilePath $releaseExe
  Write-Output "Start-Process returned without error. Confirm the application opens and creates a fresh test database at '$dbFile' before testing."
}
catch {
  Write-Warning "Backup/launch stopped at stage '$stage': $($_.Exception.Message)"
  Write-Output 'Logged moves before failure (historical only; live path check below governs recovery):'
  if ($completedMoves.Count -eq 0) {
    Write-Output '  None.'
  } else {
    $completedMoves | ForEach-Object { Write-Output "  $_" }
  }
  Show-BackupPathState

  $dbLiveNow  = Test-Path -LiteralPath $dbDir
  $dbBakNow   = Test-Path -LiteralPath $dbBackup
  $dbBakValid = Test-Path -LiteralPath $dbBackupFile -PathType Leaf
  $wvLiveNow  = Test-Path -LiteralPath $wvDir
  $wvBakNow   = Test-Path -LiteralPath $wvBackup

  Write-Output ''
  Write-Output 'State-checked manual recovery commands (no automatic rollback or overwrite occurred):'
  if ($dbLiveNow -and -not $dbBakNow -and $wvLiveNow -and -not $wvBakNow) {
    Write-Output '  [Observed State: Initial state; no folders backed up] Close external DB/profile tools and retry.'
  }
  elseif (-not $dbLiveNow -and $dbBakValid -and $wvLiveNow -and -not $wvBakNow) {
    Write-Output "  [Observed State: DB backed up at '$dbBackup'; live WebView2 still at '$wvDir']"
    Write-Output "  - Option A (return DB backup to live path): verify '$dbDir' is CLEAR, then run:"
    Write-Output "      if ((Test-Path -LiteralPath '$dbBackup') -and -not (Test-Path -LiteralPath '$dbDir')) { Rename-Item -LiteralPath '$dbBackup' -NewName 'SmartWeighing' }"
    Write-Output "  - Option B (finish WebView2 backup after closing open tools): verify '$wvBackup' is CLEAR, then run:"
    Write-Output "      if ((Test-Path -LiteralPath '$wvDir') -and -not (Test-Path -LiteralPath '$wvBackup')) { Rename-Item -LiteralPath '$wvDir' -NewName 'SmartWeighing.Desktop.exe.WebView2.backup' }"
  }
  elseif (-not $dbLiveNow -and $dbBakValid -and -not $wvLiveNow -and $wvBakNow) {
    Write-Output '  [Observed State: Both backups verified intact and live destinations CLEAR; verification or launch failed]'
    Write-Output "  - Launch manually only after inspecting '$dbBackupFile' and '$wvBackup':"
    Write-Output "      Start-Process -FilePath '$releaseExe'"
  }
  else {
    Write-Output '  [Observed State: Unexpected or incomplete folder state (for example empty DB backup or both live and backup present)]'
    Write-Output '  - Do NOT rename folders automatically. Inspect the printed locations above manually.'
  }
  throw
}
