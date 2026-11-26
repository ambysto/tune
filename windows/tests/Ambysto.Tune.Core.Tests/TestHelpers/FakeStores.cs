using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Ambysto.Tune.Core.Registry;
using Ambysto.Tune.Core.Relaunch;
using Ambysto.Tune.Core.Startup;
using Ambysto.Tune.Core.Tweaks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Ambysto.Tune.Core.Tests.TestHelpers;

internal sealed class DomainKeyComparer : IEqualityComparer<(string Domain, string Key)>
{
    public static DomainKeyComparer Instance { get; } = new();

    public bool Equals((string Domain, string Key) x, (string Domain, string Key) y) =>
        string.Equals(x.Domain, y.Domain, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(x.Key, y.Key, StringComparison.OrdinalIgnoreCase);

    public int GetHashCode((string Domain, string Key) obj) =>
        HashCode.Combine(
            StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Domain ?? string.Empty),
            StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Key ?? string.Empty));
}

internal sealed class TemporaryTestDirectory : IDisposable
{
    public TemporaryTestDirectory()
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "AmbystoTuneTests",
            Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string CreateSubdirectory(string relativeName)
    {
        string full = System.IO.Path.Combine(Path, relativeName);
        Directory.CreateDirectory(full);
        return full;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort temp cleanup in tests.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort temp cleanup in tests.
        }
    }
}

internal sealed class IsolatedRegistryTestScope : IDisposable
{
    public IsolatedRegistryTestScope()
    {
        RootPrefix = $@"Software\Ambysto\TuneTests\{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}";
    }

    public string RootPrefix { get; }

    public void Dispose()
    {
        try
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(RootPrefix, throwOnMissingSubKey: false);
        }
        catch (IOException)
        {
            // Best-effort cleanup of isolated test registry subtree.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of isolated test registry subtree.
        }
    }
}

