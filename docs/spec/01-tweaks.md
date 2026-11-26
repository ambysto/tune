# 01 — Tweaks

A tweak is a toggle (or a picker) over one or more settings of the user's own account. Tune's edge is not the number of switches: it is that every switch is explained, every original is kept, and every change can be undone. Free and Pro (06) never change anything in this file.

## The four operations

| Operation | What it does |
|---|---|
| **read** | reads the current value from the system, never from Tune's own store |
| **capture** | writes the original value (or "absent") to the journal (02) **before** anything is written to the system |
| **apply** | writes the target value, then reads it back and verifies |
| **restore** | writes the captured original back (removes the setting when the original was absent), reads back, verifies, closes the journal entry |

## The tweak model

| Field | Meaning |
|---|---|
| `id` | stable, unique, `group.name` (for example `finder.path_bar`); never reused |
| `group` | the sidebar group |
| `writes` | list of `{domain, key, type, target}`. `domain` is the place the setting lives (macOS: a preference domain; Windows: a registry key). `type` is one of `bool`, `int`, `double`, `string`, `stringArray`. `target` is the value written (a choice tweak lists one target per choice) |
| `systemDefault` | per key: what the system does when the key is absent (a value, or "same as target" when the system already behaves that way). Drives the "on by default" state (rule 3) |
| `effect` | when the change is seen: one of the four effect classes below |
| `risk` | `low`, `medium`, `experimental` |
| `explanation` | six fields, all required: **what** (one sentence), **writes** (domain, key, type; must equal the `writes` list, rendered), **value** (the written value only: for a choice tweak one value per choice, plus "macOS default: the key is removed"; what the value means is in **what**), **takes effect** (the effect class in words), **risk** (the level and, for medium, the one-line consequence), **undo** (how it returns, including the "absent" case). The undo text is: turn it off (the switch, the "macOS default" choice, or "Restore previous location"), and Tune writes the original value it saved back, or removes the key when there was none; for a relaunch class it adds that Tune offers to relaunch again |
| `minOS` / `maxOS` | optional; the OS versions on which the tweak is offered. A tweak outside its range is hidden |

A tweak never hides what it writes. A catalog test (criterion 6 of the intent) fails if a tweak lacks a field, if "writes" differs from the real writes, or if the generic round-trip fails: snapshot the store, apply, verify, restore, and the store equals the snapshot (an absent key stays absent), for an "absent" original and for a "present with another value" original.

Worked example, `finder.path_bar`:

| Field | Text |
|---|---|
| what | Shows the folder path at the bottom of every Finder window. |
| writes | `com.apple.finder` `ShowPathbar` (bool) |
| value | `true` |
| takes effect | After Finder is relaunched (Tune asks first). |
| risk | low |
| undo | Turn it off (the switch, the "macOS default" choice, or "Restore previous location"): Tune writes the original value it saved back, or removes the key when there was none. Tune offers to relaunch Finder again so the change disappears. |

## Effect classes and relaunch

| Class | Meaning |
|---|---|
| `immediate` | seen at once |
| `nextAppLaunch` | seen the next time each app starts |
| `finderRelaunch` | seen after the file manager is relaunched |
| `dockRelaunch` | seen after the dock (and the task-switching screen) is relaunched |

Pending `finderRelaunch` and `dockRelaunch` changes show a banner listing what is pending. "Relaunch now" opens a sheet naming what closes (file-manager windows; the dock and Mission Control for a second). Then:

1. Ask the running process to quit the way a user quits an app (a polite request). Never a signal, never a forced quit.
2. Wait up to 5 s for it to exit.
3. Open the application again; the system does not restart it after a clean quit.
4. Poll up to 10 s for the new process; report.

If the process does not exit, Tune does nothing further and says so. The user may decline and relaunch later from the banner. In a dry run the relaunch is printed, not performed. No other process is ever asked to quit.

## Rules the engine enforces

Every rule has a test and a mutation check.

