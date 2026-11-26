# 03 — Login items and background items

Installers drop background agents into the user's account and register login items. The system's own list is flat and unexplained. Tune shows one list, explains each item, and lets the user switch off the ones that belong to the user, reversibly. Nothing here depends on Free or Pro (06).

## What is listed, and from where

| Source | What Tune can do | Badge |
|---|---|---|
| The user's own agents: every `*.plist` in `~/Library/LaunchAgents` | read, **toggle** | **You can turn this off here** |
| System agents and daemons: `/Library/LaunchAgents`, `/Library/LaunchDaemons` | read only | **Installed by an administrator: read only** (with a link to the System Settings pane) |
| Items registered by apps in Background Task Management (`app`, `login item` records) | read only, shown with their allowed/disallowed state | **Added by an app: change in System Settings** (the row says "allowed in System Settings: yes/no") |

- Apple's own folders and every label starting `com.apple.` are not listed. Tune's own entry never appears: it has no login item.
- The user's agents are read from the plist (label, program and arguments, `RunAtLoad`, `StartInterval` / `StartCalendarInterval`, `KeepAlive`, file owner) and joined with the launchd state: the override from `launchctl print-disabled gui/<uid>` and, per agent, `launchctl print gui/<uid>/<label>` (loaded or not, `state`, `runs`, `last exit code`). A non-zero last exit with `spawn scheduled` is shown as "keeps crashing and restarting". `launchctl print` runs only when the page opens, in parallel, each with a 10 s timeout.
- A user agent's plist can belong to root. The toggle works on launchd's state, never on the file, so file ownership does not matter.
- **Background Task Management records** come from `sfltool dumpbtm`, readable without privileges. It prints sections per user (`UID -2`, `UID 0`, `UID <uid>`); each item has `Name`, `Developer Name`, `Team Identifier`, `Type` (`app`, `login item`, `legacy agent`, `legacy daemon`, `developer`, `dock tile`, `quicklook`, `spotlight`), `Disposition` (enabled/disabled, allowed/disallowed), `Identifier`, `Bundle Identifier`, `URL`, `Parent Identifier`. The text format is **undocumented**: the parser is driven by saved real output (fixtures), and any failure degrades to **"unavailable"**: the third kind of row is replaced by one line and a link to System Settings → Login Items. The command runs only when the page opens. Whether a standard user can read it is checked on the separate test user (intent proof 10).
- Tune cannot write another app's login items: there is no public API.

## The merged single list

One list, one row per item, merged by `Identifier` / `Bundle Identifier` / `URL` / plist path. A legacy agent found both in `~/Library/LaunchAgents` and in the Background Task Management dump is **one** row, with the badge of the strongest capability (toggle). Each row shows the badge above, what it is, who owns it, and its state (loaded, disabled, crashing).

## The explanation of an agent

Each row answers, in plain words:

| Question | Answer |
|---|---|
| Whose is it? | The owner app, found from the bundle id or Team ID in the program path, the Background Task Management record, or the plist's `AssociatedBundleIdentifiers` |
| What does it do? | One line where known (a data file keyed by label prefix: Google and Microsoft updaters, Adobe, Zoom, Dropbox, Spotify helper, Perplexity, `pm2`, Homebrew services, …); otherwise the program path is shown |
| What stops if I turn it off? | One line (for example "Dropbox stops syncing until you start it again") |
| Risk | `low`: nothing else depends on it as far as Tune can tell. `medium` for updater and security-vendor agents, and for services other things depend on (Homebrew services, pm2, VPN clients, tunnels such as cloudflared) |

**Updater and security-vendor agents** (Keystone, GoogleUpdater, Microsoft AutoUpdate, Sparkle helpers, antivirus labels or their Team IDs) are **medium** with the line "Keeps <App> up to date; turning it off stops security fixes." **Services that other things depend on** are also **medium**, each with its own consequence line: Homebrew services (`homebrew.mxcl.*`: "apps that rely on it will fail to connect"), pm2 (every program it manages stops), VPN clients (the VPN does not connect by itself) and tunnels such as cloudflared (anything reached through the tunnel becomes unavailable). Unknown agents are "low: nothing else depends on it as far as Tune can tell", with the program path.

## The three-state override

launchd keeps a per-label override with three states: **absent** (no entry), **enabled**, **disabled**. `print-disabled` lists `=> enabled` and `=> disabled` labels; a label without an entry is simply missing. `launchctl enable` after a `disable` leaves an `enabled` entry; it cannot return the label to absent. So the **closest restore of "absent" is "enabled"**, which behaves the same; the journal entry records the original as `absent` and the restore note says so.

## The toggle

**Capture comes from launchd at confirm time, never from the page's row.** The row on screen may be stale. When the user confirms, Tune asks launchd again (`print-disabled` for the override, `print gui/<uid>/<label>` for loaded or not) and captures that answer. If launchd cannot be asked, or the answer is **unknown** (neither "loaded" nor "not found"), the change is **refused** and nothing is written.

**Off:**

1. **Capture** `{label, plistPath (resolved), wasLoaded, override: absent|enabled|disabled}` as above and write the journal entry (02, `tweakID` `agent:<label>`) with status `capturing`.
2. `launchctl bootout gui/<uid>/<label>` (ignore "not loaded").
3. `launchctl disable gui/<uid>/<label>`.
4. **Verify:** `print-disabled` shows `disabled` and `print` says the label is not found. Status `applied`; otherwise `failed` with the reason in the entry's `failure`.

