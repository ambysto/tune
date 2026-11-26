# 05 — Spotlight

Tune shows the index status of each volume (read-only) and, where the effect probe confirms it works, toggles which categories and suggestions Spotlight uses. Anything that needs an administrator is explained and linked, never done. Free (06).

## Index status (read-only)

For every mounted volume, run `mdutil -s <mount point>` and show the result. No privileges needed. The command is on the allow-list (03): `/usr/bin/mdutil` with `-s` only.

Output format (one volume line, then an indented status line; sample):

```
/:
	Indexing enabled.
/System/Volumes/Data:
	Indexing enabled.
/Volumes/Backup:
	Indexing disabled.
```

- A volume line is the mount point followed by a colon. The status line below it is indented and ends with a period. The parser reads the pair and ignores anything it does not recognise.
- Other texts exist ("Error: unknown indexing state.", "No index.", "Indexing and searching disabled."). The parser keeps the original line and shows it as is under the volume, marked "unknown status", rather than guessing.
- Failure of the command, a timeout (10 s), or a volume that cannot be queried: that row shows "unavailable". The page never raises an exception to the user.
- The page shows one row per volume with its status, nothing else; there are no switches for indexing.

## Categories and suggestions (version-gated)

Two settings are candidates, both preferences in the `com.apple.Spotlight` domain, so they would be tweaks (01): captured, journaled, reversible. **No gated Spotlight tweak exists in the catalog yet.** They are added after the effect probe, and only on a macOS version where it records a working key. The candidates and what is known so far:

| What | macOS 14 and 15 | macOS 26 |
|---|---|---|
| Which kinds of results Spotlight searches (applications, documents, folders, mail, and so on) | `orderedItems`: an array of dictionaries, one per category, with an `enabled` flag | `DisabledUTTypes` (an array of type identifiers Spotlight skips) and `EnabledPreferenceRules` |
| Siri and Spotlight suggestions in search | `orderedItems` (unconfirmed which entries) | `DisabledUTTypes` / `EnabledPreferenceRules` (unconfirmed which entries) |

**These are not confirmed.** On a current macOS 26 Mac `orderedItems` does not exist, and `DisabledUTTypes` and `EnabledPreferenceRules` are empty. Neither mechanism is in the 49-tweak v1 catalog (01). Each would ship **only on an OS version where the effect probe on the separate test user records "effect seen"**, expressed as `minOS`/`maxOS` on the tweak. Where the probe says no, the page shows the status above and a link to the Spotlight settings only. The exact keys, types and values per version are filled into this table by the probe change.

The `orderedItems` value is an array of dictionaries, which is outside the supported types (01, rule 2): the tweak will need the probe to prove that a whole-array write is safe, or it stays out. This is flagged for the probe change.

## What needs an administrator

Tune explains these, opens the pane, and **never asks for a password**:

| Action | Why Tune does not do it |
|---|---|
| Turn indexing on or off for a volume (`mdutil -i`) | needs an administrator |
| Spotlight Privacy list (folders and volumes Spotlight must not index) | edited in System Settings; changes the index for the whole Mac |
| Rebuild the index (`mdutil -E`) | needs an administrator |

The pane link is `x-apple.systempreferences:com.apple.Spotlight-Settings.extension` (to confirm on each version, like the privacy links in 04).

## macOS notes

- `mdutil -s` is run once per mounted volume, found from the list of mounted volumes the system provides. The runner is the one place that starts a process (03).
- The Spotlight domain moved between versions: macOS 26 replaced `orderedItems` with `DisabledUTTypes`/`EnabledPreferenceRules`. The probe is how this is kept honest.

## Windows notes

- Status: Windows Search indexing state is the `WSearch` service plus the indexer's status (Indexing Options shows "Indexing complete" / "Indexing paused"). Read it without elevation; show per indexed location.
- Categories: Search permissions and "Find my files" (Classic vs Enhanced) at `ms-settings:search-moredetails` and `ms-settings:search-permissions`; per-location settings live under `HKLM\SOFTWARE\Microsoft\Windows Search` and need an administrator, so link to Indexing Options (`rundll32.exe shell32.dll,Control_RunDLL srchadmin.dll`) instead of writing them. Web suggestions in the search box are a per-user registry value (`HKCU\Software\Microsoft\Windows\CurrentVersion\SearchSettings`, `IsDynamicSearchBoxEnabled`), to confirm.
- Rebuilding the index and changing indexed locations need an administrator: explain and link.

**On macOS 14 and 15 the categories toggle cannot ship.** There `orderedItems` is an array of dictionaries, one per category, which is outside the closed value types of the tweak model (01, rule 2: boolean, integer, real, string, and arrays of strings), so Tune has no safe way to capture and restore it. On those versions Spotlight stays read-only (the index status above) plus the link to the Spotlight pane in System Settings; the categories and suggestions toggles are offered only on a version whose mechanism fits the supported types and whose effect the probe has seen.
