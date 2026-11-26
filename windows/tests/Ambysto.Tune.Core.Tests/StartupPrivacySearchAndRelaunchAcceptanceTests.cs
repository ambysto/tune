using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Ambysto.Tune.Core.Journal;
using Ambysto.Tune.Core.Privacy;
using Ambysto.Tune.Core.Relaunch;
using Ambysto.Tune.Core.Search;
using Ambysto.Tune.Core.Startup;
using Ambysto.Tune.Core.Tests.TestHelpers;
using Ambysto.Tune.Core.Tweaks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Ambysto.Tune.Core.Tests;

[TestClass]
public sealed class StartupPrivacySearchAndRelaunchAcceptanceTests
{
    private static readonly string[] ExpectedFullRestartCallSequence =
    {
        "TryRequestPoliteExit",
        "WaitForExit:7788:5s",
        "TryStartExplorer",
        "WaitForNewExplorer:7788:10s"
    };

    private static readonly string[] ExpectedTimeoutCallSequence =
    {
        "TryRequestPoliteExit",
        "WaitForExit:7788:5s"
    };
    [TestMethod]
    public void StartupManagerClassifiesSourcesAndRisksAndJournalsBeforeWritingStartupApproved()
    {
        using var tempDir = new TemporaryTestDirectory();
        var startupStore = new FakeStartupApprovedStore();
        DateTimeOffset now = new(2026, 10, 25, 15, 0, 0, TimeSpan.Zero);
        var journal = new JournalStore(tempDir.Path, () => now);

        const string oneDriveCmd = "\"C:\\Users\\alice\\AppData\\Local\\Microsoft\\OneDrive\\OneDrive.exe\" /background";
        const string googleUpdaterCmd = "\"C:\\Users\\alice\\AppData\\Local\\Google\\GoogleUpdater\\157.0.8089.0\\updater.exe\" --system-check";
        const string securityHealthCmd = "%windir%\\system32\\SecurityHealthSystray.exe";

        startupStore.AddOrReplaceEntry("OneDrive", StartupItemSource.CurrentUserRun, oneDriveCmd, StartupOverrideState.Absent);
        startupStore.AddOrReplaceEntry("GoogleUpdaterTaskUser157.0.8089.0", StartupItemSource.CurrentUserRun, googleUpdaterCmd, StartupOverrideState.Enabled, new byte[] { 0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
        startupStore.AddOrReplaceEntry("SecurityHealth", StartupItemSource.LocalMachineRun, securityHealthCmd, StartupOverrideState.Absent);
        startupStore.AddOrReplaceEntry("AdminTool.lnk", StartupItemSource.CommonStartupFolder, @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Startup\AdminTool.lnk", StartupOverrideState.Absent);

        var manager = new StartupManager(startupStore, journal, clock: () => now, osVersionString: "10.0.26100");
        IReadOnlyList<StartupItemRow> rows = manager.ListItems();
        Assert.AreEqual(4, rows.Count);

        StartupItemRow oneDriveRow = rows.Single(r => string.Equals(r.Name, "OneDrive", StringComparison.Ordinal));
        Assert.AreEqual(StartupCapabilityBadge.CanToggleHere, oneDriveRow.Badge);
        Assert.IsTrue(oneDriveRow.CanToggle);
        Assert.IsTrue(oneDriveRow.IsEnabled);
        Assert.AreEqual(TweakRiskLevel.Low, oneDriveRow.Risk);

        StartupItemRow updaterRow = rows.Single(r => r.Name.Contains("GoogleUpdater", StringComparison.Ordinal));
        Assert.AreEqual(StartupCapabilityBadge.CanToggleHere, updaterRow.Badge);
        Assert.IsTrue(updaterRow.CanToggle);
        Assert.AreEqual(TweakRiskLevel.Medium, updaterRow.Risk, "Updater items must be classified as Medium risk.");
        Assert.IsTrue(
            updaterRow.ConsequenceLine.Contains("security fixes", StringComparison.OrdinalIgnoreCase),
            $"Updater ConsequenceLine must mention security fixes, got '{updaterRow.ConsequenceLine}'.");

        StartupItemRow adminFolderRow = rows.Single(r => string.Equals(r.Name, "AdminTool.lnk", StringComparison.Ordinal));
        Assert.AreEqual(StartupCapabilityBadge.InstalledByAdministratorReadOnly, adminFolderRow.Badge);
        Assert.IsFalse(adminFolderRow.CanToggle);

        StartupItemRow secHealthRow = rows.Single(r => string.Equals(r.Name, "SecurityHealth", StringComparison.Ordinal));
        Assert.IsFalse(secHealthRow.CanToggle);

        // Refusals for read-only and system entries.
        StartupToggleResult refusedAdmin = manager.ToggleItem(adminFolderRow.ItemId, targetEnabled: false);
        Assert.AreEqual(StartupToggleOutcome.RefusedReadOnlySource, refusedAdmin.Outcome);

        StartupToggleResult refusedSystem = manager.ToggleItem(secHealthRow.ItemId, targetEnabled: false);
        Assert.IsTrue(
            refusedSystem.Outcome is StartupToggleOutcome.RefusedSystemEntry or StartupToggleOutcome.RefusedReadOnlySource,
            $"Expected RefusedSystemEntry or RefusedReadOnlySource for SecurityHealth, got {refusedSystem.Outcome}.");

        // Hand mutation (g): Toggling a user item MUST flush a Capturing journal entry to disk BEFORE TryWriteOverride is called.
        bool writeOverrideCallbackFired = false;
        startupStore.OnBeforeWriteOverride = (source, name, targetState) =>
        {
            writeOverrideCallbackFired = true;
            Assert.AreEqual(StartupItemSource.CurrentUserRun, source);
            Assert.AreEqual("OneDrive", name);
            Assert.AreEqual(StartupOverrideState.Disabled, targetState);

            Assert.IsTrue(File.Exists(journal.JournalJsonlPath), "journal.jsonl must exist on disk before TryWriteOverride.");
            var diskJournal = new JournalStore(tempDir.Path, () => now);
            IReadOnlyList<JournalEntry> diskEntries = diskJournal.GetAllEntries();
            Assert.AreEqual(1, diskEntries.Count, "Expected 1 journal entry on disk before TryWriteOverride.");
            Assert.AreEqual(JournalEntryStatus.Capturing, diskEntries[0].Status, "Journal entry must be Capturing before TryWriteOverride.");
            Assert.AreEqual(JournalEntryKind.StartupItem, diskEntries[0].Kind);
            JournalStartupRecord? startupRecord = diskEntries[0].Startup;
            Assert.IsNotNull(startupRecord);
            Assert.AreEqual(StartupOverrideState.Absent, startupRecord.OriginalOverride);
        };

        StartupToggleResult disableResult = manager.ToggleItem(oneDriveRow.ItemId, targetEnabled: false);
        Assert.IsTrue(writeOverrideCallbackFired, "Expected OnBeforeWriteOverride callback to fire.");
        Assert.AreEqual(StartupToggleOutcome.Applied, disableResult.Outcome);

        RawStartupEntry? storedAfterDisable = startupStore.GetEntry(StartupItemSource.CurrentUserRun, "OneDrive");
        Assert.IsNotNull(storedAfterDisable);
        Assert.AreEqual(StartupOverrideState.Disabled, storedAfterDisable.OverrideState);
        Assert.IsNotNull(storedAfterDisable.RawApprovedBytes);
        Assert.AreEqual((byte)0x03, storedAfterDisable.RawApprovedBytes[0]);
        Assert.AreEqual(oneDriveCmd, storedAfterDisable.CommandOrPath, "Underlying Run command must never be modified.");

        // Turning OneDrive back on restores the active journal entry rather than creating a new entry.
        startupStore.OnBeforeWriteOverride = null;
        now = now.AddMinutes(1);
        StartupToggleResult reEnableResult = manager.ToggleItem(oneDriveRow.ItemId, targetEnabled: true);
        Assert.AreEqual(StartupToggleOutcome.Restored, reEnableResult.Outcome);
        Assert.AreEqual(0, journal.GetActiveEntriesNewestFirst().Count);

        RawStartupEntry? storedAfterRestore = startupStore.GetEntry(StartupItemSource.CurrentUserRun, "OneDrive");
        Assert.IsNotNull(storedAfterRestore);
        Assert.IsTrue(
            storedAfterRestore.OverrideState is StartupOverrideState.Absent or StartupOverrideState.Enabled,
            "Restored override state must return to Absent (or Enabled).");
    }

    [TestMethod]
    public void Win32StartupApprovedStoreReadsAndWritesIsolatedRegistryAndTempStartupFoldersWithoutTouchingRealKeys()
    {
        using var tempDir = new TemporaryTestDirectory();
        using var regScope = new IsolatedRegistryTestScope();

        string userStartupDir = tempDir.CreateSubdirectory("UserStartup");
        string commonStartupDir = tempDir.CreateSubdirectory("CommonStartup");

        string userShortcutPath = Path.Combine(userStartupDir, "MyUserApp.lnk");
        File.WriteAllBytes(userShortcutPath, new byte[] { 0x4C, 0x00, 0x00, 0x00 });

        string runSubKey = $@"{regScope.RootPrefix}\Software\Microsoft\Windows\CurrentVersion\Run";
        using (RegistryKey? key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(runSubKey, writable: true))
        {
            Assert.IsNotNull(key);
            key.SetValue("TestUserAgent", "\"C:\\Program Files\\TestAgent\\agent.exe\" --quiet", RegistryValueKind.String);
        }

        var store = new Win32StartupApprovedStore(
            isolatedTestRootPrefix: regScope.RootPrefix,
            userStartupFolder: userStartupDir,
            commonStartupFolder: commonStartupDir);

        IReadOnlyList<RawStartupEntry> entries = store.ReadAllEntries();
        Assert.IsTrue(entries.Any(e => e.Source == StartupItemSource.CurrentUserRun && string.Equals(e.Name, "TestUserAgent", StringComparison.Ordinal)));
        Assert.IsTrue(entries.Any(e => e.Source == StartupItemSource.CurrentUserStartupFolder && string.Equals(e.Name, "MyUserApp.lnk", StringComparison.Ordinal)));

        DateTimeOffset now = new(2026, 10, 25, 15, 30, 0, TimeSpan.Zero);
        Assert.IsTrue(store.TryWriteOverride(StartupItemSource.CurrentUserRun, "TestUserAgent", StartupOverrideState.Disabled, null, now, out string? err1), err1);

        Assert.IsTrue(store.TryReadLiveOverride(StartupItemSource.CurrentUserRun, "TestUserAgent", out StartupOverrideState stateAfterDisable, out byte[]? disabledBytes));
        Assert.AreEqual(StartupOverrideState.Disabled, stateAfterDisable);
        Assert.IsNotNull(disabledBytes);
        Assert.AreEqual(12, disabledBytes.Length);
        Assert.AreEqual((byte)0x03, disabledBytes[0]);

        Assert.IsTrue(store.TryWriteOverride(StartupItemSource.CurrentUserRun, "TestUserAgent", StartupOverrideState.Enabled, null, now, out string? err2), err2);
        Assert.IsTrue(store.TryReadLiveOverride(StartupItemSource.CurrentUserRun, "TestUserAgent", out StartupOverrideState stateAfterEnable, out byte[]? enabledBytes));
        Assert.AreEqual(StartupOverrideState.Enabled, stateAfterEnable);
        Assert.IsNotNull(enabledBytes);
        Assert.AreEqual((byte)0x02, enabledBytes[0]);

        // Restoring Absent removes the StartupApproved value while leaving the Run value intact.
        Assert.IsTrue(store.TryWriteOverride(StartupItemSource.CurrentUserRun, "TestUserAgent", StartupOverrideState.Absent, null, now, out string? err3), err3);
        Assert.IsTrue(store.TryReadLiveOverride(StartupItemSource.CurrentUserRun, "TestUserAgent", out StartupOverrideState stateAfterAbsent, out _));
        Assert.AreEqual(StartupOverrideState.Absent, stateAfterAbsent);

        using (RegistryKey? verifyRunKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runSubKey, writable: false))
        {
            Assert.IsNotNull(verifyRunKey);
            Assert.AreEqual("\"C:\\Program Files\\TestAgent\\agent.exe\" --quiet", verifyRunKey.GetValue("TestUserAgent"));
        }
        Assert.IsTrue(File.Exists(userShortcutPath), "User Startup shortcut file must remain untouched.");
    }

    [TestMethod]
    public void PrivacyCatalogAndPrivacyReviewStorePersistReviewedDatesAndLinkAssociatedTweaks()
    {
        using var tempDir = new TemporaryTestDirectory();
        IReadOnlyList<PrivacyCardDefinition> cards = PrivacyCatalog.All;
        Assert.AreEqual(8, cards.Count, "Expected 8 Windows 11 privacy cards in PrivacyCatalog.All.");

        foreach (PrivacyCardDefinition card in cards)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(card.Id));
            Assert.IsFalse(string.IsNullOrWhiteSpace(card.Title));
            Assert.IsTrue(card.SettingsUri.StartsWith("ms-settings:privacy-", StringComparison.Ordinal), $"Card '{card.Id}' URI '{card.SettingsUri}' must start with ms-settings:privacy-.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(card.Meaning));
            Assert.IsFalse(string.IsNullOrWhiteSpace(card.WhoNeedsIt));
            Assert.IsFalse(string.IsNullOrWhiteSpace(card.WhatToLookFor));
        }

        var prefStore = new FakePreferenceStore();
        var journal = new JournalStore(tempDir.Path);
        var engine = new TweakEngine(prefStore, journal, isElevatedProvider: () => false);
        var reviewStore = new PrivacyReviewStore(tempDir.Path);

        string firstCardId = cards[0].Id;
        Assert.IsNull(reviewStore.GetReviewedDate(firstCardId));

        IReadOnlyList<PrivacyCardView> initialViews = reviewStore.BuildViews(engine);
        Assert.AreEqual(8, initialViews.Count);
        Assert.AreEqual("Not reviewed yet", initialViews[0].ReviewedLabel);

        reviewStore.MarkReviewed(firstCardId, new DateOnly(2026, 10, 25));
        Assert.AreEqual("2026-10-25", reviewStore.GetReviewedDate(firstCardId));

        // Verify persistence across a fresh PrivacyReviewStore instance.
        var reloadedStore = new PrivacyReviewStore(tempDir.Path);
        Assert.AreEqual("2026-10-25", reloadedStore.GetReviewedDate(firstCardId));
        IReadOnlyList<PrivacyCardView> updatedViews = reloadedStore.BuildViews(engine);
        Assert.AreEqual("Reviewed on 2026-10-25", updatedViews[0].ReviewedLabel);
        Assert.IsTrue(updatedViews.Any(v => v.AssociatedTweak is not null), "Expected at least one privacy card to expose an associated preference tweak.");
    }

    [TestMethod]
    public void WindowsSearchServiceReportsServiceAndVolumeIndexingStatusWithoutThrowing()
    {
        var injectedService = new WindowsSearchService(
            serviceProbe: () => (SearchServiceState.NotInstalled, "Windows Search service (WSearch) is not installed on this edition."),
            volumeProbe: () => new[]
            {
                new VolumeIndexingStatus(@"C:\", "System", "NTFS", true, "Indexing enabled"),
                new VolumeIndexingStatus(@"D:\", "Data", "NTFS", false, "Not content indexed")
            });

        SearchStatusReport injectedReport = injectedService.ReadStatus();
        Assert.AreEqual(SearchServiceState.NotInstalled, injectedReport.ServiceState);
        Assert.AreEqual(2, injectedReport.Volumes.Count);
        Assert.AreEqual(WindowsSearchService.SearchPermissionsUri, injectedReport.SearchPermissionsUri);
        Assert.AreEqual(WindowsSearchService.SearchMoreDetailsUri, injectedReport.SearchMoreDetailsUri);

        // Live read-only probe must never throw even when WSearch is absent on Enterprise LTSC.
        var liveService = new WindowsSearchService();
        SearchStatusReport liveReport = liveService.ReadStatus();
        Assert.IsFalse(string.IsNullOrWhiteSpace(liveReport.ServiceSummary));
        Assert.IsNotNull(liveReport.Volumes);
        Assert.IsTrue(liveReport.Volumes.Count >= 1, "Expected at least one mounted volume from live WindowsSearchService.");
    }

    [TestMethod]
    public void ExplorerRestarterPerformsPoliteExitAndRestartOrRefusesOnTimeoutAndSupportsDryRun()
    {
        var fakeController = new FakeExplorerProcessController
        {
            ExplorerPidToReturn = 7788,
            RequestPoliteExitResult = true,
            WaitForExitResult = true,
            StartExplorerResult = true,
            WaitForNewExplorerResult = true
        };

        var restarter = new ExplorerRestarter(fakeController, dryRun: false);
        ExplorerRestartResult okResult = restarter.RestartPolite();
        Assert.AreEqual(ExplorerRestartStatus.Restarted, okResult.Status);
        CollectionAssert.AreEqual(
            ExpectedFullRestartCallSequence,
            fakeController.Calls.ToArray());

        // Timeout waiting for polite exit does not forcefully kill or start a second Explorer.
        var timeoutController = new FakeExplorerProcessController
        {
            ExplorerPidToReturn = 7788,
            RequestPoliteExitResult = true,
            WaitForExitResult = false
        };
        var timeoutRestarter = new ExplorerRestarter(timeoutController, dryRun: false);
        ExplorerRestartResult timeoutResult = timeoutRestarter.RestartPolite();
        Assert.AreEqual(ExplorerRestartStatus.RefusedDidNotExitInTime, timeoutResult.Status);
        CollectionAssert.AreEqual(
            ExpectedTimeoutCallSequence,
            timeoutController.Calls.ToArray());

        // Dry-run mode prints without calling the controller.
        var dryRunController = new FakeExplorerProcessController();
        var dryRunRestarter = new ExplorerRestarter(dryRunController, dryRun: true);
        ExplorerRestartResult dryRunResult = dryRunRestarter.RestartPolite();
        Assert.AreEqual(ExplorerRestartStatus.DryRunPrinted, dryRunResult.Status);
        Assert.AreEqual(0, dryRunController.Calls.Count);
    }
}