**On, for an agent that was disabled before Tune** (no active Tune entry for it):

1. **Capture** from launchd, and write the entry as above.
2. `launchctl enable gui/<uid>/<label>`.
3. `launchctl bootstrap gui/<uid> <plistPath>` **only if the agent is not loaded** (bootstrapping a loaded agent fails).
4. **Verify:** the override is `enabled` and the label is loaded.

**Restore** (the engine's restore of an agent entry; the same code serves Restore all, crash recovery and the switch). It returns to the captured pair and **runs only the step that is still needed**, because an interrupted change can leave the agent in either state:

- captured `disabled`: `bootout` only if the agent is loaded (ignore "not loaded"), then `disable`; verify `disabled` and not loaded.
- captured `enabled` or `absent` (an `absent` override becomes `enabled`, the closest launchd allows): `enable`; then ask launchd whether the agent is loaded and run `bootstrap` only if it was loaded at capture and is not loaded now, or `bootout` only if it was not loaded at capture and is loaded now; verify `enabled` and the captured loaded state. If launchd cannot say whether it is loaded, the restore is refused.

**Turning an agent on that Tune turned off, and turning off an agent Tune turned on, are each the restore of that agent's active entry**, not a new capture: the switch undoes the entry. A new entry is made only when there is no active entry for the label. An agent whose active entry is still `capturing` is refused with "restore it from the Journal first".

**The plist file is never moved, edited or deleted.** Everything goes through `launchctl` and only on the current user's `gui/<uid>/<label>`. The commands that will run are shown in the confirmation sheet before they run.

**Confirmation sheet wording:** for turn-off, "launchd asks <program> to stop (the same request Ctrl-C makes); it will not start again at login." followed by the exact command lines (`bootout`, `disable`), a risk line from the explanation, and the buttons "Turn off" and "Cancel". **Turning on shows the commands derived from the capture**: for an agent Tune turned off, exactly what its restore will run (`enable`, then `bootstrap` marked "only if it is not loaded", or `bootout` marked "only if it is loaded"; or `bootout` and `disable` when the captured override was `disabled`); for an agent that was disabled before Tune, `enable` and, if it is not loaded, `bootstrap`.

## Validation before any command

All must hold, or nothing runs:

- the label matches `^[A-Za-z0-9._-]{1,200}$`;
- it does not start with `com.apple.` and is not Tune's own label;
- it equals the `Label` key inside the plist;
- the plist's resolved path (symlinks and `..` followed) lies inside the resolved path of `~/Library/LaunchAgents`;
- the arguments are built from these validated parts only.

## The allow-list of commands

The one place that starts a process accepts exactly these, with absolute paths, **no shell**, an **empty environment**, and a 10 s timeout after which it stops **its own child** and reports. Anything else is refused.

| Executable | Allowed arguments |
|---|---|
| `/bin/launchctl` | `print`, `print-disabled`, `bootout`, `bootstrap`, `enable`, `disable` |
| `/usr/bin/mdutil` | `-s` (05) |
| `/usr/bin/sfltool` | `dumpbtm` only (read-only); no other subcommand |

Refusals asserted by tests: `com.apple.*`, label mismatch, a plist outside the folder (symlink out, `..`), a label with a space or slash, Tune's own label, any `sfltool` subcommand but `dumpbtm`, any executable outside the list. The tests use a fake runner that records the arguments and replays saved output; no test runs `launchctl`.

## macOS notes

- `launchctl disable` is documented to target the system domain or user and user-login domains; `gui/<uid>` is the user-login domain. Whether it persists across a logout for a standard user is verified on the separate test user (`gui/` and `user/`, logout in between). If it does not persist the toggle falls back to unload-only with "loads again at next login", or is dropped.
- Finder and Dock agents are in Apple's folder and never listed.
- `SMAppService` is not used: Tune has no login item of its own.

## Windows notes

| macOS | Windows |
|---|---|
| `~/Library/LaunchAgents` (toggle) | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` and `RunOnce`; the user's Startup folder (`shell:startup`); the user's own scheduled tasks (Task Scheduler) |
| `/Library/LaunchAgents`, `/Library/LaunchDaemons` (read only) | `HKLM\...\Run`, the common Startup folder, system scheduled tasks, services set to start automatically: all read only without an administrator |
| Background Task Management list | the **Startup apps** page; its enabled/disabled state is the `StartupApproved` values (`HKCU\...\Explorer\StartupApproved\Run`, `\StartupFolder`: a binary value whose first byte is `02` for enabled and `03` for disabled) |
| three-state override | `StartupApproved` has the same three states: no value (default), enabled, disabled. The toggle writes that value and leaves the `Run` entry and the shortcut untouched, which is the equivalent of "never edit the plist" |
| "launchd asks it to stop" | ask the program to close (a close request); never end the task by force |

Ownership, explanation and updater rules (Google Update, Microsoft Edge Update, Adobe, vendor updaters are `medium` with the security line) carry over unchanged. A scheduled task is toggled by enabling or disabling the task, not by deleting it.
