# 02 — Journal, restore and history

The journal is what makes "always reversible" true. Every change Tune makes has an entry with the original value, written **before** the system is touched. Nothing in this file depends on Free or Pro (06).

## Entry format

One journal file holds all live entries. Version 1:

```json
{
  "format": 1,
  "entries": [
    {
      "id": "6f1c2a3e-8d41-4b52-9a77-0c5e1d2f9b10",
      "tweakID": "dock.magnify",
      "kind": "preference",
      "direction": "on",
      "choiceID": null,
      "failure": null,
      "status": "applied",
      "appliedAt": "2026-10-11T09:14:03Z",
      "restoredAt": null,
      "macOSVersion": "26.6.2",
      "writes": [
        {
          "domain": "com.apple.dock",
          "key": "magnification",
          "original": { "absent": true },
          "written": { "type": "bool", "value": true }
        },
        {
          "domain": "com.apple.dock",
          "key": "largesize",
          "original": { "type": "int", "value": 64 },
          "written": { "type": "int", "value": 80 }
        }
      ]
    },
    {
      "id": "b2d4e6f8-1a3c-4e5f-8071-92a3b4c5d6e7",
      "tweakID": "agent:com.example.helper",
      "kind": "launchAgent",
      "direction": "on",
      "status": "applied",
      "appliedAt": "2026-10-11T09:20:41Z",
      "restoredAt": null,
      "macOSVersion": "26.6.2",
      "writes": [],
      "agent": {
        "label": "com.example.helper",
        "plistPath": "/Users/ann/Library/LaunchAgents/com.example.helper.plist",
        "wasLoaded": true,
        "override": "absent"
      }
    }
  ]
}
```

