#!/usr/bin/env bash
# Tune's tripwire for Windows (intent "Repository & Tripwires"; CLAUDE.md Windows rules).
# Fails when windows/src names a forbidden API anywhere, or a module-bound API outside its allowed file.
# Usage: scripts/windows-choke-points.sh [source-dir]   (default: windows/src; paths below are relative to it)
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
SRC="${1:-$ROOT/windows/src}"
[ -d "$SRC" ] || { echo "FAIL: no source folder $SRC"; exit 1; }
INCLUDES=(--include='*.[cC][sS]' --include='*.[xX][aA][mM][lL]')

FORBIDDEN=(
  # Tune never deletes files or directories (journal, history and restore.ps1 are only replaced atomically)
  '\b(File|Directory|FileSystem)\.Delete[A-Za-z]*\b'
  '\.Delete\s*\('
  '\bDeleteFile[A-Za-z]*\b|\bRemoveDirectory[A-Za-z]*\b'
  '\bSHFileOperation[A-Za-z]*\b|\bSHEmptyRecycleBin[A-Za-z]*\b|\bFOFX_RECYCLEONDELETE\b'
  '\bFileDispositionInfo[A-Za-z]*\b|\bFILE_DISPOSITION_[A-Z_]+\b|\bDeleteOnClose\b|\bFILE_FLAG_DELETE_ON_CLOSE\b'
  '\b(FileInfo|DirectoryInfo|FileSystemInfo)\b'
  '\bFile\.Replace\b|\bReplaceFile[A-Za-z]*\b|\bMoveTo\s*\('
  '\b(Delete|Move|Rename|MoveAndReplace|Copy|CopyAndReplace)Async\b|\bStorageDeleteOption\b'
  'Shell\.Application|\bInvokeVerb[A-Za-z]*\b|\bMoveHere\b|\bCopyHere\b|\bShell32\.(Shell|Folder)[A-Za-z]*\b'
  '\bSetFileInformationByHandle\b|\b(Nt|Zw)SetInformationFile\b|\bFileRenameInfo[A-Za-z]*\b'
  # Process killing / forced termination / elevation (Explorer restart is polite 0x05B4 in ExplorerRestarter.cs only)
  '\.Kill\s*\(|\bTerminateProcess\b|\bEndTask\b|\btaskkill\b|\bWM_QUIT\b|\bCreateProcess[A-Za-z]*\b|\bShellExecute[A-Za-z]*\b|\bWinExec\b'
  '"[Rr][Uu][Nn][Aa][Ss]"|\bRm(Shutdown|Restart)\b'
  # HKLM writes are unconditionally forbidden
  'Registry\.LocalMachine\.(CreateSubKey|DeleteSubKey[A-Za-z]*|DeleteValue|SetValue)'
  # Shortcuts & cloud placeholders: never mutated or hydrated
  '\bSLR_UPDATE\b|\.Save\s*\([^,()]*,'
  '\bCf(HydratePlaceholder|DehydratePlaceholder|SetPinState|SetInSyncState|ConvertToPlaceholder|UpdatePlaceholder|RevertPlaceholder)\b'
  '\bNavigateUri\b'
  # Names hidden behind using static or an alias
  '\busing\s+static\s+(System\.IO\.(File|Directory|FileInfo|DirectoryInfo)|System\.Diagnostics\.Process|Microsoft\.Win32\.Registry|Microsoft\.VisualBasic|Windows\.System\.Launcher|Windows\.Storage)\b'
  '\busing\s+[A-Za-z_][A-Za-z0-9_]*\s*=\s*(global::)?(System\.IO\.(File|Directory|FileInfo|DirectoryInfo)|System\.Diagnostics\.Process|Microsoft\.Win32\.Registry|Microsoft\.VisualBasic|Windows\.System\.Launcher|Windows\.Storage)\b'
)

BOUND=(
  'Ambysto.Tune.Core/Registry/Win32RegistryPreferenceStore.cs,Ambysto.Tune.Core/Startup/Win32StartupApprovedStore.cs|\.(SetValue|CreateSubKey|DeleteValue|DeleteSubKey[A-Za-z]*|SetAccessControl)\s*\(|OpenSubKey\([^)]*(writable:\s*true|,\s*true\s*\))|\bRegistry\.SetValue\b|\bReg(Set|Create|Delete|Save|Restore|Replace|Load|Unload|Rename|Copy)[A-Za-z]*\b|\bRegistryKeyPermissionCheck\.ReadWrite'
  'Ambysto.Tune.Core/Journal/AtomicFileWriter.cs|\bMoveFileEx[A-Za-z]*\b|\bFlushFileBuffers\b'
  'Ambysto.Tune.Core/Relaunch/ExplorerRestarter.cs|\bPostMessage[A-Za-z]*\b|\bProcess\.Start\b|\bProcessStartInfo\b|\.StartInfo\b|\bnew\s+Process\s*[({]'
  'Ambysto.Tune.App/SystemLauncher.cs|\bLauncher\b|\bLaunch(Uri|Folder|File)[A-Za-z]*\b'
)

hits=0
report() { echo "$1"; hits=$((hits + $(echo "$1" | wc -l))); }
uncommented() { grep -vE '^[^:]+:[0-9]+:\s*(//|<!--)'; }
for p in "${FORBIDDEN[@]}"; do
  if out=$(grep -rnE "${INCLUDES[@]}" "$p" "$SRC" | uncommented); then report "$out"; fi
done
for rule in "${BOUND[@]}"; do
  places="${rule%%|*}"; p="${rule#*|}"
  if out=$(grep -rnE "${INCLUDES[@]}" "$p" "$SRC" | uncommented | while IFS= read -r line; do
             rel="${line#"$SRC"/}"; file="${rel%%:*}"
             matched=0
             IFS=',' read -ra allowed_list <<< "$places"
             for place in "${allowed_list[@]}"; do
               if [[ "$place" == */ ]]; then
                 [[ "$file" == "$place"* ]] && { matched=1; break; }
               else
                 [[ "$file" == "$place" ]] && { matched=1; break; }
               fi
             done
             [ "$matched" -eq 1 ] && continue
             echo "$line"
           done | grep .); then
    report "$out"
  fi
done
if [ "$hits" -gt 0 ]; then echo "FAIL: $hits forbidden or misplaced use(s) in $SRC"; exit 1; fi
echo "PASS: no forbidden or misplaced use in $SRC"
