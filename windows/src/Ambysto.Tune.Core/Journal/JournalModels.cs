using System;
using System.Collections.Generic;

namespace Ambysto.Tune.Core.Journal;

public enum JournalEntryKind
{
    Preference,
    StartupItem
}

public enum JournalDirection
{
    On,
    ResetToDefault
}

public enum JournalEntryStatus
{
    Capturing,
    Applied,
    Failed,
    Restored
}

public sealed record JournalValueRecord(
    bool Absent,
    Ambysto.Tune.Core.Tweaks.TypedTweakValue? Value = null)
{
    public static JournalValueRecord AbsentValue { get; } = new(true, null);
    public static JournalValueRecord FromPresent(Ambysto.Tune.Core.Tweaks.TypedTweakValue value) => new(false, value);
}

public sealed record JournalWriteRecord(
    string Domain,
    string Key,
    JournalValueRecord Original,
    JournalValueRecord Written);

public sealed record JournalStartupRecord(
    string ItemId,
    string Name,
    string Scope,
    string CommandOrPath,
    Ambysto.Tune.Core.Startup.StartupOverrideState OriginalOverride,
    byte[]? OriginalApprovedBytes,
    Ambysto.Tune.Core.Startup.StartupOverrideState WrittenOverride);

public sealed record JournalEntry(
    string Id,
    string TweakId,
    JournalEntryKind Kind,
    JournalDirection Direction,
    string? ChoiceId,
    string? Failure,
    JournalEntryStatus Status,
    DateTimeOffset AppliedAt,
    DateTimeOffset? RestoredAt,
    string OsVersion,
    IReadOnlyList<JournalWriteRecord> Writes,
    JournalStartupRecord? Startup = null);

public sealed record JournalDocument(
    int Format,
    IReadOnlyList<JournalEntry> Entries);

public sealed record HistoryEventRecord(
    DateTimeOffset At,
    JournalEntryStatus Event,
    JournalEntry Entry);

public sealed record DriftedEntryInfo(
    JournalEntry Entry,
    string Domain,
    string Key,
    JournalValueRecord OriginalValue,
    JournalValueRecord WrittenByTuneValue,
    JournalValueRecord CurrentSystemValue);
