using System;
using System.Collections.Generic;
using Ambysto.Tune.Core.Journal;
using Ambysto.Tune.Core.Presets;
using Ambysto.Tune.Core.Tweaks;

namespace Ambysto.Tune.Core.Licensing;

/// <summary>Applies a named set of tweaks through the engine and reads and writes preset files (docs/spec/06-free-pro.md, Pro).
/// The real one is in the private module.</summary>
public interface IPresetService
{
    /// <summary>Applies each tweak of <paramref name="preset"/> through the engine; one journal entry per tweak.</summary>
    PresetApplyResult ApplyPreset(PresetDefinition preset, int currentOsBuild = 26100);

    /// <summary>A preset file (JSON) for <paramref name="tweakIds"/>.</summary>
    string ExportPresetJson(string name, IReadOnlyList<string> tweakIds);

    /// <summary>Reads a preset file; unknown tweak ids and ids of another OS build are skipped and reported.</summary>
    PresetImportResult ImportPresetJson(string jsonText);
}

/// <summary>The Pro features, behind one seam: presets, preset files and the "what changed" report. The public build has
/// <see cref="NoProFeatures"/>; a release build adds the private module, which implements this. The licence check, the key box, the
/// 7-day history and the controls a key unlocks stay in the public code and decide only whether the locked state shows.</summary>
public interface IProFeatures
{
    /// <summary>False when this build holds no Pro features.</summary>
    bool Available { get; }

    /// <summary>The presets Ambysto ships; empty when unavailable.</summary>
    IReadOnlyList<PresetDefinition> ShippedPresets { get; }

    /// <summary>The preset service over <paramref name="engine"/>; null when unavailable.</summary>
    IPresetService? CreatePresetService(TweakEngine engine);

    /// <summary>The "what changed on this PC" report as Markdown; null when unavailable.</summary>
    string? BuildMarkdownReport(
        DateTimeOffset generatedAtUtc,
        string osVersion,
        IReadOnlyList<JournalEntry> allEntries,
        IReadOnlyList<DriftedEntryInfo> driftedEntries,
        IReadOnlyList<HistoryEventRecord> fullHistory);
}

/// <summary>The public build: no Pro feature is available, whatever the key says.</summary>
public sealed class NoProFeatures : IProFeatures
{
    /// <summary>The one instance.</summary>
    public static NoProFeatures Instance { get; } = new();

    private NoProFeatures()
    {
    }

    /// <inheritdoc />
    public bool Available => false;

    /// <inheritdoc />
    public IReadOnlyList<PresetDefinition> ShippedPresets { get; } = Array.Empty<PresetDefinition>();

    /// <inheritdoc />
    public IPresetService? CreatePresetService(TweakEngine engine) => null;

    /// <inheritdoc />
    public string? BuildMarkdownReport(DateTimeOffset generatedAtUtc, string osVersion, IReadOnlyList<JournalEntry> allEntries, IReadOnlyList<DriftedEntryInfo> driftedEntries, IReadOnlyList<HistoryEventRecord> fullHistory) => null;
}