internal sealed class FakePreferenceStore : IPreferenceStore
{
    private readonly Dictionary<(string Domain, string Key), TypedTweakValue> _values = new(DomainKeyComparer.Instance);
    private readonly Dictionary<string, string> _policyLocksByTweakId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Domain, string Key), string> _machineOverrides = new(DomainKeyComparer.Instance);
    private readonly HashSet<(string Domain, string Key)> _unreadableKeys = new(DomainKeyComparer.Instance);
    private readonly Dictionary<(string Domain, string Key), string> _unsupportedTypeKeys = new(DomainKeyComparer.Instance);
    private readonly HashSet<(string Domain, string Key)> _pendingCorruptAfterWriteKeys = new(DomainKeyComparer.Instance);
    private readonly HashSet<(string Domain, string Key)> _corruptNextVerificationReadKeys = new(DomainKeyComparer.Instance);

    public List<string> OperationLog { get; } = new();

    public Action<string, string, TypedTweakValue>? OnBeforeWrite { get; set; }

    public Action<string, string>? OnBeforeDelete { get; set; }

    public void SetPresent(string domain, string key, TypedTweakValue value)
    {
        _values[(domain, key)] = value;
    }

    public void SetAbsent(string domain, string key)
    {
        _values.Remove((domain, key));
    }

    public void SetPolicyLocked(string tweakId, string description = "Locked by Group Policy in test")
    {
        _policyLocksByTweakId[tweakId] = description;
    }

    public void SetMachineOverride(string domain, string key, string description = "Set in HKLM machine scope")
    {
        _machineOverrides[(domain, key)] = description;
    }

    public void SetUnreadable(string domain, string key)
    {
        _unreadableKeys.Add((domain, key));
    }

    public void SetUnsupportedType(string domain, string key, string rawKindName = "REG_BINARY")
    {
        _unsupportedTypeKeys[(domain, key)] = rawKindName;
    }

    public void CorruptNextVerificationRead(string domain, string key)
    {
        _pendingCorruptAfterWriteKeys.Add((domain, key));
    }

    public Dictionary<(string Domain, string Key), TypedTweakValue> TakeSnapshot()
    {
        var copy = new Dictionary<(string Domain, string Key), TypedTweakValue>(DomainKeyComparer.Instance);
        foreach (KeyValuePair<(string Domain, string Key), TypedTweakValue> kvp in _values)
        {
            copy[kvp.Key] = kvp.Value;
        }
        return copy;
    }

    public void RestoreSnapshot(IReadOnlyDictionary<(string Domain, string Key), TypedTweakValue> snapshot)
    {
        _values.Clear();
        foreach (KeyValuePair<(string Domain, string Key), TypedTweakValue> kvp in snapshot)
        {
            _values[kvp.Key] = kvp.Value;
        }
    }

    public void AssertMatchesSnapshot(IReadOnlyDictionary<(string Domain, string Key), TypedTweakValue> expected, string context)
    {
        Assert.AreEqual(expected.Count, _values.Count, $"Store key count mismatch ({context})");
        foreach (KeyValuePair<(string Domain, string Key), TypedTweakValue> kvp in expected)
        {
            Assert.IsTrue(_values.TryGetValue(kvp.Key, out TypedTweakValue? actual), $"Missing expected key {kvp.Key.Domain}::{kvp.Key.Key} ({context})");
            Assert.IsNotNull(actual);
            Assert.AreEqual(kvp.Value.Type, actual.Type, $"Type mismatch for {kvp.Key.Domain}::{kvp.Key.Key} ({context})");
            Assert.IsTrue(kvp.Value.ValueEquals(actual), $"Value mismatch for {kvp.Key.Domain}::{kvp.Key.Key} ({context}): expected {kvp.Value.FormatDisplay()}, got {actual.FormatDisplay()}");
        }
    }

    public PreferenceReadResult ReadExact(string domain, string key)
    {
        OperationLog.Add($"ReadExact:{domain}:{key}");

        if (_unreadableKeys.Contains((domain, key)))
        {
            return new PreferenceReadResult(PreferenceReadStatus.UnreadableError, null, ErrorMessage: "Simulated store read error.");
        }

        if (_unsupportedTypeKeys.TryGetValue((domain, key), out string? rawKind))
        {
            return new PreferenceReadResult(PreferenceReadStatus.UnsupportedValueType, null, RawKindName: rawKind, ErrorMessage: $"Unsupported registry value type {rawKind}.");
        }

        if (_corruptNextVerificationReadKeys.Remove((domain, key)))
        {
            if (_values.TryGetValue((domain, key), out TypedTweakValue? current))
            {
                return new PreferenceReadResult(PreferenceReadStatus.Present, CreateDifferentValue(current));
            }
            return new PreferenceReadResult(PreferenceReadStatus.Absent, null);
        }

        if (_values.TryGetValue((domain, key), out TypedTweakValue? stored))
        {
            return new PreferenceReadResult(PreferenceReadStatus.Present, stored);
        }

        return new PreferenceReadResult(PreferenceReadStatus.Absent, null);
    }

    public bool IsManagedByPolicy(TweakDefinition tweak, out string? policyDescription)
    {
        ArgumentNullException.ThrowIfNull(tweak);
        if (_policyLocksByTweakId.TryGetValue(tweak.Id, out string? desc))
        {
            policyDescription = desc;
            return true;
        }

        policyDescription = null;
        return false;
    }

    public bool HasMachineScopeOverride(string domain, string key, out string? machineDescription)
    {
        if (_machineOverrides.TryGetValue((domain, key), out string? desc))
        {
            machineDescription = desc;
            return true;
        }

        machineDescription = null;
        return false;
    }

    public bool TryWriteExact(string domain, string key, TypedTweakValue value, out string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(value);
        OnBeforeWrite?.Invoke(domain, key, value);
        OperationLog.Add($"WriteExact:{domain}:{key}:{value.FormatDisplay()}");

        if (!TweakCatalog.IsAllowedDomainKey(domain, key) || TweakCatalog.IsNeverTouchSecurityKey(domain, key))
        {
            errorMessage = $"Refused write to non-allowed or never-touch key {domain}\\{key}.";
            return false;
        }

        _values[(domain, key)] = value;
        if (_pendingCorruptAfterWriteKeys.Remove((domain, key)))
        {
            _corruptNextVerificationReadKeys.Add((domain, key));
        }
        errorMessage = null;
        return true;
    }

    public bool TryDeleteExact(string domain, string key, out string? errorMessage)
    {
        OnBeforeDelete?.Invoke(domain, key);
        OperationLog.Add($"DeleteExact:{domain}:{key}");

        if (!TweakCatalog.IsAllowedDomainKey(domain, key) || TweakCatalog.IsNeverTouchSecurityKey(domain, key))
        {
            errorMessage = $"Refused delete on non-allowed or never-touch key {domain}\\{key}.";
            return false;
        }

        _values.Remove((domain, key));
        errorMessage = null;
        return true;
    }

    public void Flush(string domain)
    {
        OperationLog.Add($"Flush:{domain}");
    }

    private static readonly string[] DefaultStringArrayOriginal = { "original-item-a", "original-item-b" };

    public static TypedTweakValue CreateDifferentValue(TypedTweakValue target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.Type switch
        {
            TweakValueType.Bool => TypedTweakValue.FromBool(!(target.BoolValue ?? false)),
            TweakValueType.Int => TypedTweakValue.FromInt((target.IntValue ?? 0) == 0 ? 1 : 0),
            TweakValueType.Double => TypedTweakValue.FromDouble(Math.Abs((target.DoubleValue ?? 0.0) - 1.0) < 0.0001 ? 2.5 : 1.0),
            TweakValueType.String => TypedTweakValue.FromString(string.Equals(target.StringValue, @"C:\OriginalScreenshots", StringComparison.Ordinal) ? @"C:\AlternateScreenshots" : @"C:\OriginalScreenshots"),
            TweakValueType.StringArray => TypedTweakValue.FromStringArray(DefaultStringArrayOriginal),
            _ => throw new InvalidOperationException($"Unexpected value type {target.Type}")
        };
    }
}

internal sealed class FakeStartupApprovedStore : IStartupApprovedStore
{
    private readonly List<RawStartupEntry> _entries = new();

