using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Ambysto.Tune.Core.Tweaks;

public enum TweakGroup
{
    Explorer,
    Taskbar,
    Animations,
    Keyboard,
    Screenshots,
    Privacy
}

public enum TweakEffectClass
{
    Immediate,
    NextAppLaunch,
    ExplorerRelaunch
}

public enum TweakRiskLevel
{
    Low,
    Medium,
    Experimental
}

public enum TweakValueType
{
    Bool,
    Int,
    Double,
    String,
    StringArray
}

public sealed record TypedTweakValue(
    TweakValueType Type,
    bool? BoolValue = null,
    int? IntValue = null,
    double? DoubleValue = null,
    string? StringValue = null,
    IReadOnlyList<string>? StringArrayValue = null)
{
    public static TypedTweakValue FromBool(bool value) => new(TweakValueType.Bool, BoolValue: value);
    public static TypedTweakValue FromInt(int value) => new(TweakValueType.Int, IntValue: value);
    public static TypedTweakValue FromDouble(double value) => new(TweakValueType.Double, DoubleValue: value);
    public static TypedTweakValue FromString(string value) => new(TweakValueType.String, StringValue: value);
    public static TypedTweakValue FromStringArray(IReadOnlyList<string> values) => new(TweakValueType.StringArray, StringArrayValue: values.ToArray());

    public bool ValueEquals(TypedTweakValue? other)
    {
        if (other is null || Type != other.Type)
        {
            return false;
        }

        return Type switch
        {
            TweakValueType.Bool => BoolValue.HasValue && other.BoolValue.HasValue && BoolValue.Value == other.BoolValue.Value,
            TweakValueType.Int => IntValue.HasValue && other.IntValue.HasValue && IntValue.Value == other.IntValue.Value,
            TweakValueType.Double => DoubleValue.HasValue && other.DoubleValue.HasValue && Math.Abs(DoubleValue.Value - other.DoubleValue.Value) < 1e-9,
            TweakValueType.String => string.Equals(StringValue, other.StringValue, StringComparison.Ordinal),
            TweakValueType.StringArray => StringArrayValue is not null &&
                                          other.StringArrayValue is not null &&
                                          StringArrayValue.SequenceEqual(other.StringArrayValue, StringComparer.Ordinal),
            _ => false
        };
    }

    public string FormatDisplay()
    {
        return Type switch
        {
            TweakValueType.Bool => BoolValue == true ? "true" : "false",
            TweakValueType.Int => (IntValue ?? 0).ToString(CultureInfo.InvariantCulture),
            TweakValueType.Double => (DoubleValue ?? 0.0).ToString("0.0############", CultureInfo.InvariantCulture),
            TweakValueType.String => StringValue ?? string.Empty,
            TweakValueType.StringArray => "[" + string.Join(", ", StringArrayValue ?? Array.Empty<string>()) + "]",
            _ => string.Empty
        };
    }
}

public sealed record TweakWriteSpec(
    string Domain,
    string Key,
    TweakValueType Type,
    TypedTweakValue TargetValue,
    TypedTweakValue? SystemDefaultValue);

public sealed record TweakChoiceOption(
    string ChoiceId,
    string Label,
    IReadOnlyList<TypedTweakValue> TargetValues);

public sealed record PolicyGuardSpec(
    bool IsMachineHive,
    string SubKeyPath,
    string ValueName);

public sealed record TweakExplanation(
    string What,
    string Writes,
    string Value,
    string TakesEffect,
    string Risk,
    string Undo);

public sealed record TweakDefinition(
    string Id,
    string Title,
    TweakGroup Group,
    TweakEffectClass Effect,
    TweakRiskLevel Risk,
    string? RiskConsequence,
    IReadOnlyList<TweakWriteSpec> Writes,
    TweakExplanation Explanation,
    IReadOnlyList<TweakChoiceOption>? Choices = null,
    bool IsFolderPicker = false,
    IReadOnlyList<PolicyGuardSpec>? PolicyGuards = null,
    int? MinOsBuild = null,
    int? MaxOsBuild = null)
{
    public bool IsChoice => Choices is { Count: > 0 };

    public string RenderExpectedWritesText()
    {
        return string.Join(
            ", ",
            Writes.Select(w => $"`HKCU\\{w.Domain}` `{w.Key}` ({FormatValueTypeName(w.Type)})"));
    }

    internal static string FormatValueTypeName(TweakValueType type) => type switch
    {
        TweakValueType.Bool => "bool",
        TweakValueType.Int => "int",
        TweakValueType.Double => "double",
        TweakValueType.String => "string",
        TweakValueType.StringArray => "stringArray",
        _ => "unknown"
    };
}

public enum TweakVisualState
{
    Off,
    OnByTune,
    ChangedOutsideTune,
    OnByDefault,
    SetBeforeTune,
    ManagedByPolicy,
    SetPerMachine
}

public sealed record TweakStateSnapshot(
    TweakDefinition Definition,
    TweakVisualState State,
    bool IsSwitchOn,
    bool IsInteractive,
    string? SelectedChoiceId,
    string? CustomChoiceDisplay,
    string? CurrentFolderValue,
    string? StatusBadgeText,
    string? ActiveJournalEntryId);

public enum TweakOperationStatus
{
    Applied,
    Restored,
    DriftConfirmationRequired,
    RefusedUnknownTweak,
    RefusedNotAllowedDomainOrKey,
    RefusedNeverTouchSecurityKey,
    RefusedElevatedProcess,
    RefusedManagedByPolicy,
    RefusedSetPerMachine,
    RefusedUnreadableOriginal,
    RefusedUnsupportedValueType,
    RefusedInvalidChoiceOrFolder,
    RefusedVerificationMismatch,
    RefusedNothingToRestore,
    RefusedJournalFormatTooNew
}

public sealed record TweakOperationResult(
    TweakOperationStatus Status,
    string TweakId,
    string? JournalEntryId,
    TweakEffectClass? PendingRelaunchEffect,
    string Message,
    Ambysto.Tune.Core.Journal.DriftedEntryInfo? DriftInfo = null);

public sealed record RestoreAllReport(
    bool RequiresDriftConfirmation,
    IReadOnlyList<Ambysto.Tune.Core.Journal.DriftedEntryInfo> DriftedEntries,
    IReadOnlyList<TweakOperationResult> Results,
    IReadOnlySet<TweakEffectClass> PendingRelaunchEffects);
