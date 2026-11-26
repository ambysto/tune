using System;
using System.Collections.Generic;
using Ambysto.Tune.Core.Tweaks;

namespace Ambysto.Tune.Core.Presets;

public sealed record PresetDefinition(
    string Id,
    string Name,
    string Description,
    IReadOnlyList<string> TweakIds);

public sealed record PresetFileDocument(
    int Format,
    string Name,
    IReadOnlyList<string> Tweaks);

public sealed record PresetImportResult(
    bool Succeeded,
    string? ErrorMessage,
    string? Name,
    IReadOnlyList<string> ValidTweakIds,
    IReadOnlyList<string> SkippedUnknownOrOtherOsIds);

public enum PresetItemStatus
{
    Applied,
    SkippedAlreadyOn,
    SkippedExperimental,
    SkippedFolderTweak,
    SkippedHiddenOnOs,
    Refused
}

public sealed record PresetItemOutcome(
    string TweakId,
    PresetItemStatus Status,
    string Detail);

public sealed record PresetApplyResult(
    string PresetName,
    IReadOnlyList<PresetItemOutcome> Outcomes,
    IReadOnlySet<TweakEffectClass> PendingRelaunchEffects);
