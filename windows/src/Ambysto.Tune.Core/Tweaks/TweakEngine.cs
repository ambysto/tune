using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Principal;
using Ambysto.Kit.Safety;
using Ambysto.Tune.Core.Journal;
using Ambysto.Tune.Core.Registry;
using Ambysto.Tune.Core.Startup;

namespace Ambysto.Tune.Core.Tweaks;

public sealed class TweakEngine
{
    private readonly IPreferenceStore _preferenceStore;
    private readonly JournalStore _journalStore;
    private readonly Func<bool> _isElevatedProvider;
    private readonly Func<DateTimeOffset> _clock;
    private readonly string _osVersionString;
    private readonly bool _dryRun;

    public TweakEngine(
        IPreferenceStore preferenceStore,
        JournalStore journalStore,
        Func<bool>? isElevatedProvider = null,
        Func<DateTimeOffset>? clock = null,
        string? osVersionString = null,
        bool dryRun = false)
    {
        ArgumentNullException.ThrowIfNull(preferenceStore);
        ArgumentNullException.ThrowIfNull(journalStore);
        _preferenceStore = preferenceStore;
        _journalStore = journalStore;
        _isElevatedProvider = isElevatedProvider ?? DefaultIsElevated;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _osVersionString = string.IsNullOrWhiteSpace(osVersionString)
            ? Environment.OSVersion.Version.ToString(3)
            : osVersionString;
        _dryRun = dryRun;
    }

    public IStartupApprovedStore? StartupApprovedStore { get; set; }

    public IReadOnlyList<JournalEntry> DetectInterruptedEntries() =>
        _journalStore.GetInterruptedEntries();

    public TweakOperationResult RecoverInterruptedEntry(string entryId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entryId);

        if (_isElevatedProvider())
        {
            return new TweakOperationResult(
                TweakOperationStatus.RefusedElevatedProcess,
                entryId,
                entryId,
                TweakEffectClass.Immediate,
                "Tune refuses to run as Administrator.");
        }

        if (_journalStore.IsRefusedNewerFormat)
        {
            return new TweakOperationResult(
                TweakOperationStatus.RefusedJournalFormatTooNew,
                entryId,
                entryId,
                TweakEffectClass.Immediate,
                _journalStore.RefusalMessage ?? "Journal format is newer than supported.");
        }

        JournalEntry? entry = _journalStore.FindEntryById(entryId);
        if (entry is null || entry.Status != JournalEntryStatus.Capturing)
        {
            return new TweakOperationResult(
                TweakOperationStatus.RefusedNothingToRestore,
                entryId,
                entryId,
                TweakEffectClass.Immediate,
                $"No interrupted journal entry '{entryId}' found.");
        }

        DateTimeOffset now = _clock();

        if (entry.Kind == JournalEntryKind.StartupItem && entry.Startup is not null)
        {
            if (StartupApprovedStore is not null &&
                Enum.TryParse<StartupItemSource>(entry.Startup.Scope, ignoreCase: true, out StartupItemSource source))
            {
                _ = StartupApprovedStore.TryWriteOverride(
                    source,
                    entry.Startup.Name,
                    entry.Startup.OriginalOverride,
                    entry.Startup.OriginalApprovedBytes,
                    now,
                    out _);
            }

            _ = _journalStore.TryUpdateEntryStatus(entry.Id, JournalEntryStatus.Restored, now);
            return new TweakOperationResult(
                TweakOperationStatus.Restored,
                entry.TweakId,
                entry.Id,
                TweakEffectClass.NextAppLaunch,
                $"Recovered interrupted startup item '{entry.Startup.Name}'.");
        }

        for (int i = entry.Writes.Count - 1; i >= 0; i--)
        {
            JournalWriteRecord write = entry.Writes[i];
            if (write.Original.Absent || write.Original.Value is null)
            {
                _ = _preferenceStore.TryDeleteExact(write.Domain, write.Key, out _);
            }
            else
            {
                _ = _preferenceStore.TryWriteExact(write.Domain, write.Key, write.Original.Value, out _);
            }

            _preferenceStore.Flush(write.Domain);
        }

        _ = _journalStore.TryUpdateEntryStatus(entry.Id, JournalEntryStatus.Restored, now);

        TweakEffectClass effect = TweakCatalog.ById.TryGetValue(entry.TweakId, out TweakDefinition? def)
            ? def.Effect
            : TweakEffectClass.Immediate;

