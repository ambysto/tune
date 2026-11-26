# 04 — Privacy review

No public API reads or writes the system's permission database (TCC). So v1 is a **guided checklist**, not a scanner: Tune does not know which app holds which permission, never asks for Full Disk Access to find out, and never changes a grant. It explains each permission, says which kinds of apps legitimately need it and what to look for, and opens exactly that pane of System Settings. Free (06).

## The cards

One card per permission, as data: title, meaning (one paragraph), who legitimately needs it, what to look for, deep link, and the "reviewed on" date. Every deep link has the form

`x-apple.systempreferences:com.apple.settings.PrivacySecurity.extension?Privacy_<Pane>`

The pane names are **to confirm in group 9** (each is opened on the test user on macOS 14, 15 and 26 and recorded; a link that opens the wrong pane is fixed in the data, with a fallback that opens Privacy & Security).

| # | Card | `<Pane>` | Meaning | Who legitimately needs it | What to look for |
|---|---|---|---|---|---|
| 1 | Location Services | `Privacy_LocationServices` | Lets an app read where the Mac is, from Wi-Fi and network data. | Maps and weather apps, "find my" tools, apps that show local results or set the time zone. | Apps with no connection to place (a text editor, a calculator); an app marked as used recently that you do not use; system services you do not need. |
| 2 | Full Disk Access | `Privacy_AllFiles` | Lets an app read protected data of every app: Mail, Messages, Safari history, backups. The strongest file permission. | Backup and cleanup tools, antivirus, terminal apps and developer tools you chose to trust. | Any app you do not recognise; helpers of apps you deleted; anything not from a vendor you know. |
| 3 | Accessibility | `Privacy_Accessibility` | Lets an app control other apps: read the screen's controls, click, type. | Window managers, text expanders, password managers, remote-control and automation tools. | Apps that have no reason to drive other apps; anything left from a trial or a removed tool. |
| 4 | Screen Recording | `Privacy_ScreenCapture` | Lets an app see what is on screen, including other apps' windows. | Screen recorders, video-call and sharing apps, screenshot tools. | An app that is not a recorder or a call app; one you only used once. |
| 5 | Camera | `Privacy_Camera` | Lets an app use the camera. A green light shows while it is on. | Video calls, photo and video apps, scanners. | Apps you never use with video; a long list of old call apps. |
| 6 | Microphone | `Privacy_Microphone` | Lets an app record sound. An orange dot shows while it is on. | Calls, recorders, dictation, music and podcast tools. | Apps with no sound features; old conferencing tools. |
| 7 | Input Monitoring | `Privacy_ListenEvent` | Lets an app see every key you press and every mouse movement, even when it is in the background. | Keyboard remappers, gaming peripherals' software, accessibility tools. | Anything that is not an input tool. Treat an unknown entry as sensitive: it can read what you type. |
| 8 | Automation | `Privacy_Automation` | Lets an app send commands to other apps (for example to control Finder or Mail). | Scripting and productivity tools, backup tools that talk to Mail or Finder. | An app controlling an app it has no reason to; a long list under one app. |
| 9 | Analytics & Improvements | `Privacy_Analytics` | Whether the Mac and apps share diagnostic and usage data with Apple and developers. | Nobody needs it to use the Mac; it is a choice. | The switches for sharing analytics, app analytics and crash data; whether you want them on. |
| 10 | Apple Advertising | `Privacy_Advertising` | Whether Apple uses your data to personalise the ads it shows (App Store, News). | Nobody needs it to use the Mac. | The "Personalized Ads" switch. Tune can also turn it off for you (below). |

Each card has two actions: **Open pane** and **Mark as reviewed**. A card never shows a count of apps, because Tune cannot read them.

## Preference-backed toggles

Two privacy settings are plain preferences, so they are tweaks like any other (01): captured, journaled, reversible, shown on the Privacy page next to their card.

| id | Writes | Notes |
|---|---|---|
| `priv.no_personalized_ads` | `com.apple.AdLib allowApplePersonalizedAdvertising = false` | In the v1 catalog, **experimental** until the effect probe confirms it. On a Mac that already holds `0` it is shown "set before Tune" (01, rule 3) |
| *(search suggestions)* | `com.apple.Spotlight` (key set depends on the OS version, 05) | **Not in the catalog yet**: a toggle is added only once the effect probe has recorded a key and value that work on a macOS version; until then the card links to Spotlight settings |

## Reviewed-on dates

Tune keeps one date per card in its **own** settings (never in a tweak domain, never in the journal): "Reviewed on 2026-10-11", or "Not reviewed yet". Pressing **Mark as reviewed** sets today. A date is a reminder for the user, not a verification: Tune cannot know what changed since. The dates are not exported with presets (06).

## macOS notes

- The links are opened with the system's URL opener; they need no permission. The pane names above were recorded from System Settings' URL scheme and change between OS versions; the card data holds a fallback.
- TCC is never read, not even through the `tccutil` command; Tune has no Full Disk Access and asks for none.
- Tune's reviewed-on dates use its own user defaults domain, which is not in the catalog's allowed list (01, rule 8).

## Windows notes

Windows v1 follows the same guided checklist model, opening each Windows 11 Settings page with an `ms-settings:` URI:

| Card | Windows page |
|---|---|
| Location Services | `ms-settings:privacy-location` |
| File System Access | `ms-settings:privacy-broadfilesystemaccess` |
| Screen Capture | `ms-settings:privacy-graphicscaptureprogrammatic` |
| Camera | `ms-settings:privacy-webcam` |
| Microphone | `ms-settings:privacy-microphone` |
| Voice Activation & Speech | `ms-settings:privacy-speech` |
| Diagnostics & Feedback | `ms-settings:privacy-feedback` |
| Advertising ID | `ms-settings:privacy-general` |

Reviewed-on dates are stored in `%LOCALAPPDATA%\Ambysto\Tune\privacy-reviews.json`. Preference-backed toggles are `HKCU` registry values (`priv.no_advertising_id`, `priv.no_welcome_experience`, `priv.no_windows_tips`, `priv.no_finish_setup_nags`).
