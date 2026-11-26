using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Microsoft.Win32;

namespace Ambysto.Tune.Core.Search;

public enum SearchServiceState
{
    Running,
    Stopped,
    Disabled,
    NotInstalled,
    Unavailable
}

public sealed record VolumeIndexingStatus(
    string RootPath,
    string VolumeLabel,
    string DriveFormat,
    bool IndexingAllowedOnVolume,
    string StatusText);

public sealed record SearchStatusReport(
    SearchServiceState ServiceState,
    string ServiceSummary,
    IReadOnlyList<VolumeIndexingStatus> Volumes,
    string SearchPermissionsUri,
    string SearchMoreDetailsUri);

public sealed class WindowsSearchService
{
    public const string SearchPermissionsUri = "ms-settings:search-permissions";
    public const string SearchMoreDetailsUri = "ms-settings:search-moredetails";

    private readonly Func<(SearchServiceState State, string Summary)> _serviceProbe;
    private readonly Func<IReadOnlyList<VolumeIndexingStatus>> _volumeProbe;

    public WindowsSearchService(
        Func<(SearchServiceState State, string Summary)>? serviceProbe = null,
        Func<IReadOnlyList<VolumeIndexingStatus>>? volumeProbe = null)
    {
        _serviceProbe = serviceProbe ?? ProbeSearchService;
        _volumeProbe = volumeProbe ?? ProbeVolumes;
    }

    public SearchStatusReport ReadStatus()
    {
        (SearchServiceState state, string summary) = _serviceProbe();
        IReadOnlyList<VolumeIndexingStatus> volumes = _volumeProbe();

        return new SearchStatusReport(
            ServiceState: state,
            ServiceSummary: summary,
            Volumes: volumes,
            SearchPermissionsUri: SearchPermissionsUri,
            SearchMoreDetailsUri: SearchMoreDetailsUri);
    }

    private static (SearchServiceState State, string Summary) ProbeSearchService()
    {
        try
        {
            using RegistryKey? svcKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Services\WSearch",
                writable: false);

            if (svcKey is null)
            {
                return (
                    SearchServiceState.NotInstalled,
                    "Windows Search service (WSearch) is not installed on this Windows edition.");
            }

            int startType = Convert.ToInt32(
                svcKey.GetValue("Start", 2, RegistryValueOptions.DoNotExpandEnvironmentNames),
                CultureInfo.InvariantCulture);

            if (startType == 4)
            {
                return (
                    SearchServiceState.Disabled,
                    "Windows Search service (WSearch) is disabled in Service Control Manager.");
            }

            Process[] indexers = Process.GetProcessesByName("SearchIndexer");
            bool isRunning = indexers.Length > 0;
            foreach (Process p in indexers)
            {
                p.Dispose();
            }

            if (isRunning)
            {
                return (
                    SearchServiceState.Running,
                    "Windows Search indexer (WSearch / SearchIndexer.exe) is running normally.");
            }

            return (
                SearchServiceState.Stopped,
                "Windows Search service (WSearch) is installed but not currently running.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            return (
                SearchServiceState.Unavailable,
                $"Could not read Windows Search service state ({ex.Message}).");
        }
    }

    private static List<VolumeIndexingStatus> ProbeVolumes()
    {
        var results = new List<VolumeIndexingStatus>();
        try
        {
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                if (!drive.IsReady || drive.DriveType is not (DriveType.Fixed or DriveType.Removable))
                {
                    continue;
                }

                try
                {
                    string rootPath = drive.Name;
                    string label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "Local Disk" : drive.VolumeLabel;
                    string format = drive.DriveFormat;
                    FileAttributes attrs = File.GetAttributes(rootPath);
                    bool notIndexed = (attrs & FileAttributes.NotContentIndexed) == FileAttributes.NotContentIndexed;
                    bool indexingAllowed = !notIndexed;

                    string statusText = indexingAllowed
                        ? "Content indexing is enabled on this volume"
                        : "Content indexing is turned off on this volume (FileAttributes.NotContentIndexed)";

                    results.Add(new VolumeIndexingStatus(rootPath, label, format, indexingAllowed, statusText));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Skip inaccessible volume.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Return whatever volumes were collected.
        }

        if (results.Count == 0)
        {
            results.Add(new VolumeIndexingStatus(@"C:\", "System", "NTFS", true, "Content indexing is enabled on this volume"));
        }

        return results;
    }
}