1. **Exact scope for capture.** Capture reads the exact scope Tune writes: the user's own value for that domain, not shared by hosts. The UI's "current" state uses the effective value (what the system would use after all layers). A key with a value in a narrower scope (per host or per machine) is reported "set per host; Tune does not change this key here" and is disabled: Tune never writes there. A key whose value is **forced** by management policy is reported "managed by a profile" and is disabled.
2. **Types are decided by the stored type**, not by trying conversions. Boolean, integer vs floating number, string, and array of strings are the only supported types; anything else is refused with its type named. A value (or "absent") must round-trip losslessly through the journal for every case. The restore script (02) uses the matching typed flag and quotes every string (a folder path chosen by the user is user input).
3. **State of a tweak,** from the effective value *E*, the exact-scope value *X* (or absent), the catalog's `systemDefault` and the journal. A multi-key tweak is "on" only when every key matches; a partial match is "off" (each key is captured on its own at apply).

   | Situation | State | Switch |
   |---|---|---|
   | journaled as applied by Tune and every *X* equals the written value | **on (by Tune)** | on; off = restore |
   | journaled and some *X* differs from the written value | **changed outside Tune** | on with a warning badge; restore asks before overwriting |
   | not journaled, *X* absent, `systemDefault` equals the target | **on by default** | no switch; the row says "macOS already does this. Nothing to change." |
   | not journaled, *X* equals the target | **set before Tune** (by the user or another app) | on, badge "Set before Tune. Turning it off resets this to the macOS default; Tune can undo that." Off = capture *X*, remove the key (journal `written` = absent), verify; on again = restore *X* |
   | otherwise | **off** | off; on = capture *X* (or absent) → write → verify |

   **Choice tweaks** (`dock.size`, `dock.position`, `dock.minimize_effect`, `finder.view_style`, `shot.folder`) show a picker that is always usable. The selected item is the effective value, with a "macOS default" item meaning "remove the key". When the key holds a value that matches no choice, the picker shows an extra item "Custom: <value>" for it (not selectable; picking a real choice or "macOS default" replaces it, after the usual capture). Picking another item captures and writes like a toggle; the badges apply the same way.
4. **Order of apply.** Write the journal entry and flush it to disk with status `capturing` and every original → write every key → flush the store → read back every key in the exact scope (value and type) → status `applied` (flushed). Any mismatch restores the keys already written, marks the entry `failed`, and shows the refusal with the values.
5. **Order of restore.** Read the exact-scope value now; if it differs from the written value (drift) the entry is listed for the user (one sheet for all drifted entries in a Restore all). Then write the original (remove when absent) → flush → read back → status `restored`. **Restore all** goes newest first and collects relaunch classes into one prompt at the end (02).
6. **A tweak whose original cannot be read is refused,** not applied (store error, type outside rule 2, per-host value, forced value).
7. **Crash recovery.** At launch every entry still in `capturing` is shown in a sheet ("Tune was interrupted while changing …") whose default button restores them from the originals in the entry; entries in `applied` are drift-checked (02).
8. **Never touch** (see below). The writer is created with the list of allowed domains and refuses everything else by construction; the lists are data, with a test asserting each entry is refused.
9. **The restore script is always current.** After every apply and restore the engine rewrites it (02).

## Never touch

- Any domain outside the catalog's list.
- Security domains: any `com.apple.security*`, quarantine and Gatekeeper (`com.apple.LaunchServices`), the firewall (`com.apple.alf`), software update (`com.apple.SoftwareUpdate`); also FileVault and SIP. Not a product decision for later; a line.
- Any domain that lives inside an app's sandbox container (`~/Library/Containers`); Safari is out.
- Any launchd label starting `com.apple.`, and Tune's own label (03).
- The preference files on disk: writes always go through the system's preference service.
- Anything that needs an administrator, a logout or a reboot. The catalog takes only effects that are immediate, at the next launch of an app, or after a Finder or Dock relaunch.

## v1 catalog (50 tweaks)

