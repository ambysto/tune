# 06 — Free and Pro

Model: like WinRAR. Free is fully usable forever; Pro adds conveniences. Product id: `tune` (Ambysto Kit product registry, bit 5). Sold directly, not on the Mac App Store (the sandbox could not write other apps' preference domains or call `launchctl`).

## The split

| Feature | Free | Pro |
|---|---|---|
| Every tweak and every toggle (01) | ✓ | ✓ |
| Capture and restore, the live journal, Restore all (02) | ✓ | ✓ |
| Drift detection at launch (02) | ✓ | ✓ |
| The restore script (02) | ✓ | ✓ |
| Login items and background items, with the user-agent toggle (03) | ✓ | ✓ |
| Privacy checklist and its toggles (04) | ✓ | ✓ |
| Spotlight status and categories (05) | ✓ | ✓ |
| History, last 7 days | ✓ | ✓ |
| Presets: apply and restore a named set of tweaks in one click | | ✓ |
| Export and import of a preset between Macs | | ✓ |
| History older than 7 days | | ✓ |
| "What changed on this Mac" report (Markdown) | | ✓ |

**Safety is never behind the paywall.** No safety feature depends on the entitlement: the engine, the journal, restore, the restore script, drift detection and crash recovery have no dependency on it. A test asserts it (the code that performs them does not reference the entitlement at all). Free is not a trial and never degrades.

## Presets (Pro)

A preset is a named list of tweak ids. **Applying a preset is applying each tweak through the engine** (01, 02): one journal entry per tweak, each captured and verified on its own, so a preset is restored tweak by tweak or with Restore all. A tweak that cannot be applied (refused, per-host, managed, hidden on this OS version) is reported in the result and does not stop the others. A tweak that is already on (by Tune, by default, or set before Tune) is skipped without a new entry.

Shipped set in v1 (fixed by Ambysto; user-defined presets come with export and import):

| Preset | Tweak ids |
|---|---|
| Quiet Dock | `dock.autohide`, `dock.autohide_instant`, `dock.no_recents`, `dock.no_bounce`, `dock.minimize_into_app` |
| Developer Finder | `finder.show_hidden`, `finder.show_extensions`, `finder.path_bar`, `finder.status_bar`, `finder.posix_title`, `finder.folders_first`, `finder.search_current_folder`, `finder.no_dsstore_on_shares`, `text.no_smart_quotes`, `text.no_smart_dashes` |
| Fewer animations | `dock.autohide_instant`, `dock.no_bounce`, `dock.minimize_effect`, `anim.fast_sheets` |
| Calm typing | `text.no_autocorrect`, `text.no_autocapitalize`, `text.no_smart_quotes`, `text.no_smart_dashes`, `text.no_double_space_period`, `text.no_inline_prediction`, `kb.hold_to_repeat` |

A choice tweak in a shipped preset (`dock.minimize_effect` in Fewer animations) gets the catalog's default choice (the first option, "scale"). **A preset skips experimental tweaks and folder tweaks** and names each skipped one in the result: experimental tweaks are excluded from presets (01), and a folder tweak (`shot.folder`) is skipped because the user picks the folder on its page. A test asserts that every shipped id exists in the catalog and none is experimental. A tweak that is hidden on this OS version is skipped and listed.

## Preset file (Pro)

Extension `.ambystopreset`, JSON, ids only (no values; values always come from the catalog). Example:

```json
{
  "format": 1,
  "name": "Quiet Dock",
  "tweaks": ["dock.no_recents", "dock.no_bounce", "dock.autohide_instant", "dock.minimize_into_app"]
}
```

- `format` rises when a field changes; a newer format is refused with a message, not guessed.
- On import, every id is validated against this build's catalog. **Unknown ids are listed and skipped**; the rest are imported. Nothing is applied by importing: the user reviews the list and presses Apply.
- A preset file carries no personal data: no paths, no reviewed-on dates, no license.
- A choice tweak (`dock.size`, …) in a preset file is applied with the catalog's default choice because the file carries no values; a folder tweak (`shot.folder`) is skipped and left to the user on its page.

## History window

The history (02) is stored in full on every Mac. **Free shows the last 7 days; Pro shows all of it.** The live journal that restore depends on is always read in full. Nothing is ever deleted or pruned, in either edition; the window is a view, so upgrading shows the older entries at once.

## The Markdown report (Pro)

"What changed on this Mac", built from the journal and the history, as Markdown. Read-only and deterministic: the same journal, date and OS version give the same text. Sections, in order:

1. **Title and stamp:** the date (UTC) and the macOS version.
2. **Summary:** a count of active changes and a count of login items changed by Tune; when a drift list is passed and is not empty, a count of entries changed outside Tune.
3. **Active changes:** one table row per active tweak with tweak, the keys it writes, original, written and applied-on time; or "None. Every setting Tune changed is back to what it was."
4. **Login items changed by Tune:** one row per active login-item entry with label, direction (`turned off` for an agent Tune switched off; `turned on` for one that was disabled before Tune and that Tune switched on), the state before (override and loaded or not) and the time; or "None."
5. **Changed outside Tune:** only when the caller passes drifted entries (the engine's drift check): the same table as "Active changes", for the entries whose keys no longer hold the value Tune wrote.
6. **History:** every recorded event, newest first, with time, event and tweak, over the full history (not the 7-day window).

The user chooses where it is saved. Nothing is sent anywhere.

## License

Pro is unlocked only by an Ambysto license key that verifies offline and lists `tune` (Ambysto Kit license spec). Release builds have no other way to Pro. Launch is on **gifted keys**: there is no purchase page, `purchaseURL` is nil, so the purchase reminder stays **off**; a key is never tied to writing a review. Pro-only controls in Free carry one quiet "Pro" label, nothing more.

## macOS notes

- The entitlement store and its verifier seam are copied from Space; the Kit's verifier sits behind the seam. `--pro` and the Settings toggle exist in debug builds only.
- Until the Kit's first tag `v0.2.0` exists, the production key cannot be issued; criterion 8 of the intent waits for it.

## Windows notes

The split is the same. The Windows build uses `Ambysto.Kit.License` `0.3.0` (`productId: "tune"`) with the same key format and the same `.ambystopreset` files (`format: 1`), so a preset made on a Mac imports on Windows with every macOS-only id listed and skipped (and the reverse). The Markdown report is titled `"What changed on this PC"`.
