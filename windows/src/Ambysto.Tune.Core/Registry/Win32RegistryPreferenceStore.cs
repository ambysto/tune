using System;
using System.Globalization;
using System.Linq;
using System.Security.Principal;
using Ambysto.Tune.Core.Tweaks;
using Microsoft.Win32;

namespace Ambysto.Tune.Core.Registry;

public sealed class Win32RegistryPreferenceStore : IPreferenceStore
{
    private readonly Func<bool> _isElevatedProvider;

    public Win32RegistryPreferenceStore(string? isolatedTestRootPrefix = null, Func<bool>? isElevatedProvider = null)
    {
        IsolatedTestRootPrefix = string.IsNullOrWhiteSpace(isolatedTestRootPrefix)
            ? null
            : isolatedTestRootPrefix.Trim().Trim('\\');
        _isElevatedProvider = isElevatedProvider ?? DefaultIsElevated;
    }

    public string? IsolatedTestRootPrefix { get; }

    public PreferenceReadResult ReadExact(string domain, string key)
    {
        if (string.IsNullOrWhiteSpace(domain) || string.IsNullOrWhiteSpace(key))
        {
            return new PreferenceReadResult(PreferenceReadStatus.UnreadableError, null, ErrorMessage: "Domain or key is empty.");
        }

        string normDomain = TweakCatalog.NormalizeDomain(domain);
        string subKeyPath = ResolveSubKeyPath(normDomain);

        try
        {
            using RegistryKey? regKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(subKeyPath, writable: false);
            if (regKey is null)
            {
                return new PreferenceReadResult(PreferenceReadStatus.Absent, null);
            }

            object? rawValue = regKey.GetValue(key, defaultValue: null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (rawValue is null)
            {
                return new PreferenceReadResult(PreferenceReadStatus.Absent, null);
            }

            RegistryValueKind kind = regKey.GetValueKind(key);
            TweakValueType? expectedCatalogType = LookupCatalogValueType(normDomain, key);

            return ConvertRegistryValue(rawValue, kind, expectedCatalogType);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            return new PreferenceReadResult(PreferenceReadStatus.UnreadableError, null, ErrorMessage: ex.Message);
        }
    }

    public bool IsManagedByPolicy(TweakDefinition tweak, out string? policyDescription)
    {
        ArgumentNullException.ThrowIfNull(tweak);
        policyDescription = null;

        if (tweak.PolicyGuards is null || tweak.PolicyGuards.Count == 0)
        {
            return false;
        }

        // When running against an isolated test prefix, check policies inside the isolated test prefix only.
        if (IsolatedTestRootPrefix is not null)
        {
            foreach (PolicyGuardSpec guard in tweak.PolicyGuards)
            {
                string prefix = guard.IsMachineHive ? "HKLM" : "HKCU";
                string testPolicyPath = $@"{IsolatedTestRootPrefix}\Policies\{prefix}\{guard.SubKeyPath.Trim('\\')}";
                using RegistryKey? testPolKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(testPolicyPath, writable: false);
                object? val = testPolKey?.GetValue(guard.ValueName);
                if (val is not null)
                {
                    policyDescription = $@"{prefix}\{guard.SubKeyPath}\{guard.ValueName}";
                    return true;
                }
            }

            return false;
        }

        foreach (PolicyGuardSpec guard in tweak.PolicyGuards)
        {
            try
            {
                RegistryKey root = guard.IsMachineHive
                    ? Microsoft.Win32.Registry.LocalMachine
                    : Microsoft.Win32.Registry.CurrentUser;

                using RegistryKey? polKey = root.OpenSubKey(guard.SubKeyPath, writable: false);
                object? val = polKey?.GetValue(guard.ValueName);
                if (val is int intVal && intVal != 0)
                {
                    string hiveLabel = guard.IsMachineHive ? "HKLM" : "HKCU";
                    policyDescription = $@"{hiveLabel}\{guard.SubKeyPath}\{guard.ValueName}";
                    return true;
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
            {
                // Ignore unreadable machine policy hive and continue checking remaining guards.
            }
        }

        return false;
    }

    public bool HasMachineScopeOverride(string domain, string key, out string? machineDescription)
    {
        machineDescription = null;
        if (string.IsNullOrWhiteSpace(domain) || string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        if (IsolatedTestRootPrefix is not null)
        {
            string normDomain = TweakCatalog.NormalizeDomain(domain);
            string testMachinePath = $@"{IsolatedTestRootPrefix}\MachineOverride\{normDomain}";
            using RegistryKey? k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(testMachinePath, writable: false);
            if (k?.GetValue(key) is not null)
            {
                machineDescription = $@"HKLM\{normDomain}\{key}";
                return true;
            }
        }

        return false;
    }

    public bool TryWriteExact(string domain, string key, TypedTweakValue value, out string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (_isElevatedProvider())
        {
            errorMessage = "Refused: Tune never writes to the registry when running elevated.";
            return false;
        }

        if (TweakCatalog.IsNeverTouchSecurityKey(domain, key))
        {
            errorMessage = $"Refused: ({domain}, {key}) is on the never-touch security list.";
            return false;
        }

        if (!TweakCatalog.IsAllowedDomainKey(domain, key))
        {
            errorMessage = $"Refused: ({domain}, {key}) is not in the catalog allow-list.";
            return false;
        }

        string normDomain = TweakCatalog.NormalizeDomain(domain);
        string subKeyPath = ResolveSubKeyPath(normDomain);

        try
        {
            using RegistryKey? regKey = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(subKeyPath, writable: true);
            if (regKey is null)
            {
                errorMessage = $"Could not open or create HKCU\\{subKeyPath}.";
                return false;
            }

            switch (value.Type)
            {
                case TweakValueType.Bool:
                    regKey.SetValue(key, value.BoolValue == true ? 1 : 0, RegistryValueKind.DWord);
                    break;
                case TweakValueType.Int:
                    regKey.SetValue(key, value.IntValue ?? 0, RegistryValueKind.DWord);
                    break;
                case TweakValueType.Double:
                    string formattedDouble = (value.DoubleValue ?? 0.0).ToString("0.0############", CultureInfo.InvariantCulture);
                    regKey.SetValue(key, formattedDouble, RegistryValueKind.String);
                    break;
                case TweakValueType.String:
                    regKey.SetValue(key, value.StringValue ?? string.Empty, RegistryValueKind.String);
                    break;
                case TweakValueType.StringArray:
                    string[] arr = value.StringArrayValue?.ToArray() ?? Array.Empty<string>();
                    regKey.SetValue(key, arr, RegistryValueKind.MultiString);
                    break;
                default:
                    errorMessage = $"Unsupported value type {value.Type}.";
                    return false;
            }

            errorMessage = null;
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    public bool TryDeleteExact(string domain, string key, out string? errorMessage)
    {
        if (_isElevatedProvider())
        {
            errorMessage = "Refused: Tune never deletes registry values when running elevated.";
            return false;
        }

        if (TweakCatalog.IsNeverTouchSecurityKey(domain, key))
        {
            errorMessage = $"Refused: ({domain}, {key}) is on the never-touch security list.";
            return false;
        }

        if (!TweakCatalog.IsAllowedDomainKey(domain, key))
        {
            errorMessage = $"Refused: ({domain}, {key}) is not in the catalog allow-list.";
            return false;
        }

        string normDomain = TweakCatalog.NormalizeDomain(domain);
        string subKeyPath = ResolveSubKeyPath(normDomain);

        try
        {
            using RegistryKey? regKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(subKeyPath, writable: true);
            if (regKey is null)
            {
                errorMessage = null;
                return true;
            }

            regKey.DeleteValue(key, throwOnMissingValue: false);
            errorMessage = null;
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    public void Flush(string domain)
    {
        if (string.IsNullOrWhiteSpace(domain))
        {
            return;
        }

        string normDomain = TweakCatalog.NormalizeDomain(domain);
        string subKeyPath = ResolveSubKeyPath(normDomain);
        try
        {
            using RegistryKey? regKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(subKeyPath, writable: false);
            regKey?.Flush();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            // Ignore flush errors on non-existent subkeys.
        }
    }

    private string ResolveSubKeyPath(string normalizedDomain)
    {
        return IsolatedTestRootPrefix is null
            ? normalizedDomain
            : $@"{IsolatedTestRootPrefix}\{normalizedDomain}";
    }

    private static TweakValueType? LookupCatalogValueType(string normalizedDomain, string key)
    {
        foreach (TweakDefinition tweak in TweakCatalog.All)
        {
            foreach (TweakWriteSpec write in tweak.Writes)
            {
                if (string.Equals(TweakCatalog.NormalizeDomain(write.Domain), normalizedDomain, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(write.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    return write.Type;
                }
            }
        }

        return null;
    }

    private static PreferenceReadResult ConvertRegistryValue(
        object rawValue,
        RegistryValueKind kind,
        TweakValueType? expectedCatalogType)
    {
        switch (kind)
        {
            case RegistryValueKind.DWord:
            {
                int intVal = Convert.ToInt32(rawValue, CultureInfo.InvariantCulture);
                if (expectedCatalogType == TweakValueType.Bool)
                {
                    return new PreferenceReadResult(
                        PreferenceReadStatus.Present,
                        TypedTweakValue.FromBool(intVal != 0),
                        "REG_DWORD");
                }

                return new PreferenceReadResult(
                    PreferenceReadStatus.Present,
                    TypedTweakValue.FromInt(intVal),
                    "REG_DWORD");
            }

            case RegistryValueKind.String:
            case RegistryValueKind.ExpandString:
            {
                string strVal = Convert.ToString(rawValue, CultureInfo.InvariantCulture) ?? string.Empty;
                string rawKind = kind == RegistryValueKind.ExpandString ? "REG_EXPAND_SZ" : "REG_SZ";
                if (expectedCatalogType == TweakValueType.Double &&
                    double.TryParse(strVal, NumberStyles.Float, CultureInfo.InvariantCulture, out double dbl))
                {
                    return new PreferenceReadResult(
                        PreferenceReadStatus.Present,
                        TypedTweakValue.FromDouble(dbl),
                        rawKind);
                }

                return new PreferenceReadResult(
                    PreferenceReadStatus.Present,
                    TypedTweakValue.FromString(strVal),
                    rawKind);
            }

            case RegistryValueKind.MultiString:
            {
                string[] arr = rawValue as string[] ?? Array.Empty<string>();
                return new PreferenceReadResult(
                    PreferenceReadStatus.Present,
                    TypedTweakValue.FromStringArray(arr),
                    "REG_MULTI_SZ");
            }

            case RegistryValueKind.Binary:
                return new PreferenceReadResult(
                    PreferenceReadStatus.UnsupportedValueType,
                    null,
                    "REG_BINARY",
                    "Unsupported registry value type REG_BINARY.");

            case RegistryValueKind.QWord:
                return new PreferenceReadResult(
                    PreferenceReadStatus.UnsupportedValueType,
                    null,
                    "REG_QWORD",
                    "Unsupported registry value type REG_QWORD.");

            default:
                return new PreferenceReadResult(
                    PreferenceReadStatus.UnsupportedValueType,
                    null,
                    kind.ToString(),
                    $"Unsupported registry value type {kind}.");
        }
    }

    internal static bool DefaultIsElevated()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }
}
