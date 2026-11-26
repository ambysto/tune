using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Ambysto.Tune.Core.Journal;
using Ambysto.Tune.Core.Tweaks;

namespace Ambysto.Tune.Core.Startup;

public enum StartupItemSource
{
    CurrentUserRun,
    CurrentUserRunOnce,
    CurrentUserStartupFolder,
    LocalMachineRun,
    LocalMachineWow64Run,
    CommonStartupFolder
}

public enum StartupCapabilityBadge
{
    CanToggleHere,
    InstalledByAdministratorReadOnly
}

public enum StartupOverrideState
{
    Absent,
    Enabled,
    Disabled
}

public sealed record RawStartupEntry(
    string Name,
    StartupItemSource Source,
    string CommandOrPath,
    StartupOverrideState OverrideState,
    byte[]? RawApprovedBytes);

public sealed record StartupItemRow(
    string ItemId,
    string Name,
    StartupItemSource Source,
    StartupCapabilityBadge Badge,
    string OwnerSummary,
    string WhatItDoes,
    string WhatStopsIfTurnedOff,
    TweakRiskLevel Risk,
    string ConsequenceLine,
    string CommandOrPath,
    StartupOverrideState OverrideState,
    bool IsEnabled,
    bool CanToggle,
    string? ActiveJournalEntryId);

public enum StartupToggleOutcome
{
    Applied,
    Restored,
    RefusedReadOnlySource,
    RefusedSystemEntry,
    RefusedUnknownItem,
    RefusedInterruptedEntryPending,
    RefusedUnreadableState,
    RefusedVerificationFailed
}

public sealed record StartupToggleResult(
    StartupToggleOutcome Outcome,
    string ItemId,
    string? JournalEntryId,
    string Message);

public interface IStartupApprovedStore
{
    IReadOnlyList<RawStartupEntry> ReadAllEntries();
    bool TryReadLiveOverride(StartupItemSource source, string name, out StartupOverrideState state, out byte[]? rawBytes);
    bool TryWriteOverride(StartupItemSource source, string name, StartupOverrideState targetState, byte[]? restoreRawBytes, DateTimeOffset nowUtc, out string? errorMessage);
}

public sealed class StartupManager
{
    private readonly IStartupApprovedStore _store;
    private readonly JournalStore _journalStore;
    private readonly Func<DateTimeOffset> _clock;
    private readonly string _osVersionString;

    public StartupManager(
        IStartupApprovedStore store,
        JournalStore journalStore,
        Func<DateTimeOffset>? clock = null,
        string? osVersionString = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(journalStore);
        _store = store;
        _journalStore = journalStore;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _osVersionString = string.IsNullOrWhiteSpace(osVersionString)
            ? Environment.OSVersion.Version.ToString(3)
            : osVersionString;
    }

    public IReadOnlyList<StartupItemRow> ListItems()
    {
        IReadOnlyList<RawStartupEntry> rawEntries = _store.ReadAllEntries();
        var rows = new List<StartupItemRow>(rawEntries.Count);

        foreach (RawStartupEntry raw in rawEntries)
        {
            string itemId = BuildItemId(raw.Source, raw.Name);
            string journalTweakId = BuildJournalTweakId(raw.Source, raw.Name);
            JournalEntry? activeEntry = _journalStore.FindActiveEntryForTweak(journalTweakId);

            bool isUserSource = IsUserToggleableSource(raw.Source);
            bool isSystemEntry = IsProtectedSystemEntry(raw);

            StartupCapabilityBadge badge = isUserSource && !isSystemEntry
                ? StartupCapabilityBadge.CanToggleHere
                : StartupCapabilityBadge.InstalledByAdministratorReadOnly;

            bool canToggle = isUserSource && !isSystemEntry;
            bool isEnabled = raw.OverrideState != StartupOverrideState.Disabled;

            (string ownerSummary, string whatItDoes, string whatStops, TweakRiskLevel risk, string consequence) =
                DescribeEntry(raw, isSystemEntry);

            rows.Add(new StartupItemRow(
                ItemId: itemId,
                Name: raw.Name,
                Source: raw.Source,
                Badge: badge,
                OwnerSummary: ownerSummary,
                WhatItDoes: whatItDoes,
                WhatStopsIfTurnedOff: whatStops,
                Risk: risk,
                ConsequenceLine: consequence,
                CommandOrPath: raw.CommandOrPath,
                OverrideState: raw.OverrideState,
                IsEnabled: isEnabled,
                CanToggle: canToggle,
                ActiveJournalEntryId: activeEntry?.Id));
        }

        return rows;
    }