| Field | Meaning |
|---|---|
| `id` | unique per entry (one apply = one entry; a preset of five tweaks makes five entries) |
| `tweakID` | the catalog id (01), or `agent:<label>` for a launch agent |
| `kind` | `preference` or `launchAgent` |
| `direction` | `on` (the entry wrote the tweak's values; every agent entry is `on`) or `resetToDefault` (the entry removed keys that were set before Tune, after capturing them; 01, rule 3) |
| `choiceID` | optional: for a choice tweak, the id of the choice that was written |
| `failure` | optional: the refusal or error text recorded when the status is `failed` |
| `status` | `capturing`, `applied`, `failed`, `restored` |
| `appliedAt`, `restoredAt` | UTC ISO 8601; `restoredAt` is null until restored |
| `macOSVersion` | the OS version at apply time |
| `writes[]` | one item per key: `domain`, `key`, `original`, `written`. Empty for an agent entry |
| `original`, `written` | each is `{"absent": true}` or `{"type": "bool\|int\|double\|string\|stringArray", "value": …}`. `{"absent": true}` means the key did not exist (as original) or was removed (as written); it is never confused with `false`, `0` or `""` |
| `agent` | only for `launchAgent`: the state captured **before** the toggle: `label`, `plistPath` (resolved path), `wasLoaded` (was it running), `override` (`absent`, `enabled`, `disabled`: the three-state launchd setting, 03). `writes` is empty. An agent entry exists for a change in either direction: after turning an agent off it is unloaded and `disabled`; after turning on one that was disabled before Tune it is `enabled` and loaded (03) |

Integers and doubles are kept as distinct types; a double is written with a decimal point so it never reads back as an int. The `format` number rises when a field changes; a journal with a newer `format` than the app knows is refused with a message ("written by a newer Tune; update Tune before changing anything"): nothing is read as entries, nothing is changed, and the file is never rewritten.

## Write-ahead, flush, atomic replace

1. Build the new journal contents in memory (the entry with status `capturing` and every original).
2. Write them to a temporary file in the **same folder**, flush the file to disk (fsync / flush file buffers), then replace the real file in one atomic step (rename over the old one). A reader sees the old journal or the new one, never a half-written one.
3. Only then touch the system (01, rule 4). After the read-back, repeat steps 1 and 2 with status `applied`.
4. The journal, the history and the restore script are only ever written by atomic replace. Tune deletes none of them.

Location: `~/Library/Application Support/Ambysto Tune/journal.json`. A debug build can redirect it for tests; a release build ignores any redirect.

## Crash recovery

At every launch, before the window offers any tweak:

- Every entry in `capturing` means Tune stopped between capture and a verified write. A sheet lists them ("Tune was interrupted while changing …"). Its default button, **Restore**, restores them from the originals in the entry; **Not now** leaves them as they are and the sheet comes back at the next launch. The entry may have written none, some or all of its keys: restore writes every original back, which is correct in all three cases.
- Every entry in `applied` is drift-checked (below).
- `failed` entries are shown in the journal view with the refusal that was recorded; `restored` entries only live in history.

## Restore and Restore all

Restore of one entry: read the exact-scope value; if it differs from `written`, it is **drift** and the user is asked; otherwise write `original` (remove the key when absent), flush, read back, set `restored` (01, rule 5).

**Restore all:**

1. Take every entry whose status is `applied` or `capturing`, **newest first** (reverse order of `appliedAt`).
2. Read each key; collect every entry that drifted. Show **one sheet** listing all of them, each with its current value, Tune's value and the original, and a choice per entry: tick the ones to restore anyway; the others are left as they are, and everything that did not drift is restored.
3. Restore the rest, verifying each. An entry that fails verification is reported and does not stop the others.
4. Collect the relaunch classes of everything restored and ask **once** ("Relaunch Finder and the Dock now?").

## The drift sheet

The one sheet has two modes.

- **Single:** opened by a switch, a picker, a folder choice or one Journal row whose key drifted. It shows that one entry; "Restore the original" overwrites what is there now with the original Tune saved, and **Cancel does nothing**: nothing is written or journaled.
- **All:** opened by **Restore all**. It lists every drifted entry, each with a tick; "Restore everything, the ticked ones too" restores every entry that did not drift plus the ticked ones, and "Leave them all" restores only what did not drift.

## Drift

At every launch, and when the journal view opens, re-read every journaled key (the exact scope). If any key differs from `written`, the tweak shows "changed outside Tune" (01, rule 3). Tune never overwrites it silently; a restore asks first. Drift detection is a safety feature and is Free. It runs only while Tune is open: there is no background monitor.

## The restore script

`~/Library/Application Support/Ambysto Tune/restore.sh` restores everything Tune changed without Tune being installed. The engine **rewrites it after every apply and restore** (atomic replace), newest entry first, from the entries that are still active (`applied` or `capturing`). Run it with `sh restore.sh`.

```sh
#!/bin/sh
# Ambysto Tune restore script, written 2026-10-11T09:20:41Z.
# Run it in Terminal (sh restore.sh) to put back every setting Tune changed, newest change first.
# A preference is restored only if it still holds the value Tune wrote; arrays and keys Tune removed are restored unconditionally.
set -u
restore() { domain="$1"; key="$2"; expect="$3"; shift 3
  current="$(defaults read "$domain" "$key" 2>/dev/null)"
  if [ "$current" = "$expect" ]; then "$@"; else echo "skip $domain $key (now: ${current:-absent})"; fi; }

# agent:com.example.helper (applied 2026-10-11T09:20:41Z)
launchctl enable "gui/$(id -u)/"'com.example.helper'
launchctl bootstrap "gui/$(id -u)" '/Users/ann/Library/LaunchAgents/com.example.helper.plist' 2>/dev/null || true
# finder.path_bar (applied 2026-10-11T09:14:03Z)
restore 'com.apple.finder' 'ShowPathbar' '1' defaults delete 'com.apple.finder' 'ShowPathbar'
# shot.folder (applied 2026-10-11T09:15:30Z)
restore 'com.apple.screencapture' 'location' '/Users/ann/Shots' defaults write 'com.apple.screencapture' 'location' -string '/Users/ann/Desktop'

echo 'Done. Relaunch Finder and the Dock, or log out and back in, for every change to take effect.'
```

(With no active entry the body is one line: `echo 'Nothing to restore: Tune has no active change on record.'`.)

- **Guarded preference lines.** `restore '<domain>' '<key>' '<expected>' defaults write|delete …` runs the trailing `defaults` command only if `defaults read` of that key prints exactly the expected text (the value Tune wrote, as `defaults read` prints it: `1`/`0` for a bool, the number for an int or double, the string itself). Otherwise it prints a `skip` line and leaves the key alone, so a later change by the user is never overwritten. For `NSGlobalDomain` the domain argument is `-g`.
- **Unguarded lines.** Three kinds have no guard and run unconditionally: a key Tune **removed** (its `written` is absent: nothing to compare with), a **string-array** value (`defaults read` prints arrays over several lines), and **agent** lines. The script's header comment names the first two.
- **Original absent** → `defaults delete`. **Original present** → `defaults write <domain> <key> <flag> <value>`, with the flag `-bool`, `-int`, `-float`, `-string` or `-array` by type. Booleans are `true`/`false`; arrays list each element, quoted.
- **Quoting.** Every string is wrapped in single quotes; a single quote inside is written as `'\''`. A path such as `it's "here"; rm -rf ~` is therefore one argument and nothing else. A test round-trips this value. `$(id -u)` is left outside the quotes so the shell expands it.
- **Agents.** For each `launchAgent` entry: `launchctl enable "gui/$(id -u)/"'<label>'` (or `launchctl disable …` if the captured override was `disabled`), then, **only when the agent was loaded**, `launchctl bootstrap "gui/$(id -u)" '<plistPath>' 2>/dev/null || true`. A captured `absent` override is restored as `enabled`, which behaves the same (03). The script is a last resort without Tune: it does not check whether the agent is already loaded, which is why the bootstrap line ends in `|| true`.
- **Last line,** printed with `echo`: "Done. Relaunch Finder and the Dock, or log out and back in, for every change to take effect."
- The Journal view shows the script's path and offers **Restore everything before uninstalling**, which runs the same restore as Restore all.

## History

Every journal write (an entry is written at `capturing` and again at its final status) is also appended to `~/Library/Application Support/Ambysto Tune/history/YYYY-MM-DD.jsonl`, one JSON object per line: `at` (timestamp), `event` (the entry's status: `capturing`, `applied`, `failed`, `restored`) and `entry` (the whole entry, as in the journal, with the OS version). One file per local day.

- **The append is best-effort. The journal file is the truth.** The journal is written first and durably; if the history append fails, the change stands and nothing is undone. A missing history line never changes what restore does.
- **Nothing is ever deleted or pruned.** History grows; it is small text.
- **Free shows the last 7 days;** Pro reads further back and builds the report (06). The window is a view over the same files, not a deletion.
- The live journal that restore depends on is always kept in full, in both editions.

## macOS notes

- Flushing is `fsync` (use `F_FULLFSYNC` when the volume supports it) on the temporary file, then `rename(2)` over the target in the same directory.
- `defaults` appears only in the exported script, which is a user-facing artifact; Tune itself never runs the `defaults` command.
- A hostile folder name is the reason for the quoting rule: `shot.folder` is the one tweak whose value is user input.

## Windows notes

- Location: `%LOCALAPPDATA%\Ambysto\Tune\` (`journal.jsonl` and `journal.json`, `restore.ps1`, `history\YYYY-MM-DD.jsonl`). Uninstalling the per-user MSI leaves `%LOCALAPPDATA%\Ambysto\Tune\` untouched so the journal and restore script remain intact. Atomic replace: write the temp file in the same folder, `FlushFileBuffers`, then `MoveFileEx` with replace-existing and write-through.
- `original` and `written` map to the registry value's type: bool/int → `REG_DWORD`, double/string → `REG_SZ`, stringArray → `REG_MULTI_SZ`; "absent" → value missing. The domain field holds the registry key path under `HKCU`.
- The restore script is a PowerShell script (`restore.ps1`) with the same guarded lines (`if ((Get-ItemProperty …).Value -eq …) { Set-ItemProperty … }`, `Remove-ItemProperty` for an absent original) and single-quoted strings (`'` doubled). The last line tells the user to restart Explorer or sign out.
- A startup item (`StartupApproved\Run` or `StartupApproved\StartupFolder`) records the captured `StartupOverrideState` (`Absent`, `Enabled`, `Disabled`) and raw 12-byte `REG_BINARY` payload in the journal entry before toggling (03).