    public List<string> OperationLog { get; } = new();

    public Action<StartupItemSource, string, StartupOverrideState>? OnBeforeWriteOverride { get; set; }

    public bool SimulateUnreadableLiveState { get; set; }

    public bool SimulateVerificationMismatchOnNextWrite { get; set; }

    public void AddOrReplaceEntry(
        string name,
        StartupItemSource source,
        string commandOrPath,
        StartupOverrideState overrideState = StartupOverrideState.Absent,
        byte[]? rawApprovedBytes = null)
    {
        _entries.RemoveAll(e => e.Source == source && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
        _entries.Add(new RawStartupEntry(name, source, commandOrPath, overrideState, rawApprovedBytes));
    }

    public RawStartupEntry? GetEntry(StartupItemSource source, string name) =>
        _entries.FirstOrDefault(e => e.Source == source && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<RawStartupEntry> ReadAllEntries()
    {
        OperationLog.Add("ReadAllEntries");
        return _entries.ToList();
    }

    public bool TryReadLiveOverride(StartupItemSource source, string name, out StartupOverrideState state, out byte[]? rawBytes)
    {
        OperationLog.Add($"TryReadLiveOverride:{source}:{name}");
        if (SimulateUnreadableLiveState)
        {
            state = StartupOverrideState.Absent;
            rawBytes = null;
            return false;
        }

        RawStartupEntry? found = GetEntry(source, name);
        if (found is null)
        {
            state = StartupOverrideState.Absent;
            rawBytes = null;
            return false;
        }

        state = found.OverrideState;
        rawBytes = found.RawApprovedBytes is null ? null : (byte[])found.RawApprovedBytes.Clone();
        return true;
    }

    public bool TryWriteOverride(
        StartupItemSource source,
        string name,
        StartupOverrideState targetState,
        byte[]? restoreRawBytes,
        DateTimeOffset nowUtc,
        out string? errorMessage)
    {
        OnBeforeWriteOverride?.Invoke(source, name, targetState);
        OperationLog.Add($"TryWriteOverride:{source}:{name}:{targetState}");

        if (source is not (StartupItemSource.CurrentUserRun or StartupItemSource.CurrentUserRunOnce or StartupItemSource.CurrentUserStartupFolder))
        {
            errorMessage = "Cannot write StartupApproved for machine-wide source.";
            return false;
        }

        int index = _entries.FindIndex(e => e.Source == source && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            errorMessage = "Startup entry not found.";
            return false;
        }

        if (SimulateVerificationMismatchOnNextWrite)
        {
            SimulateVerificationMismatchOnNextWrite = false;
            errorMessage = null;
            return true;
        }

        RawStartupEntry existing = _entries[index];
        byte[]? newBytes;
        if (targetState == StartupOverrideState.Absent)
        {
            newBytes = null;
        }
        else if (restoreRawBytes is { Length: >= 12 })
        {
            newBytes = (byte[])restoreRawBytes.Clone();
            newBytes[0] = targetState == StartupOverrideState.Disabled ? (byte)0x03 : (byte)0x02;
        }
        else
        {
            newBytes = new byte[12];
            newBytes[0] = targetState == StartupOverrideState.Disabled ? (byte)0x03 : (byte)0x02;
            if (targetState == StartupOverrideState.Disabled)
            {
                long fileTime = nowUtc.ToFileTime();
                BitConverter.GetBytes(fileTime).CopyTo(newBytes, 4);
            }
        }

        // Underlying Name, Source, and CommandOrPath are untouched; only OverrideState and RawApprovedBytes change.
        _entries[index] = existing with
        {
            OverrideState = targetState,
            RawApprovedBytes = newBytes
        };

        errorMessage = null;
        return true;
    }
}

internal sealed class FakeExplorerProcessController : IExplorerProcessController
{
    public List<string> Calls { get; } = new();

    public bool RequestPoliteExitResult { get; set; } = true;

    public int ExplorerPidToReturn { get; set; } = 4242;

    public bool WaitForExitResult { get; set; } = true;

    public bool StartExplorerResult { get; set; } = true;

    public bool WaitForNewExplorerResult { get; set; } = true;

    public bool TryRequestPoliteExit(out int explorerPid)
    {
        Calls.Add("TryRequestPoliteExit");
        explorerPid = RequestPoliteExitResult ? ExplorerPidToReturn : 0;
        return RequestPoliteExitResult;
    }

    public bool WaitForExit(int explorerPid, TimeSpan timeout)
    {
        Calls.Add(string.Create(CultureInfo.InvariantCulture, $"WaitForExit:{explorerPid}:{timeout.TotalSeconds:F0}s"));
        return WaitForExitResult;
    }

    public bool TryStartExplorer()
    {
        Calls.Add("TryStartExplorer");
        return StartExplorerResult;
    }

    public bool WaitForNewExplorer(int previousPid, TimeSpan timeout)
    {
        Calls.Add(string.Create(CultureInfo.InvariantCulture, $"WaitForNewExplorer:{previousPid}:{timeout.TotalSeconds:F0}s"));
        return WaitForNewExplorerResult;
    }
}