**Every row is unconfirmed until the effect probe records "effect seen" for an OS version** on a separate standard user (the intent's `tune-qa`). A row that fails on a version gets `minOS`/`maxOS` or is removed, in the same change as the probe result. Experimental rows are excluded from presets and say "no visible effect was confirmed yet on your macOS version" until the probe says otherwise. Numeric targets are fixed in the catalog; v1 has no free-number fields. Choice tweaks show a picker (or a folder the user picks in an open panel, which needs no permission). The `systemDefault` of every key is catalog data; it is not repeated in this table.

| Group | Effect | id | writes | Risk | Confirmed on |
|---|---|---|---|---|---|
| Finder | finderRelaunch | `finder.show_hidden` | `com.apple.finder AppleShowAllFiles = true` | medium ("system files become visible and can be dragged to the Trash") | 26 (2026-10-11) |
| Finder | finderRelaunch | `finder.show_extensions` | `NSGlobalDomain AppleShowAllExtensions = true` | low | 26 (2026-10-11) |
| Finder | finderRelaunch | `finder.path_bar` | `com.apple.finder ShowPathbar = true` | low | 26 (2026-10-11) |
| Finder | finderRelaunch | `finder.status_bar` | `com.apple.finder ShowStatusBar = true` | low | 26 (2026-10-11) |
| Finder | finderRelaunch | `finder.posix_title` | `com.apple.finder _FXShowPosixPathInTitle = true` | low | 26 (2026-10-11) |
| Finder | finderRelaunch | `finder.folders_first` | `com.apple.finder _FXSortFoldersFirst = true` | low | 26 (2026-10-11) |
| Finder | finderRelaunch | `finder.search_current_folder` | `com.apple.finder FXDefaultSearchScope = "SCcf"` | low | 26 (2026-10-11) |
| Finder | finderRelaunch | `finder.new_window_home` | `com.apple.finder NewWindowTarget = "PfHm"`, `NewWindowTargetPath = "file://<home>/"` | low | 26 (2026-10-11) |
| Finder | finderRelaunch | `finder.view_style` (choice icons/list/columns/gallery) | `com.apple.finder FXPreferredViewStyle = "icnv" / "Nlsv" / "clmv" / "glyv"` | low | 26 (2026-10-11) |
| Finder | finderRelaunch | `finder.drives_on_desktop` | `com.apple.finder ShowHardDrivesOnDesktop = true`, `ShowExternalHardDrivesOnDesktop = true`, `ShowRemovableMediaOnDesktop = true` | low | unconfirmed (effect not seen on 26, 2026-10-11; re-check) |
| Finder | finderRelaunch | `finder.no_extension_warning` | `com.apple.finder FXEnableExtensionChangeWarning = false` | medium ("a wrong extension can make a file open in the wrong app") | unconfirmed (effect not seen on 26, 2026-10-11; re-check) |
| Finder | finderRelaunch | `finder.no_empty_trash_warning` | `com.apple.finder WarnOnEmptyTrash = false` | medium ("Tune can turn the warning back on; it cannot bring back files you emptied") | 26 (2026-10-11) |
| Finder | finderRelaunch | `finder.quit_menu` | `com.apple.finder QuitMenuItem = true` | low | 26 (2026-10-11) |
| Finder | finderRelaunch | `finder.no_dsstore_on_shares` | `com.apple.desktopservices DSDontWriteNetworkStores = true`, `DSDontWriteUSBStores = true` | low | 26 (2026-10-11) |
| Dock | dockRelaunch | `dock.autohide` | `com.apple.dock autohide = true` | low | 26 (2026-10-11) |
| Dock | dockRelaunch | `dock.autohide_instant` (delay and speed together) | `com.apple.dock autohide-delay = 0.0`, `autohide-time-modifier = 0.2` | low | 26 (2026-10-11) |
| Dock | dockRelaunch | `dock.no_recents` | `com.apple.dock show-recents = false` | low | 26 (2026-10-11) |
| Dock | dockRelaunch | `dock.minimize_effect` (choice scale/genie) | `com.apple.dock mineffect = "scale" / "genie"` | low | 26 (2026-10-11) |
| Dock | dockRelaunch | `dock.minimize_into_app` | `com.apple.dock minimize-to-application = true` | low | 26 (2026-10-11) |
| Dock | dockRelaunch | `dock.no_bounce` | `com.apple.dock launchanim = false` | low | 26 (2026-10-11) |
| Dock | dockRelaunch | `dock.size` (choice small/medium/large) | `com.apple.dock tilesize = 36 / 48 / 64` | low | 26 (2026-10-11) |
| Dock | dockRelaunch | `dock.magnify` | `com.apple.dock magnification = true`, `largesize = 80` | low | 26 (2026-10-11) |
| Dock | dockRelaunch | `dock.position` (choice left/bottom/right) | `com.apple.dock orientation = "left" / "bottom" / "right"` | low | 26 (2026-10-11) |
| Dock | dockRelaunch | `dock.running_only` | `com.apple.dock static-only = true` | medium ("your pinned apps disappear from the Dock until you turn this off") | 26 (2026-10-11) |
| Dock | dockRelaunch | `dock.translucent_hidden` | `com.apple.dock showhidden = true` | low | 26 (2026-10-11) |
| Mission Control | dockRelaunch | `mc.keep_space_order` | `com.apple.dock mru-spaces = false` | low | 26 (2026-10-11) |
| Mission Control | dockRelaunch | `mc.group_by_app` | `com.apple.dock expose-group-apps = true` | low | 26 (2026-10-11) |
| Mission Control | dockRelaunch | `mc.fast_animation` | `com.apple.dock expose-animation-duration = 0.1` | experimental | 26 (2026-10-11) |
| Animations | nextAppLaunch | `anim.no_window_animation` | `NSGlobalDomain NSAutomaticWindowAnimationsEnabled = false` | experimental | 26 (2026-10-11) |
| Animations | nextAppLaunch | `anim.fast_sheets` ("Faster sheets and dialogs") | `NSGlobalDomain NSWindowResizeTime = 0.001` | low | 26 (2026-10-11) |
| Keyboard & text | nextAppLaunch | `kb.hold_to_repeat` | `NSGlobalDomain ApplePressAndHoldEnabled = false` | medium ("holding a key repeats it instead of showing accented letters") | 26 (2026-10-11) |
| Keyboard & text | nextAppLaunch | `text.no_autocorrect` | `NSGlobalDomain NSAutomaticSpellingCorrectionEnabled = false` | low | unconfirmed (effect not seen on 26, 2026-10-11; re-check) |
| Keyboard & text | nextAppLaunch | `text.no_autocapitalize` | `NSGlobalDomain NSAutomaticCapitalizationEnabled = false` | low | 26 (2026-10-11) |
| Keyboard & text | nextAppLaunch | `text.no_smart_quotes` | `NSGlobalDomain NSAutomaticQuoteSubstitutionEnabled = false` | low | 26 (2026-10-11) |
| Keyboard & text | nextAppLaunch | `text.no_smart_dashes` | `NSGlobalDomain NSAutomaticDashSubstitutionEnabled = false` | low | unconfirmed (effect not seen on 26, 2026-10-11; re-check) |
| Keyboard & text | nextAppLaunch | `text.no_double_space_period` | `NSGlobalDomain NSAutomaticPeriodSubstitutionEnabled = false` | low | unconfirmed (effect not seen on 26, 2026-10-11; re-check) |
| Keyboard & text | nextAppLaunch | `text.no_inline_prediction` | `NSGlobalDomain NSAutomaticInlinePredictionEnabled = false` | low | 26 (2026-10-11) |
| Panels & documents | nextAppLaunch | `panels.expanded_save` | `NSGlobalDomain NSNavPanelExpandedStateForSaveMode = true`, `NSNavPanelExpandedStateForSaveMode2 = true` | low | 26 (2026-10-11) |
| Panels & documents | nextAppLaunch | `panels.expanded_print` | `NSGlobalDomain PMPrintingExpandedStateForPrint = true`, `PMPrintingExpandedStateForPrint2 = true` | low | 26 (2026-10-11) |
| Panels & documents | nextAppLaunch | `docs.save_to_disk` | `NSGlobalDomain NSDocumentSaveNewDocumentsToCloud = false` | low | 26 (2026-10-11) |
| Screenshots | immediate | `shot.folder` (choice via folder picker) | `com.apple.screencapture location = <chosen folder>` | low | 26 (2026-10-11) |
| Screenshots | immediate | `shot.jpg` | `com.apple.screencapture type = "jpg"` | low | 26 (2026-10-11) |
| Screenshots | immediate | `shot.no_shadow` | `com.apple.screencapture disable-shadow = true` | low | 26 (2026-10-11) |
| Screenshots | immediate | `shot.no_thumbnail` | `com.apple.screencapture show-thumbnail = false` | low | 26 (2026-10-11) |
| Screenshots | immediate | `shot.date_in_name` | `com.apple.screencapture include-date = true` | low | 26 (2026-10-11) |
| Screenshots | immediate | `shot.cursor` | `com.apple.screencapture showsCursor = true` | low | 26 (2026-10-11) |
| Misc | immediate | `misc.no_crash_dialog` | `com.apple.CrashReporter DialogType = "none"` | medium ("you will not be told when an app crashes") | 26 (2026-10-11) |
| Misc | immediate | `misc.no_timemachine_offer` | `com.apple.TimeMachine DoNotOfferNewDisksForBackup = true` | low | 26 (2026-10-11) |
| Misc | nextAppLaunch | `misc.always_show_scrollbars` | `NSGlobalDomain AppleShowScrollBars = "Always"` | low | unconfirmed (effect not seen on 26, 2026-10-11; re-check) |
| Privacy | immediate | `priv.no_personalized_ads` | `com.apple.AdLib allowApplePersonalizedAdvertising = false` | experimental | 26 (2026-10-11) |

**No version-gated tweak exists in the catalog yet.** The gated Spotlight tweaks (05) are added only after the effect probe records a key and value that work on a macOS version; until then the catalog has the 50 rows above and nothing for Spotlight beyond the read-only status.

**Removed from the candidate list:** key repeat rate and delay (`KeyRepeat`, `InitialKeyRepeat` take effect only after a logout).

## macOS notes

- Writes go through the CFPreferences API, never the `defaults` command and never the plist on disk (the preference daemon would not see the edit). The one writer is the only place the API's set, remove and synchronize calls appear.
- Exact scope (rule 1) is `(application id, current user, any host)`; `NSGlobalDomain` is the any-application id. The effective value comes from `CFPreferencesCopyAppValue`. A value in the by-host (current host) domain is the per-host case. `CFPreferencesAppValueIsForced` detects a managed value.
- Types (rule 2) are read by `CFTypeID`: `CFBoolean` → bool; `CFNumber` → int or double by `CFNumberIsFloatType`; `CFString` → string; `CFArray` of strings → stringArray. Casting to a Swift Bool would turn `0` and `1` into booleans.
- Relaunch: `NSRunningApplication.terminate()` (same request as ⌘Q), then `NSWorkspace.openApplication` on `/System/Library/CoreServices/Finder.app` or `Dock.app`. Finder and the Dock carry `KeepAlive.SuccessfulExit = false`, so launchd restarts them after a crash only, not after a clean quit. Whether the request raises an Automation prompt on a fresh user is checked in the intent's proof 7.
- The Dock, Finder and `NSGlobalDomain` write bookkeeping keys on their own, so a whole-domain comparison is never empty; proofs compare catalog keys.

## Windows notes

- A tweak's `domain` + `key` becomes a registry key + value under `HKCU`. Types map to `REG_DWORD` (bool, int), `REG_SZ` (string, double formatted with a decimal point in invariant culture), `REG_MULTI_SZ` (stringArray). "Absent" is "value does not exist" and is restored by deleting the value. The exact scope is the user's own hive (`HKCU`); machine-wide values (`HKLM`) are never written. A setting locked by Group Policy (`HKLM\Software\Policies\...`, `HKCU\Software\Policies\...`, `HKLM\Software\Microsoft\Windows\CurrentVersion\Policies\...`, `HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\...`) is reported as managed by policy and refused.
- Starting points per group, confirmed on Windows 11 24H2 (build 26100):

  | macOS group | Registry area |
  |---|---|
  | Finder (Explorer) | `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced` (`Hidden`, `HideFileExt`, `ShowSuperHidden`, `LaunchTo`, `NavPaneExpandToCurrentFolder`, `NavPaneShowAllFolders`, `SeparateProcess`, `ShowStatusBar`, `AutoCheckSelect`) and `...\Explorer\CabinetState` (`FullPath`) |
  | Dock (Taskbar & Start) | `...\Explorer\Advanced` (`TaskbarAl`, `ShowTaskViewButton`, `TaskbarDa`, `ShowSecondsInSystemClock`, `Start_IrisRecommendations`, `Start_TrackDocs`, `Start_AccountNotifications`) and `...\Explorer\Advanced\TaskbarDeveloperSettings` (`TaskbarEndTask`) |
  | Animations & Appearance | `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize` (`AppsUseLightTheme`, `SystemUsesLightTheme`, `EnableTransparency`), `...\Explorer\Advanced` (`TaskbarAnimations`), `...\Explorer\VisualEffects` (`VisualFXSetting`) |
  | Keyboard & text | `HKCU\Control Panel\Keyboard` (`PrintScreenKeyForSnippingEnabled`), `HKCU\Software\Microsoft\Input\Settings` (`EnableHwkbTextPrediction`, `EnableHwkbAutocorrect`) |
  | Screenshots | the Screenshots known folder (`{B7BEDE81-DF94-4682-A7D8-57A52620B86F}`) under `...\Explorer\User Shell Folders` |
  | Privacy & Search | `HKCU\Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo` (`Enabled`), `...\ContentDeliveryManager` (`SubscribedContent-310093Enabled`, `SubscribedContent-338389Enabled`), `...\UserProfileEngagement` (`ScoobeSystemSettingEnabled`), `...\SearchSettings` (`IsDynamicSearchBoxEnabled`) |

- The effect class `finderRelaunch` becomes an **Explorer restart** (`ExplorerRelaunch`): ask the shell (`Shell_TrayWnd`) to exit politely via message `0x05B4` (`WM_USER + 436`), wait up to 5 s for `explorer.exe` to exit, then start `C:\Windows\explorer.exe` again. Never end the task by force (`TerminateProcess` / `Process.Kill` / `taskkill`). `dockRelaunch` has no separate Windows process (the taskbar belongs to Explorer), so both classes merge.
- A registry change is seen by running apps at different times; keep `nextAppLaunch` as the honest default.
