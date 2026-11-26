using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Microsoft.Win32;

namespace Ambysto.Tune.Core.Startup;

public sealed class Win32StartupApprovedStore : IStartupApprovedStore
{
    private const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOnceSubKey = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string Wow64RunSubKey = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ApprovedRun32SubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32";
    private const string ApprovedFolderSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

    private readonly string? _isolatedTestRootPrefix;
    private readonly string _userStartupFolder;
    private readonly string _commonStartupFolder;

    public Win32StartupApprovedStore(
        string? isolatedTestRootPrefix = null,
        string? userStartupFolder = null,
        string? commonStartupFolder = null)
    {
        _isolatedTestRootPrefix = string.IsNullOrWhiteSpace(isolatedTestRootPrefix)
            ? null
            : isolatedTestRootPrefix.Trim('\\');
        _userStartupFolder = !string.IsNullOrWhiteSpace(userStartupFolder)
            ? userStartupFolder
            : Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        _commonStartupFolder = !string.IsNullOrWhiteSpace(commonStartupFolder)
            ? commonStartupFolder
            : Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup);
    }

    public IReadOnlyList<RawStartupEntry> ReadAllEntries()
    {
        var results = new List<RawStartupEntry>();

        ReadRegistrySource(
            Microsoft.Win32.Registry.CurrentUser,
            ResolveUserPath(RunSubKey),
            ResolveUserPath(ApprovedRunSubKey),
            StartupItemSource.CurrentUserRun,
            results);

        ReadRegistrySource(
            Microsoft.Win32.Registry.CurrentUser,
            ResolveUserPath(RunOnceSubKey),
            ResolveUserPath(ApprovedRunSubKey),
            StartupItemSource.CurrentUserRunOnce,
            results);

        ReadFolderSource(
            _userStartupFolder,
            Microsoft.Win32.Registry.CurrentUser,
            ResolveUserPath(ApprovedFolderSubKey),
            StartupItemSource.CurrentUserStartupFolder,
            results);

        if (_isolatedTestRootPrefix is null)
        {
            ReadRegistrySource(
                Microsoft.Win32.Registry.LocalMachine,
                RunSubKey,
                ApprovedRunSubKey,
                StartupItemSource.LocalMachineRun,
                results);

            ReadRegistrySource(
                Microsoft.Win32.Registry.LocalMachine,
                Wow64RunSubKey,
                ApprovedRun32SubKey,
                StartupItemSource.LocalMachineWow64Run,
                results);

            ReadFolderSource(
                _commonStartupFolder,
                Microsoft.Win32.Registry.LocalMachine,
                ApprovedFolderSubKey,
                StartupItemSource.CommonStartupFolder,
                results);
        }
        else
        {
            ReadFolderSource(
                _commonStartupFolder,
                Microsoft.Win32.Registry.CurrentUser,
                $@"{_isolatedTestRootPrefix}\HKLM\{ApprovedFolderSubKey}",
                StartupItemSource.CommonStartupFolder,
                results);
        }

        return results;
    }

    public bool TryReadLiveOverride(StartupItemSource source, string name, out StartupOverrideState state, out byte[]? rawBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        state = StartupOverrideState.Absent;
        rawBytes = null;

        try
        {
            (RegistryKey hive, string approvedSubKey) = GetApprovedLocation(source);
            using RegistryKey? key = hive.OpenSubKey(approvedSubKey, writable: false);
            if (key is null)
            {
                return true;
            }

            object? val = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (val is null)
            {
                return true;
            }

            if (val is byte[] bytes && bytes.Length >= 1)
            {
                rawBytes = (byte[])bytes.Clone();
                state = DecodeOverrideState(bytes);
                return true;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    public bool TryWriteOverride(
        StartupItemSource source,
        string name,
        StartupOverrideState targetState,
        byte[]? restoreRawBytes,
        DateTimeOffset nowUtc,
        out string? errorMessage)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        if (source is not (StartupItemSource.CurrentUserRun or StartupItemSource.CurrentUserRunOnce or StartupItemSource.CurrentUserStartupFolder))
        {
            errorMessage = "Cannot write StartupApproved for a machine-wide startup source without elevation.";
            return false;
        }

        string approvedSubKey = source == StartupItemSource.CurrentUserStartupFolder
            ? ResolveUserPath(ApprovedFolderSubKey)
            : ResolveUserPath(ApprovedRunSubKey);

        try
        {
            using RegistryKey? key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(approvedSubKey, writable: true);
            if (key is null)
            {
                errorMessage = $"Failed to open HKCU\\{approvedSubKey} for writing.";
                return false;
            }

            if (targetState == StartupOverrideState.Absent)
            {
                key.DeleteValue(name, throwOnMissingValue: false);
                key.Flush();
                errorMessage = null;
                return true;
            }

            byte[] payload;
            if (restoreRawBytes is { Length: >= 12 })
            {
                payload = (byte[])restoreRawBytes.Clone();
                payload[0] = targetState == StartupOverrideState.Disabled ? (byte)0x03 : (byte)0x02;
            }
            else
            {
                payload = new byte[12];
                payload[0] = targetState == StartupOverrideState.Disabled ? (byte)0x03 : (byte)0x02;
                if (targetState == StartupOverrideState.Disabled)
                {
                    long fileTime = nowUtc.ToFileTime();
                    BitConverter.GetBytes(fileTime).CopyTo(payload, 4);
                }
            }

            key.SetValue(name, payload, RegistryValueKind.Binary);
            key.Flush();
            errorMessage = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    private string ResolveUserPath(string subKey) =>
        _isolatedTestRootPrefix is null ? subKey : $@"{_isolatedTestRootPrefix}\{subKey}";

    private (RegistryKey Hive, string ApprovedSubKey) GetApprovedLocation(StartupItemSource source)
    {
        return source switch
        {
            StartupItemSource.CurrentUserRun or StartupItemSource.CurrentUserRunOnce =>
                (Microsoft.Win32.Registry.CurrentUser, ResolveUserPath(ApprovedRunSubKey)),
            StartupItemSource.CurrentUserStartupFolder =>
                (Microsoft.Win32.Registry.CurrentUser, ResolveUserPath(ApprovedFolderSubKey)),
            StartupItemSource.LocalMachineRun =>
                (_isolatedTestRootPrefix is null ? Microsoft.Win32.Registry.LocalMachine : Microsoft.Win32.Registry.CurrentUser,
                 _isolatedTestRootPrefix is null ? ApprovedRunSubKey : $@"{_isolatedTestRootPrefix}\HKLM\{ApprovedRunSubKey}"),
            StartupItemSource.LocalMachineWow64Run =>
                (_isolatedTestRootPrefix is null ? Microsoft.Win32.Registry.LocalMachine : Microsoft.Win32.Registry.CurrentUser,
                 _isolatedTestRootPrefix is null ? ApprovedRun32SubKey : $@"{_isolatedTestRootPrefix}\HKLM\{ApprovedRun32SubKey}"),
            StartupItemSource.CommonStartupFolder =>
                (_isolatedTestRootPrefix is null ? Microsoft.Win32.Registry.LocalMachine : Microsoft.Win32.Registry.CurrentUser,
                 _isolatedTestRootPrefix is null ? ApprovedFolderSubKey : $@"{_isolatedTestRootPrefix}\HKLM\{ApprovedFolderSubKey}"),
            _ => (Microsoft.Win32.Registry.CurrentUser, ResolveUserPath(ApprovedRunSubKey))
        };
    }

    private static void ReadRegistrySource(
        RegistryKey hive,
        string runSubKey,
        string approvedSubKey,
        StartupItemSource source,
        List<RawStartupEntry> destination)
    {
        try
        {
            using RegistryKey? runKey = hive.OpenSubKey(runSubKey, writable: false);
            if (runKey is null)
            {
                return;
            }

            using RegistryKey? approvedKey = hive.OpenSubKey(approvedSubKey, writable: false);

            foreach (string valueName in runKey.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(valueName))
                {
                    continue;
                }

                string command = Convert.ToString(
                    runKey.GetValue(valueName, string.Empty, RegistryValueOptions.DoNotExpandEnvironmentNames),
                    CultureInfo.InvariantCulture) ?? string.Empty;

                StartupOverrideState state = StartupOverrideState.Absent;
                byte[]? rawBytes = null;

                if (approvedKey?.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is byte[] bytes && bytes.Length >= 1)
                {
                    rawBytes = (byte[])bytes.Clone();
                    state = DecodeOverrideState(bytes);
                }

                destination.Add(new RawStartupEntry(valueName, source, command, state, rawBytes));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Ignore unreadable hive subkey in non-elevated context.
        }
    }

    private static void ReadFolderSource(
        string folderPath,
        RegistryKey approvedHive,
        string approvedSubKey,
        StartupItemSource source,
        List<RawStartupEntry> destination)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            return;
        }

        try
        {
            using RegistryKey? approvedKey = approvedHive.OpenSubKey(approvedSubKey, writable: false);
            foreach (string filePath in Directory.EnumerateFiles(folderPath))
            {
                string fileName = Path.GetFileName(filePath);
                if (string.IsNullOrWhiteSpace(fileName) ||
                    string.Equals(fileName, "desktop.ini", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                StartupOverrideState state = StartupOverrideState.Absent;
                byte[]? rawBytes = null;
                if (approvedKey?.GetValue(fileName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is byte[] bytes && bytes.Length >= 1)
                {
                    rawBytes = (byte[])bytes.Clone();
                    state = DecodeOverrideState(bytes);
                }

                destination.Add(new RawStartupEntry(fileName, source, filePath, state, rawBytes));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Ignore unreadable startup directory.
        }
    }

    internal static StartupOverrideState DecodeOverrideState(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return StartupOverrideState.Absent;
        }

        return bytes[0] switch
        {
            0x03 or 0x01 => StartupOverrideState.Disabled,
            0x02 or 0x06 => StartupOverrideState.Enabled,
            _ => StartupOverrideState.Enabled
        };
    }
}
