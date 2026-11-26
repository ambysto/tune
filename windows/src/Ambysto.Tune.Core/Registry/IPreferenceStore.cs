namespace Ambysto.Tune.Core.Registry;

public enum PreferenceReadStatus
{
    Present,
    Absent,
    UnsupportedValueType,
    UnreadableError
}

public sealed record PreferenceReadResult(
    PreferenceReadStatus Status,
    Ambysto.Tune.Core.Tweaks.TypedTweakValue? Value,
    string? RawKindName = null,
    string? ErrorMessage = null);

public interface IPreferenceStore
{
    PreferenceReadResult ReadExact(string domain, string key);
    bool IsManagedByPolicy(Ambysto.Tune.Core.Tweaks.TweakDefinition tweak, out string? policyDescription);
    bool HasMachineScopeOverride(string domain, string key, out string? machineDescription);
    bool TryWriteExact(string domain, string key, Ambysto.Tune.Core.Tweaks.TypedTweakValue value, out string? errorMessage);
    bool TryDeleteExact(string domain, string key, out string? errorMessage);
    void Flush(string domain);
}