        return new TweakOperationResult(
            TweakOperationStatus.Restored,
            entry.TweakId,
            entry.Id,
            effect,
            $"Recovered interrupted change for '{entry.TweakId}'.");
    }

    public IReadOnlyList<TweakStateSnapshot> EvaluateAllStates(int currentOsBuild = 26100)
    {
        var list = new List<TweakStateSnapshot>(TweakCatalog.All.Count);
        foreach (TweakDefinition def in TweakCatalog.All)
        {
            if ((def.MinOsBuild.HasValue && currentOsBuild < def.MinOsBuild.Value) ||
                (def.MaxOsBuild.HasValue && currentOsBuild > def.MaxOsBuild.Value))
            {
                continue;
            }

            list.Add(EvaluateState(def.Id));
        }

        return list;
    }

    public TweakStateSnapshot EvaluateState(string tweakId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tweakId);
        if (!TweakCatalog.ById.TryGetValue(tweakId, out TweakDefinition? def))
        {
            throw new ArgumentException($"Unknown tweak ID '{tweakId}'.", nameof(tweakId));
        }

        JournalEntry? activeEntry = _journalStore.FindActiveEntryForTweak(def.Id);

        if (_preferenceStore.IsManagedByPolicy(def, out string? policyDesc))
        {
            return new TweakStateSnapshot(
                def,
                TweakVisualState.ManagedByPolicy,
                IsSwitchOn: false,
                IsInteractive: false,
                SelectedChoiceId: null,
                CustomChoiceDisplay: null,
                CurrentFolderValue: null,
                StatusBadgeText: policyDesc ?? "Managed by your organization",
                ActiveJournalEntryId: activeEntry?.Id);
        }

        foreach (TweakWriteSpec write in def.Writes)
        {
            if (_preferenceStore.HasMachineScopeOverride(write.Domain, write.Key, out string? machineDesc))
            {
                return new TweakStateSnapshot(
                    def,
                    TweakVisualState.SetPerMachine,
                    IsSwitchOn: false,
                    IsInteractive: false,
                    SelectedChoiceId: null,
                    CustomChoiceDisplay: null,
                    CurrentFolderValue: null,
                    StatusBadgeText: machineDesc ?? "Set for all users on this PC",
                    ActiveJournalEntryId: activeEntry?.Id);
            }
        }

        var reads = new PreferenceReadResult[def.Writes.Count];
        for (int i = 0; i < def.Writes.Count; i++)
        {
            TweakWriteSpec write = def.Writes[i];
            PreferenceReadResult read = _preferenceStore.ReadExact(write.Domain, write.Key);
            reads[i] = read;

            if (read.Status is PreferenceReadStatus.UnreadableError or PreferenceReadStatus.UnsupportedValueType)
            {
                return new TweakStateSnapshot(
                    def,
                    TweakVisualState.Off,
                    IsSwitchOn: false,
                    IsInteractive: false,
                    SelectedChoiceId: null,
                    CustomChoiceDisplay: null,
                    CurrentFolderValue: null,
                    StatusBadgeText: read.ErrorMessage ?? "Cannot read current registry value",
                    ActiveJournalEntryId: activeEntry?.Id);
            }
        }

        if (def.IsFolderPicker)
        {
            return EvaluateFolderState(def, reads, activeEntry);
        }

        if (def.IsChoice)
        {
            return EvaluateChoiceState(def, reads, activeEntry);
        }

        return EvaluateBooleanState(def, reads, activeEntry);
    }

    public IReadOnlyList<DriftedEntryInfo> CheckDrift()
    {
        var drifted = new List<DriftedEntryInfo>();
        IReadOnlyList<JournalEntry> activeEntries = _journalStore.GetActiveEntriesNewestFirst();

        foreach (JournalEntry entry in activeEntries)
        {
            if (entry.Kind != JournalEntryKind.Preference)
            {
                continue;
            }

            foreach (JournalWriteRecord write in entry.Writes)
            {
                PreferenceReadResult liveRead = _preferenceStore.ReadExact(write.Domain, write.Key);
                if (!MatchesWrittenRecord(write.Written, liveRead))
                {
                    JournalValueRecord currentRecord = liveRead.Status == PreferenceReadStatus.Present && liveRead.Value is not null
                        ? JournalValueRecord.FromPresent(liveRead.Value)
                        : JournalValueRecord.AbsentValue;

                    drifted.Add(new DriftedEntryInfo(
                        entry,
                        write.Domain,
                        write.Key,
                        write.Original,
                        write.Written,
                        currentRecord));
                    break;
                }
            }
        }

        return drifted;
    }

    public TweakOperationResult ApplyToggleOn(string tweakId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tweakId);

        if (TryCheckCommonPreconditions(tweakId, out TweakDefinition? def, out TweakOperationResult? preconditionFailure))
        {
            return preconditionFailure!;
        }

        JournalEntry? activeEntry = _journalStore.FindActiveEntryForTweak(def!.Id);
        if (activeEntry is not null && activeEntry.Direction == JournalDirection.ResetToDefault)
        {
            return RestoreEntry(activeEntry.Id, allowOverwriteDrift: true);
        }

        var targetValues = def.Writes.Select(w => (TypedTweakValue?)w.TargetValue).ToList();
        return ApplyPreferenceMutation(def, JournalDirection.On, choiceId: null, targetValues, activeEntry);
    }

    public TweakOperationResult ApplyToggleOff(string tweakId, bool allowOverwriteDrift = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tweakId);

        if (TryCheckCommonPreconditions(tweakId, out TweakDefinition? def, out TweakOperationResult? preconditionFailure))
        {
            return preconditionFailure!;
        }

        JournalEntry? activeEntry = _journalStore.FindActiveEntryForTweak(def!.Id);
        if (activeEntry is not null)
        {
            return RestoreEntry(activeEntry.Id, allowOverwriteDrift);
        }

        TweakStateSnapshot currentState = EvaluateState(def.Id);
        if (currentState.State == TweakVisualState.SetBeforeTune)
        {
            var absentTargets = def.Writes.Select(_ => (TypedTweakValue?)null).ToList();
            return ApplyPreferenceMutation(def, JournalDirection.ResetToDefault, choiceId: null, absentTargets, existingActiveEntry: null);
        }

        return new TweakOperationResult(
            TweakOperationStatus.Restored,
            def.Id,
            null,
            def.Effect,
            $"'{def.Title}' is already off.");
    }

    public TweakOperationResult ApplyChoice(string tweakId, string? choiceId, bool allowOverwriteDrift = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tweakId);

        if (TryCheckCommonPreconditions(tweakId, out TweakDefinition? def, out TweakOperationResult? preconditionFailure))
        {
            return preconditionFailure!;
        }

        if (!def!.IsChoice || def.Choices is null || def.Choices.Count == 0)
        {
            return new TweakOperationResult(
                TweakOperationStatus.RefusedInvalidChoiceOrFolder,
                def.Id,
                null,
                def.Effect,
                $"Tweak '{def.Id}' is not a choice tweak.");
        }

        JournalEntry? activeEntry = _journalStore.FindActiveEntryForTweak(def.Id);

        if (string.IsNullOrWhiteSpace(choiceId))
        {
            if (activeEntry is not null)
            {
                return RestoreEntry(activeEntry.Id, allowOverwriteDrift);
            }

            TweakStateSnapshot snapshot = EvaluateState(def.Id);
            if (snapshot.State == TweakVisualState.SetBeforeTune)
            {
                var absentTargets = def.Writes.Select(_ => (TypedTweakValue?)null).ToList();
                return ApplyPreferenceMutation(def, JournalDirection.ResetToDefault, choiceId: null, absentTargets, existingActiveEntry: null);
            }

            return new TweakOperationResult(
                TweakOperationStatus.Restored,
                def.Id,
                null,
                def.Effect,
                $"'{def.Title}' is already at Windows default.");
        }

        TweakChoiceOption? selected = def.Choices.FirstOrDefault(c => string.Equals(c.ChoiceId, choiceId, StringComparison.Ordinal));
        if (selected is null || selected.TargetValues.Count != def.Writes.Count)
        {
            return new TweakOperationResult(
                TweakOperationStatus.RefusedInvalidChoiceOrFolder,
                def.Id,
                null,
                def.Effect,
                $"Unknown choice '{choiceId}' for tweak '{def.Id}'.");
        }

        var targets = selected.TargetValues.Select(v => (TypedTweakValue?)v).ToList();
        return ApplyPreferenceMutation(def, JournalDirection.On, selected.ChoiceId, targets, activeEntry);
    }

    public TweakOperationResult ApplyFolder(string tweakId, string? folderPath, bool allowOverwriteDrift = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tweakId);

        if (TryCheckCommonPreconditions(tweakId, out TweakDefinition? def, out TweakOperationResult? preconditionFailure))
        {
            return preconditionFailure!;
        }

        if (!def!.IsFolderPicker)
        {
            return new TweakOperationResult(
                TweakOperationStatus.RefusedInvalidChoiceOrFolder,
                def.Id,
                null,
                def.Effect,
                $"Tweak '{def.Id}' is not a folder picker tweak.");
        }

        JournalEntry? activeEntry = _journalStore.FindActiveEntryForTweak(def.Id);

        if (string.IsNullOrWhiteSpace(folderPath))
        {
            if (activeEntry is not null)
            {
                return RestoreEntry(activeEntry.Id, allowOverwriteDrift);
            }

            return new TweakOperationResult(
                TweakOperationStatus.Restored,
                def.Id,
                null,
                def.Effect,
                $"'{def.Title}' is already at its default folder.");
        }

        if (File.Exists(folderPath) || !Directory.Exists(folderPath))
        {
            return new TweakOperationResult(
                TweakOperationStatus.RefusedInvalidChoiceOrFolder,
                def.Id,
                null,
                def.Effect,
                $"Target folder '{folderPath}' does not exist or is a file.");
        }

        var facts = FileFacts.Read(folderPath);
        if (!facts.Succeeded || facts.IsCloudNotOpened)
        {
            return new TweakOperationResult(
                TweakOperationStatus.RefusedInvalidChoiceOrFolder,
                def.Id,
                null,
                def.Effect,
                $"Target folder '{folderPath}' is unreadable or an unopened cloud placeholder.");
        }

        var targets = def.Writes.Select(_ => (TypedTweakValue?)TypedTweakValue.FromString(folderPath)).ToList();
        return ApplyPreferenceMutation(def, JournalDirection.On, choiceId: null, targets, activeEntry);
    }

    public TweakOperationResult RestoreEntry(string entryId, bool allowOverwriteDrift = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entryId);

        if (_isElevatedProvider())
        {
            return new TweakOperationResult(
                TweakOperationStatus.RefusedElevatedProcess,
                entryId,
                entryId,
                TweakEffectClass.Immediate,
                "Tune refuses to run as Administrator.");
        }

        if (_journalStore.IsRefusedNewerFormat)
        {
            return new TweakOperationResult(
                TweakOperationStatus.RefusedJournalFormatTooNew,
                entryId,
                entryId,
                TweakEffectClass.Immediate,
                _journalStore.RefusalMessage ?? "Journal format is newer than supported.");
        }

        if (_journalStore.GetInterruptedEntries().Count > 0)
        {
            return new TweakOperationResult(
                TweakOperationStatus.RefusedNothingToRestore,
                entryId,
                entryId,
                TweakEffectClass.Immediate,
                "An interrupted change must be recovered before making or restoring other changes.");
        }

        JournalEntry? entry = _journalStore.FindEntryById(entryId);
        if (entry is null || entry.Status != JournalEntryStatus.Applied)
        {
            return new TweakOperationResult(
                TweakOperationStatus.RefusedNothingToRestore,
                entryId,
                entryId,
                TweakEffectClass.Immediate,
                $"Active journal entry '{entryId}' was not found.");
        }

        if (entry.Kind == JournalEntryKind.StartupItem && entry.Startup is not null)
        {
            return RestoreStartupJournalEntry(entry);
        }

        TweakEffectClass effectClass = TweakCatalog.ById.TryGetValue(entry.TweakId, out TweakDefinition? def)
            ? def.Effect
            : TweakEffectClass.Immediate;

        if (!allowOverwriteDrift)
        {
            foreach (JournalWriteRecord write in entry.Writes)
            {
                PreferenceReadResult liveRead = _preferenceStore.ReadExact(write.Domain, write.Key);
                if (!MatchesWrittenRecord(write.Written, liveRead))
                {
                    JournalValueRecord currentRecord = liveRead.Status == PreferenceReadStatus.Present && liveRead.Value is not null
                        ? JournalValueRecord.FromPresent(liveRead.Value)
                        : JournalValueRecord.AbsentValue;

                    var driftInfo = new DriftedEntryInfo(
                        entry,
                        write.Domain,
                        write.Key,
                        write.Original,
                        write.Written,
                        currentRecord);

                    return new TweakOperationResult(
                        TweakOperationStatus.DriftConfirmationRequired,
                        entry.TweakId,
                        entry.Id,
                        effectClass,
                        $"'{entry.TweakId}' was changed outside Tune since it was applied. Confirmation required to overwrite.",
                        driftInfo);
                }
            }
        }

        if (_dryRun)
        {
            Console.WriteLine($"[DRY-RUN] Would restore journal entry {entry.Id} ({entry.TweakId})");
            return new TweakOperationResult(
                TweakOperationStatus.Restored,
                entry.TweakId,
                entry.Id,
                effectClass,
                $"Dry-run: would restore '{entry.TweakId}'.");
        }

        for (int i = entry.Writes.Count - 1; i >= 0; i--)
        {
            JournalWriteRecord write = entry.Writes[i];
            if (write.Original.Absent || write.Original.Value is null)
            {
                if (!_preferenceStore.TryDeleteExact(write.Domain, write.Key, out string? delErr))
                {
                    return new TweakOperationResult(
                        TweakOperationStatus.RefusedNotAllowedDomainOrKey,
                        entry.TweakId,
                        entry.Id,
                        effectClass,
                        delErr ?? $"Failed to delete registry value {write.Domain}\\{write.Key}.");
                }
            }
            else
            {
                if (!_preferenceStore.TryWriteExact(write.Domain, write.Key, write.Original.Value, out string? writeErr))
                {
                    return new TweakOperationResult(
                        TweakOperationStatus.RefusedNotAllowedDomainOrKey,
                        entry.TweakId,
                        entry.Id,
                        effectClass,
                        writeErr ?? $"Failed to restore registry value {write.Domain}\\{write.Key}.");
                }
            }

            _preferenceStore.Flush(write.Domain);

            PreferenceReadResult verifyRead = _preferenceStore.ReadExact(write.Domain, write.Key);
            if (!MatchesWrittenRecord(write.Original, verifyRead))
            {
                return new TweakOperationResult(
                    TweakOperationStatus.RefusedVerificationMismatch,
                    entry.TweakId,
                    entry.Id,
                    effectClass,
                    $"Post-restore verification failed for {write.Domain}\\{write.Key}.");
            }
        }

        _ = _journalStore.TryUpdateEntryStatus(entry.Id, JournalEntryStatus.Restored, _clock());

        return new TweakOperationResult(
            TweakOperationStatus.Restored,
            entry.TweakId,
            entry.Id,
            effectClass,
            $"Restored '{entry.TweakId}' to its original setting.");
    }

    public RestoreAllReport RestoreAll(IReadOnlySet<string>? confirmedDriftedEntryIds = null, bool skipDriftedEntries = false)
    {
        IReadOnlyList<DriftedEntryInfo> drifted = CheckDrift();
        var unconfirmedDrifted = drifted
            .Where(d => confirmedDriftedEntryIds is null || !confirmedDriftedEntryIds.Contains(d.Entry.Id))
            .ToList();

        if (unconfirmedDrifted.Count > 0 && !skipDriftedEntries)
        {
            return new RestoreAllReport(
                RequiresDriftConfirmation: true,
                DriftedEntries: unconfirmedDrifted,
                Results: Array.Empty<TweakOperationResult>(),
                PendingRelaunchEffects: new HashSet<TweakEffectClass>());
        }

        var driftedIds = new HashSet<string>(drifted.Select(d => d.Entry.Id), StringComparer.Ordinal);
        IReadOnlyList<JournalEntry> activeNewestFirst = _journalStore.GetActiveEntriesNewestFirst();

        var results = new List<TweakOperationResult>(activeNewestFirst.Count);
        var relaunchEffects = new HashSet<TweakEffectClass>();

        foreach (JournalEntry entry in activeNewestFirst)
        {
            bool isDrifted = driftedIds.Contains(entry.Id);
            if (isDrifted && skipDriftedEntries && (confirmedDriftedEntryIds is null || !confirmedDriftedEntryIds.Contains(entry.Id)))
            {
                continue;
            }

            bool allowOverwrite = !isDrifted || (confirmedDriftedEntryIds is not null && confirmedDriftedEntryIds.Contains(entry.Id));
            TweakOperationResult res = RestoreEntry(entry.Id, allowOverwriteDrift: allowOverwrite);
            results.Add(res);

            if (res.Status == TweakOperationStatus.Restored &&
                res.PendingRelaunchEffect is TweakEffectClass eff &&
                eff != TweakEffectClass.Immediate)
            {
                relaunchEffects.Add(eff);
            }
        }

        return new RestoreAllReport(
            RequiresDriftConfirmation: false,
            DriftedEntries: drifted,
            Results: results,
            PendingRelaunchEffects: relaunchEffects);
    }

    private TweakOperationResult RestoreStartupJournalEntry(JournalEntry entry)
    {
        JournalStartupRecord startup = entry.Startup!;
        if (_dryRun)
        {
            Console.WriteLine($"[DRY-RUN] Would restore startup item {startup.Name} ({startup.Scope}) to {startup.OriginalOverride}");
            return new TweakOperationResult(
                TweakOperationStatus.Restored,
                entry.TweakId,
                entry.Id,
                TweakEffectClass.NextAppLaunch,
                $"Dry-run: would restore startup item '{startup.Name}'.");
        }

        DateTimeOffset now = _clock();
        if (StartupApprovedStore is not null &&
            Enum.TryParse<StartupItemSource>(startup.Scope, ignoreCase: true, out StartupItemSource source))
        {
            if (!StartupApprovedStore.TryWriteOverride(source, startup.Name, startup.OriginalOverride, startup.OriginalApprovedBytes, now, out string? err))
            {
                return new TweakOperationResult(
                    TweakOperationStatus.RefusedVerificationMismatch,
                    entry.TweakId,
                    entry.Id,
                    TweakEffectClass.NextAppLaunch,
                    err ?? $"Failed to restore startup item '{startup.Name}'.");
            }
        }

        _ = _journalStore.TryUpdateEntryStatus(entry.Id, JournalEntryStatus.Restored, now);

        return new TweakOperationResult(
            TweakOperationStatus.Restored,
            entry.TweakId,
            entry.Id,
            TweakEffectClass.NextAppLaunch,
            $"Restored startup item '{startup.Name}'.");
    }

    private bool TryCheckCommonPreconditions(
        string tweakId,
        out TweakDefinition? definition,
        out TweakOperationResult? failureResult)
    {
        definition = null;
        failureResult = null;

        if (_isElevatedProvider())
        {
            failureResult = new TweakOperationResult(
                TweakOperationStatus.RefusedElevatedProcess,
                tweakId,
                null,
                TweakEffectClass.Immediate,
                "Tune refuses to run as Administrator.");
            return true;
        }

        if (_journalStore.IsRefusedNewerFormat)
        {
            failureResult = new TweakOperationResult(
                TweakOperationStatus.RefusedJournalFormatTooNew,
                tweakId,
                null,
                TweakEffectClass.Immediate,
                _journalStore.RefusalMessage ?? "Journal format is newer than supported.");
            return true;
        }

        if (_journalStore.GetInterruptedEntries().Count > 0)
        {
            failureResult = new TweakOperationResult(
                TweakOperationStatus.RefusedNothingToRestore,
                tweakId,
                null,
                TweakEffectClass.Immediate,
                "An interrupted change must be recovered before applying new changes.");
            return true;
        }

        if (!TweakCatalog.ById.TryGetValue(tweakId, out definition))
        {
            failureResult = new TweakOperationResult(
                TweakOperationStatus.RefusedUnknownTweak,
                tweakId,
                null,
                TweakEffectClass.Immediate,
                $"Unknown tweak '{tweakId}'.");
            return true;
        }

        if (_preferenceStore.IsManagedByPolicy(definition, out string? policyDesc))
        {
            failureResult = new TweakOperationResult(
                TweakOperationStatus.RefusedManagedByPolicy,
                definition.Id,
                null,
                definition.Effect,
                policyDesc ?? $"'{definition.Title}' is managed by Group Policy.");
            return true;
        }

        foreach (TweakWriteSpec write in definition.Writes)
        {
            if (_preferenceStore.HasMachineScopeOverride(write.Domain, write.Key, out string? machineDesc))
            {
                failureResult = new TweakOperationResult(
                    TweakOperationStatus.RefusedSetPerMachine,
                    definition.Id,
                    null,
                    definition.Effect,
                    machineDesc ?? $"'{definition.Title}' is overridden at machine scope.");
                return true;
            }
        }

        return false;
    }

    private TweakOperationResult ApplyPreferenceMutation(
        TweakDefinition def,
        JournalDirection direction,
        string? choiceId,
        List<TypedTweakValue?> targetValues,
        JournalEntry? existingActiveEntry)
    {
        var liveOriginals = new JournalValueRecord[def.Writes.Count];
        for (int i = 0; i < def.Writes.Count; i++)
        {
            TweakWriteSpec spec = def.Writes[i];
            PreferenceReadResult read = _preferenceStore.ReadExact(spec.Domain, spec.Key);
            if (read.Status == PreferenceReadStatus.UnreadableError)
            {
                return new TweakOperationResult(
                    TweakOperationStatus.RefusedUnreadableOriginal,
                    def.Id,
                    null,
                    def.Effect,
                    read.ErrorMessage ?? $"Could not read current value of {spec.Domain}\\{spec.Key}.");
            }

            if (read.Status == PreferenceReadStatus.UnsupportedValueType)
            {
                return new TweakOperationResult(
                    TweakOperationStatus.RefusedUnsupportedValueType,
                    def.Id,
                    null,
                    def.Effect,
                    read.ErrorMessage ?? $"Unsupported registry value type {read.RawKindName ?? "unknown"} at {spec.Domain}\\{spec.Key}.");
            }

            liveOriginals[i] = read.Status == PreferenceReadStatus.Present && read.Value is not null
                ? JournalValueRecord.FromPresent(read.Value)
                : JournalValueRecord.AbsentValue;
        }

        var writeRecords = new List<JournalWriteRecord>(def.Writes.Count);
        for (int i = 0; i < def.Writes.Count; i++)
        {
            TweakWriteSpec spec = def.Writes[i];
            // If an active entry already exists for this tweak (e.g., switching between choices), preserve its captured Original!
            JournalValueRecord capturedOriginal = existingActiveEntry is not null && i < existingActiveEntry.Writes.Count
                ? existingActiveEntry.Writes[i].Original
                : liveOriginals[i];

            TypedTweakValue? targetVal = targetValues[i];
            JournalValueRecord writtenRecord = targetVal is not null
                ? JournalValueRecord.FromPresent(targetVal)
                : JournalValueRecord.AbsentValue;

            writeRecords.Add(new JournalWriteRecord(spec.Domain, spec.Key, capturedOriginal, writtenRecord));
        }

        if (_dryRun)
        {
            Console.WriteLine($"[DRY-RUN] Would apply {def.Id} ({direction})");
            return new TweakOperationResult(
                TweakOperationStatus.Applied,
                def.Id,
                null,
                def.Effect,
                $"Dry-run: would apply '{def.Title}'.");
        }

        string entryId = existingActiveEntry?.Id ?? Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        DateTimeOffset now = _clock();

        var capturingEntry = new JournalEntry(
            Id: entryId,
            TweakId: def.Id,
            Kind: JournalEntryKind.Preference,
            Direction: direction,
            ChoiceId: choiceId,
            Failure: null,
            Status: JournalEntryStatus.Capturing,
            AppliedAt: now,
            RestoredAt: null,
            OsVersion: _osVersionString,
            Writes: writeRecords);

        // Write-ahead step 1: flush Capturing entry to journal BEFORE touching the preference store.
        if (!_journalStore.TryWriteCapturing(capturingEntry, out string? journalErr))
        {
            return new TweakOperationResult(
                TweakOperationStatus.RefusedUnreadableOriginal,
                def.Id,
                null,
                def.Effect,
                journalErr ?? "Failed to write capturing entry to journal.");
        }

        // Step 2: write or delete each target key in the preference store and flush.
        for (int i = 0; i < def.Writes.Count; i++)
        {
            TweakWriteSpec spec = def.Writes[i];
            TypedTweakValue? targetVal = targetValues[i];

            bool ok;
            string? storeErr;
            if (targetVal is null)
            {
                ok = _preferenceStore.TryDeleteExact(spec.Domain, spec.Key, out storeErr);
            }
            else
            {
                ok = _preferenceStore.TryWriteExact(spec.Domain, spec.Key, targetVal, out storeErr);
            }

            if (!ok)
            {
                RollbackWrites(def.Writes, liveOriginals, i);
                _ = _journalStore.TryUpdateEntryStatus(entryId, JournalEntryStatus.Failed, now, storeErr ?? "Store write failed.");
                return new TweakOperationResult(
                    TweakOperationStatus.RefusedNotAllowedDomainOrKey,
                    def.Id,
                    entryId,
                    def.Effect,
                    storeErr ?? $"Failed to write {spec.Domain}\\{spec.Key}.");
            }

            _preferenceStore.Flush(spec.Domain);
        }

        // Step 3: read back every written key and verify exact match; rollback to liveOriginals on mismatch.
        for (int i = 0; i < def.Writes.Count; i++)
        {
            TweakWriteSpec spec = def.Writes[i];
            JournalValueRecord expectedWritten = writeRecords[i].Written;
            PreferenceReadResult verifyRead = _preferenceStore.ReadExact(spec.Domain, spec.Key);

            if (!MatchesWrittenRecord(expectedWritten, verifyRead))
            {
                RollbackWrites(def.Writes, liveOriginals, def.Writes.Count - 1);
                string mismatchMsg = $"Post-write verification mismatch for {spec.Domain}\\{spec.Key}.";
                _ = _journalStore.TryUpdateEntryStatus(entryId, JournalEntryStatus.Failed, now, mismatchMsg);
                return new TweakOperationResult(
                    TweakOperationStatus.RefusedVerificationMismatch,
                    def.Id,
                    entryId,
                    def.Effect,
                    mismatchMsg);
            }
        }

        // Step 4: mark journal entry Applied and regenerate restore.ps1.
        _ = _journalStore.TryUpdateEntryStatus(entryId, JournalEntryStatus.Applied, now);

        return new TweakOperationResult(
            TweakOperationStatus.Applied,
            def.Id,
            entryId,
            def.Effect,
            $"Applied '{def.Title}'.");
    }

    private void RollbackWrites(IReadOnlyList<TweakWriteSpec> specs, JournalValueRecord[] originals, int maxIndexInclusive)
    {
        for (int i = maxIndexInclusive; i >= 0; i--)
        {
            TweakWriteSpec spec = specs[i];
            JournalValueRecord orig = originals[i];
            if (orig.Absent || orig.Value is null)
            {
                _ = _preferenceStore.TryDeleteExact(spec.Domain, spec.Key, out _);
            }
            else
            {
                _ = _preferenceStore.TryWriteExact(spec.Domain, spec.Key, orig.Value, out _);
            }

            _preferenceStore.Flush(spec.Domain);
        }
    }

    private static TweakStateSnapshot EvaluateFolderState(
        TweakDefinition def,
        PreferenceReadResult[] reads,
        JournalEntry? activeEntry)
    {
        string? currentFolder = reads[0].Status == PreferenceReadStatus.Present && reads[0].Value?.StringValue is string str
            ? str
            : def.Writes[0].SystemDefaultValue?.StringValue;

        if (activeEntry is not null)
        {
            bool matchesWritten = MatchesAllJournalWritten(activeEntry, reads);
            return new TweakStateSnapshot(
                def,
                matchesWritten ? TweakVisualState.OnByTune : TweakVisualState.ChangedOutsideTune,
                IsSwitchOn: true,
                IsInteractive: true,
                SelectedChoiceId: null,
                CustomChoiceDisplay: null,
                CurrentFolderValue: currentFolder,
                StatusBadgeText: matchesWritten ? "Applied by Tune" : "Changed outside Tune",
                ActiveJournalEntryId: activeEntry.Id);
        }

        if (reads[0].Status == PreferenceReadStatus.Present && reads[0].Value is not null)
        {
            return new TweakStateSnapshot(
                def,
                TweakVisualState.SetBeforeTune,
                IsSwitchOn: true,
                IsInteractive: true,
                SelectedChoiceId: null,
                CustomChoiceDisplay: null,
                CurrentFolderValue: currentFolder,
                StatusBadgeText: "Set before Tune",
                ActiveJournalEntryId: null);
        }

        return new TweakStateSnapshot(
            def,
            TweakVisualState.Off,
            IsSwitchOn: false,
            IsInteractive: true,
            SelectedChoiceId: null,
            CustomChoiceDisplay: null,
            CurrentFolderValue: currentFolder,
            StatusBadgeText: null,
            ActiveJournalEntryId: null);
    }

    private static TweakStateSnapshot EvaluateChoiceState(
        TweakDefinition def,
        PreferenceReadResult[] reads,
        JournalEntry? activeEntry)
    {
        string? matchedChoiceId = null;
        string? customDisplay = null;

        bool anyPresent = reads.Any(r => r.Status == PreferenceReadStatus.Present);
        if (anyPresent && def.Choices is not null)
        {
            foreach (TweakChoiceOption option in def.Choices)
            {
                if (option.TargetValues.Count != reads.Length)
                {
                    continue;
                }

                bool allMatch = true;
                for (int i = 0; i < reads.Length; i++)
                {
                    if (reads[i].Status != PreferenceReadStatus.Present || !option.TargetValues[i].ValueEquals(reads[i].Value))
                    {
                        allMatch = false;
                        break;
                    }
                }

                if (allMatch)
                {
                    matchedChoiceId = option.ChoiceId;
                    break;
                }
            }

            if (matchedChoiceId is null && reads[0].Status == PreferenceReadStatus.Present && reads[0].Value is { } presentVal)
            {
                customDisplay = $"Custom: {presentVal.FormatDisplay()}";
            }
        }

        if (activeEntry is not null)
        {
            bool matchesWritten = MatchesAllJournalWritten(activeEntry, reads);
            if (!matchesWritten)
            {
                return new TweakStateSnapshot(
                    def,
                    TweakVisualState.ChangedOutsideTune,
                    IsSwitchOn: true,
                    IsInteractive: true,
                    SelectedChoiceId: matchedChoiceId,
                    CustomChoiceDisplay: customDisplay,
                    CurrentFolderValue: null,
                    StatusBadgeText: "Changed outside Tune",
                    ActiveJournalEntryId: activeEntry.Id);
            }

            if (activeEntry.Direction == JournalDirection.ResetToDefault)
            {
                return new TweakStateSnapshot(
                    def,
                    TweakVisualState.Off,
                    IsSwitchOn: false,
                    IsInteractive: true,
                    SelectedChoiceId: matchedChoiceId,
                    CustomChoiceDisplay: customDisplay,
                    CurrentFolderValue: null,
                    StatusBadgeText: "Reset by Tune",
                    ActiveJournalEntryId: activeEntry.Id);
            }

            return new TweakStateSnapshot(
                def,
                TweakVisualState.OnByTune,
                IsSwitchOn: true,
                IsInteractive: true,
                SelectedChoiceId: matchedChoiceId ?? activeEntry.ChoiceId,
                CustomChoiceDisplay: customDisplay,
                CurrentFolderValue: null,
                StatusBadgeText: "Applied by Tune",
                ActiveJournalEntryId: activeEntry.Id);
        }

        if (anyPresent)
        {
            return new TweakStateSnapshot(
                def,
                TweakVisualState.SetBeforeTune,
                IsSwitchOn: true,
                IsInteractive: true,
                SelectedChoiceId: matchedChoiceId,
                CustomChoiceDisplay: customDisplay,
                CurrentFolderValue: null,
                StatusBadgeText: customDisplay ?? "Set before Tune",
                ActiveJournalEntryId: null);
        }

        return new TweakStateSnapshot(
            def,
            TweakVisualState.Off,
            IsSwitchOn: false,
            IsInteractive: true,
            SelectedChoiceId: null,
            CustomChoiceDisplay: null,
            CurrentFolderValue: null,
            StatusBadgeText: null,
            ActiveJournalEntryId: null);
    }

    private static TweakStateSnapshot EvaluateBooleanState(
        TweakDefinition def,
        PreferenceReadResult[] reads,
        JournalEntry? activeEntry)
    {
        if (activeEntry is not null)
        {
            bool matchesWritten = MatchesAllJournalWritten(activeEntry, reads);
            if (!matchesWritten)
            {
                return new TweakStateSnapshot(
                    def,
                    TweakVisualState.ChangedOutsideTune,
                    IsSwitchOn: true,
                    IsInteractive: true,
                    SelectedChoiceId: null,
                    CustomChoiceDisplay: null,
                    CurrentFolderValue: null,
                    StatusBadgeText: "Changed outside Tune",
                    ActiveJournalEntryId: activeEntry.Id);
            }

            if (activeEntry.Direction == JournalDirection.ResetToDefault)
            {
                return new TweakStateSnapshot(
                    def,
                    TweakVisualState.Off,
                    IsSwitchOn: false,
                    IsInteractive: true,
                    SelectedChoiceId: null,
                    CustomChoiceDisplay: null,
                    CurrentFolderValue: null,
                    StatusBadgeText: "Reset by Tune",
                    ActiveJournalEntryId: activeEntry.Id);
            }

            return new TweakStateSnapshot(
                def,
                TweakVisualState.OnByTune,
                IsSwitchOn: true,
                IsInteractive: true,
                SelectedChoiceId: null,
                CustomChoiceDisplay: null,
                CurrentFolderValue: null,
                StatusBadgeText: "Applied by Tune",
                ActiveJournalEntryId: activeEntry.Id);
        }

        bool allPresentAtTarget = true;
        bool allAbsentAndDefaultEqualsTarget = true;

        for (int i = 0; i < def.Writes.Count; i++)
        {
            TweakWriteSpec spec = def.Writes[i];
            PreferenceReadResult read = reads[i];

            if (read.Status != PreferenceReadStatus.Present || !spec.TargetValue.ValueEquals(read.Value))
            {
                allPresentAtTarget = false;
            }

            if (read.Status != PreferenceReadStatus.Absent ||
                spec.SystemDefaultValue is null ||
                !spec.TargetValue.ValueEquals(spec.SystemDefaultValue))
            {
                allAbsentAndDefaultEqualsTarget = false;
            }
        }

        if (allPresentAtTarget)
        {
            return new TweakStateSnapshot(
                def,
                TweakVisualState.SetBeforeTune,
                IsSwitchOn: true,
                IsInteractive: true,
                SelectedChoiceId: null,
                CustomChoiceDisplay: null,
                CurrentFolderValue: null,
                StatusBadgeText: "Set before Tune",
                ActiveJournalEntryId: null);
        }

        if (allAbsentAndDefaultEqualsTarget)
        {
            return new TweakStateSnapshot(
                def,
                TweakVisualState.OnByDefault,
                IsSwitchOn: true,
                IsInteractive: false,
                SelectedChoiceId: null,
                CustomChoiceDisplay: null,
                CurrentFolderValue: null,
                StatusBadgeText: "On by default",
                ActiveJournalEntryId: null);
        }

        return new TweakStateSnapshot(
            def,
            TweakVisualState.Off,
            IsSwitchOn: false,
            IsInteractive: true,
            SelectedChoiceId: null,
            CustomChoiceDisplay: null,
            CurrentFolderValue: null,
            StatusBadgeText: null,
            ActiveJournalEntryId: null);
    }

    private static bool MatchesAllJournalWritten(JournalEntry entry, PreferenceReadResult[] reads)
    {
        if (entry.Writes.Count != reads.Length)
        {
            return false;
        }

        for (int i = 0; i < reads.Length; i++)
        {
            if (!MatchesWrittenRecord(entry.Writes[i].Written, reads[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool MatchesWrittenRecord(JournalValueRecord expected, PreferenceReadResult actual)
    {
        if (expected.Absent)
        {
            return actual.Status == PreferenceReadStatus.Absent;
        }

        if (actual.Status != PreferenceReadStatus.Present || expected.Value is null || actual.Value is null)
        {
            return false;
        }

        return expected.Value.ValueEquals(actual.Value);
    }

    private static bool DefaultIsElevated()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }
}