    public StartupToggleResult ToggleItem(string itemId, bool targetEnabled)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);

        if (_journalStore.GetInterruptedEntries().Count > 0)
        {
            return new StartupToggleResult(
                StartupToggleOutcome.RefusedInterruptedEntryPending,
                itemId,
                null,
                "An interrupted change must be recovered before changing startup items.");
        }

        IReadOnlyList<RawStartupEntry> all = _store.ReadAllEntries();
        RawStartupEntry? raw = all.FirstOrDefault(e =>
            string.Equals(BuildItemId(e.Source, e.Name), itemId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(e.Name, itemId, StringComparison.OrdinalIgnoreCase));

        if (raw is null)
        {
            return new StartupToggleResult(
                StartupToggleOutcome.RefusedUnknownItem,
                itemId,
                null,
                $"Startup item '{itemId}' was not found.");
        }

        string canonicalItemId = BuildItemId(raw.Source, raw.Name);

        if (IsProtectedSystemEntry(raw))
        {
            return new StartupToggleResult(
                StartupToggleOutcome.RefusedSystemEntry,
                canonicalItemId,
                null,
                $"'{raw.Name}' is a Windows security or system tray component and cannot be disabled by Tune.");
        }

        if (!IsUserToggleableSource(raw.Source))
        {
            return new StartupToggleResult(
                StartupToggleOutcome.RefusedReadOnlySource,
                canonicalItemId,
                null,
                $"'{raw.Name}' is registered for all users by an administrator and is read-only in Tune.");
        }

        string journalTweakId = BuildJournalTweakId(raw.Source, raw.Name);
        JournalEntry? activeEntry = _journalStore.FindActiveEntryForTweak(journalTweakId);

        if (activeEntry is not null && activeEntry.Startup is not null)
        {
            bool originalWasEnabled = activeEntry.Startup.OriginalOverride != StartupOverrideState.Disabled;
            if (targetEnabled == originalWasEnabled)
            {
                return RestoreStartupEntry(activeEntry);
            }
        }

        if (!_store.TryReadLiveOverride(raw.Source, raw.Name, out StartupOverrideState liveState, out byte[]? liveBytes))
        {
            return new StartupToggleResult(
                StartupToggleOutcome.RefusedUnreadableState,
                canonicalItemId,
                null,
                $"Could not read current StartupApproved state for '{raw.Name}'.");
        }

        StartupOverrideState targetState = targetEnabled
            ? StartupOverrideState.Enabled
            : StartupOverrideState.Disabled;

        StartupOverrideState capturedOriginalState = activeEntry?.Startup?.OriginalOverride ?? liveState;
        byte[]? capturedOriginalBytes = activeEntry?.Startup is not null
            ? activeEntry.Startup.OriginalApprovedBytes
            : (liveBytes is { Length: > 0 } ? (byte[])liveBytes.Clone() : null);

        string entryId = activeEntry?.Id ?? Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        DateTimeOffset now = _clock();

        var startupRecord = new JournalStartupRecord(
            ItemId: canonicalItemId,
            Name: raw.Name,
            Scope: raw.Source.ToString(),
            CommandOrPath: raw.CommandOrPath,
            OriginalOverride: capturedOriginalState,
            OriginalApprovedBytes: capturedOriginalBytes,
            WrittenOverride: targetState);

        var capturingEntry = new JournalEntry(
            Id: entryId,
            TweakId: journalTweakId,
            Kind: JournalEntryKind.StartupItem,
            Direction: JournalDirection.On,
            ChoiceId: null,
            Failure: null,
            Status: JournalEntryStatus.Capturing,
            AppliedAt: now,
            RestoredAt: null,
            OsVersion: _osVersionString,
            Writes: Array.Empty<JournalWriteRecord>(),
            Startup: startupRecord);

        // Write-ahead step 1: flush Capturing entry to journal BEFORE calling TryWriteOverride.
        if (!_journalStore.TryWriteCapturing(capturingEntry, out string? journalErr))
        {
            return new StartupToggleResult(
                StartupToggleOutcome.RefusedUnreadableState,
                canonicalItemId,
                null,
                journalErr ?? "Failed to write capturing entry to journal.");
        }

        // Step 2: write StartupApproved override.
        if (!_store.TryWriteOverride(raw.Source, raw.Name, targetState, null, now, out string? writeErr))
        {
            _ = _journalStore.TryUpdateEntryStatus(entryId, JournalEntryStatus.Failed, now, writeErr ?? "Failed to write StartupApproved.");
            return new StartupToggleResult(
                StartupToggleOutcome.RefusedVerificationFailed,
                canonicalItemId,
                entryId,
                writeErr ?? $"Failed to update StartupApproved for '{raw.Name}'.");
        }

        // Step 3: verify live override matches targetState.
        if (!_store.TryReadLiveOverride(raw.Source, raw.Name, out StartupOverrideState verifyState, out _) ||
            verifyState != targetState)
        {
            _ = _store.TryWriteOverride(raw.Source, raw.Name, liveState, liveBytes, now, out _);
            const string verifyMsg = "Post-write StartupApproved verification mismatch.";
            _ = _journalStore.TryUpdateEntryStatus(entryId, JournalEntryStatus.Failed, now, verifyMsg);
            return new StartupToggleResult(
                StartupToggleOutcome.RefusedVerificationFailed,
                canonicalItemId,
                entryId,
                verifyMsg);
        }

        // Step 4: mark journal entry Applied.
        _ = _journalStore.TryUpdateEntryStatus(entryId, JournalEntryStatus.Applied, now);

        return new StartupToggleResult(
            StartupToggleOutcome.Applied,
            canonicalItemId,
            entryId,
            targetEnabled ? $"Enabled '{raw.Name}' at sign-in." : $"Disabled '{raw.Name}' at sign-in.");
    }

    public StartupToggleResult RestoreStartupEntry(JournalEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Startup is null)
        {
            return new StartupToggleResult(
                StartupToggleOutcome.RefusedUnknownItem,
                entry.TweakId,
                entry.Id,
                "Journal entry is not a startup item.");
        }

        JournalStartupRecord rec = entry.Startup;
        if (!Enum.TryParse<StartupItemSource>(rec.Scope, ignoreCase: true, out StartupItemSource source))
        {
            return new StartupToggleResult(
                StartupToggleOutcome.RefusedUnknownItem,
                rec.ItemId,
                entry.Id,
                $"Unknown startup source '{rec.Scope}'.");
        }

        DateTimeOffset now = _clock();
        if (!_store.TryWriteOverride(source, rec.Name, rec.OriginalOverride, rec.OriginalApprovedBytes, now, out string? err))
        {
            return new StartupToggleResult(
                StartupToggleOutcome.RefusedVerificationFailed,
                rec.ItemId,
                entry.Id,
                err ?? $"Failed to restore StartupApproved for '{rec.Name}'.");
        }

        _ = _journalStore.TryUpdateEntryStatus(entry.Id, JournalEntryStatus.Restored, now);
        return new StartupToggleResult(
            StartupToggleOutcome.Restored,
            rec.ItemId,
            entry.Id,
            $"Restored '{rec.Name}' to its original startup setting.");
    }

    internal static string BuildItemId(StartupItemSource source, string name) =>
        $"{source}:{name}";

    internal static string BuildJournalTweakId(StartupItemSource source, string name) =>
        $"startup:{source}:{name}";

    private static bool IsUserToggleableSource(StartupItemSource source) =>
        source is StartupItemSource.CurrentUserRun
            or StartupItemSource.CurrentUserRunOnce
            or StartupItemSource.CurrentUserStartupFolder;

    private static bool IsProtectedSystemEntry(RawStartupEntry raw)
    {
        return raw.Name.Contains("SecurityHealth", StringComparison.OrdinalIgnoreCase) ||
               raw.CommandOrPath.Contains("SecurityHealthSystray", StringComparison.OrdinalIgnoreCase) ||
               raw.CommandOrPath.Contains("Windows Defender", StringComparison.OrdinalIgnoreCase);
    }

    private static (string OwnerSummary, string WhatItDoes, string WhatStops, TweakRiskLevel Risk, string ConsequenceLine)
        DescribeEntry(RawStartupEntry raw, bool isSystemEntry)
    {
        if (isSystemEntry)
        {
            return (
                "Microsoft Windows Security",
                "Displays the Windows Security shield icon and notifications in the system tray.",
                "Protected Windows security entry — Tune never disables security components.",
                TweakRiskLevel.Low,
                "Read-only system security component.");
        }

        bool isUpdater =
            raw.Name.Contains("Update", StringComparison.OrdinalIgnoreCase) ||
            raw.CommandOrPath.Contains("Update", StringComparison.OrdinalIgnoreCase) ||
            raw.CommandOrPath.Contains("Squirrel", StringComparison.OrdinalIgnoreCase);

        if (isUpdater)
        {
            return (
                "Background software updater",
                "Checks for and installs background updates for its parent application after you sign in.",
                "Automatic background update checks pause until you open the application manually.",
                TweakRiskLevel.Medium,
                "Turning off an updater can delay security fixes for that app until you launch it yourself.");
        }

        if (raw.Name.Contains("OneDrive", StringComparison.OrdinalIgnoreCase) ||
            raw.CommandOrPath.Contains("OneDrive", StringComparison.OrdinalIgnoreCase))
        {
            return (
                "Microsoft OneDrive",
                "Starts OneDrive cloud folder sync in the background when you sign in.",
                "Files in your OneDrive folder will not sync to the cloud until you open OneDrive manually.",
                TweakRiskLevel.Low,
                "Safe to turn off if you do not use OneDrive sync or prefer starting it manually.");
        }

        return (
            raw.Source is StartupItemSource.LocalMachineRun or StartupItemSource.LocalMachineWow64Run or StartupItemSource.CommonStartupFolder
                ? "Installed for all users on this PC"
                : "Current user startup app",
            $"Launches '{raw.Name}' automatically when you sign in to Windows.",
            $"'{raw.Name}' will not start automatically at sign-in; you can still open it from Start whenever needed.",
            TweakRiskLevel.Low,
            "Safe to turn off; the app and its shortcut remain installed.");
    }
}
