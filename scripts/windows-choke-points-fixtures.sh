#!/usr/bin/env bash
# Proves Tune's Windows tripwire:
# 1. A pass tree (every module-bound API inside its allowed module, plus comments) passes.
# 2. Every fail case (one forbidden or misplaced use each) fails on line 6.
# 3. windows/src itself passes.
set -uo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
S="$ROOT/scripts/windows-choke-points.sh"
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

PASS_DIR="$TMP/pass"
mkdir -p \
  "$PASS_DIR/Ambysto.Tune.Core/Registry" \
  "$PASS_DIR/Ambysto.Tune.Core/Startup" \
  "$PASS_DIR/Ambysto.Tune.Core/Journal" \
  "$PASS_DIR/Ambysto.Tune.Core/Relaunch" \
  "$PASS_DIR/Ambysto.Tune.App"

cat > "$PASS_DIR/Ambysto.Tune.Core/Registry/Win32RegistryPreferenceStore.cs" <<'EOF'
// Registry writes allowed here
namespace Ambysto.Tune.Core.Registry;
public sealed class Win32RegistryPreferenceStore {
    // File.Delete("comment only");
    public void Write(Microsoft.Win32.RegistryKey k) {
        using var sub = k.CreateSubKey("Test");
        sub.SetValue("Hidden", 1);
        sub.DeleteValue("Hidden");
    }
}
EOF

cat > "$PASS_DIR/Ambysto.Tune.Core/Startup/Win32StartupApprovedStore.cs" <<'EOF'
namespace Ambysto.Tune.Core.Startup;
public sealed class Win32StartupApprovedStore {
    public void Write(Microsoft.Win32.RegistryKey k) {
        using var sub = k.OpenSubKey("StartupApproved", writable: true);
        sub?.SetValue("OneDrive", new byte[12]);
        sub?.DeleteValue("OneDrive");
    }
}
EOF

cat > "$PASS_DIR/Ambysto.Tune.Core/Journal/AtomicFileWriter.cs" <<'EOF'
namespace Ambysto.Tune.Core.Journal;
internal static class AtomicFileWriter {
    internal static bool Replace() {
        FlushFileBuffers(0);
        return MoveFileExW("a", "b", 3);
    }
    private static void FlushFileBuffers(nint h) {}
    private static bool MoveFileExW(string a, string b, uint f) => true;
}
EOF

cat > "$PASS_DIR/Ambysto.Tune.Core/Relaunch/ExplorerRestarter.cs" <<'EOF'
namespace Ambysto.Tune.Core.Relaunch;
public sealed class ExplorerRestarter {
    internal static void Restart(nint hwnd) {
        PostMessageW(hwnd, 0x05B4, 0, 0);
        _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe"));
    }
    private static bool PostMessageW(nint h, uint m, nint w, nint l) => true;
}
EOF

cat > "$PASS_DIR/Ambysto.Tune.App/SystemLauncher.cs" <<'EOF'
namespace Ambysto.Tune.App;
internal static class SystemLauncher {
    internal static void Open() {
        _ = Windows.System.Launcher.LaunchUriAsync(null!);
    }
}
EOF

bad=0
"$S" "$PASS_DIR" >/dev/null || { echo "WRONG: pass tree failed"; "$S" "$PASS_DIR"; bad=1; }

FAIL_CASES=(
  'file-delete|Ambysto.Tune.Core/Journal/JournalStore.cs|File.Delete("a");'
  'dir-delete|Ambysto.Tune.Core/Journal/JournalStore.cs|Directory.Delete("a", true);'
  'deletefilew|Ambysto.Tune.Core/Journal/AtomicFileWriter.cs|DeleteFileW("a");'
  'fileinfo|Ambysto.Tune.Core/Journal/JournalStore.cs|var f = new FileInfo("a");'
  'dirinfo|Ambysto.Tune.Core/Journal/JournalStore.cs|var d = new DirectoryInfo("a");'
  'process-kill|Ambysto.Tune.Core/Relaunch/ExplorerRestarter.cs|proc.Kill();'
  'terminate-proc|Ambysto.Tune.Core/Relaunch/ExplorerRestarter.cs|TerminateProcess(h, 0);'
  'end-task|Ambysto.Tune.Core/Relaunch/ExplorerRestarter.cs|EndTask(hwnd, false, true);'
  'taskkill|Ambysto.Tune.Core/Relaunch/ExplorerRestarter.cs|var cmd = "taskkill /f /im explorer.exe";'
  'wm-quit|Ambysto.Tune.Core/Relaunch/ExplorerRestarter.cs|var m = WM_QUIT;'
  'runas|Ambysto.Tune.App/SystemLauncher.cs|var v = "runas";'
  'hklm-write|Ambysto.Tune.Core/Registry/Win32RegistryPreferenceStore.cs|Registry.LocalMachine.CreateSubKey("Software\\Test");'
  'cf-hydrate|Ambysto.Tune.Core/Tweaks/TweakEngine.cs|CfHydratePlaceholder(0, 0, 0, 0, 0);'
  'reg-write-misplaced|Ambysto.Tune.Core/Tweaks/TweakEngine.cs|key.SetValue("Hidden", 1);'
  'reg-create-misplaced|Ambysto.Tune.App/Program.cs|key.CreateSubKey("Sub");'
  'movefileex-misplaced|Ambysto.Tune.Core/Journal/JournalStore.cs|MoveFileExW("a", "b", 1);'
  'postmessage-misplaced|Ambysto.Tune.App/Program.cs|PostMessageW(0, 0x05B4, 0, 0);'
  'process-start-misplaced|Ambysto.Tune.App/SystemLauncher.cs|Process.Start("explorer.exe");'
  'launcher-misplaced|Ambysto.Tune.Core/Privacy/PrivacyReviewStore.cs|Launcher.LaunchUriAsync(uri);'
)

n=0
for spec in "${FAIL_CASES[@]}"; do
  n=$((n + 1))
  name="${spec%%|*}"
  rest="${spec#*|}"
  rel="${rest%%|*}"
  code="${rest#*|}"
  case_dir="$TMP/fail/$name"
  mkdir -p "$(dirname "$case_dir/$rel")"
  printf '// line 1\n// line 2\n// line 3\n// line 4\nnamespace Test {\n    %s\n}\n' "$code" > "$case_dir/$rel"
  if out=$("$S" "$case_dir"); then
    echo "WRONG: $name passed"
    bad=1
  elif echo "$out" | grep -E '^/' | grep -vqE ':6:'; then
    echo "WRONG: $name failed on another line"
    echo "$out"
    bad=1
  fi
done

"$S" >/dev/null || { echo "WRONG: windows/src fails"; "$S"; bad=1; }
[ "$bad" = 0 ] && echo "PASS: pass tree passes, $n of $n fail cases fail on line 6, windows/src passes" || { echo "FAIL"; exit 1; }
