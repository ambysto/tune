using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using Ambysto.Tune.Core.Journal;
using Ambysto.Tune.Core.Registry;
using Ambysto.Tune.Core.Tests.TestHelpers;
using Ambysto.Tune.Core.Tweaks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Ambysto.Tune.Core.Tests;

[TestClass]
public sealed class JournalRestoreAndRefusalAcceptanceTests
{
    private static readonly string[] ExpectedReverseRestoreOrder =
    {
        "kb.prtscn_snipping",
        "theme.dark_apps",
        "explorer.show_hidden"
    };
    [TestMethod]
    public void WriteAheadJournalFlushesCapturingBeforeStoreWriteAndUpdatesToAppliedAfterVerification()
    {
        using var tempDir = new TemporaryTestDirectory();
        var store = new FakePreferenceStore();
        DateTimeOffset now = new(2026, 10, 25, 12, 0, 0, TimeSpan.Zero);
        var journal = new JournalStore(tempDir.Path, () => now);
        var engine = new TweakEngine(store, journal, isElevatedProvider: () => false, clock: () => now);

        TweakDefinition tweak = TweakCatalog.ById["explorer.show_hidden"];
        TweakWriteSpec writeSpec = tweak.Writes[0];
        TypedTweakValue preExistingValue = FakePreferenceStore.CreateDifferentValue(writeSpec.TargetValue);
        store.SetPresent(writeSpec.Domain, writeSpec.Key, preExistingValue);

        bool callbackInvoked = false;
        store.OnBeforeWrite = (domain, key, _) =>
        {
            callbackInvoked = true;
            Assert.AreEqual(writeSpec.Domain, domain);
            Assert.AreEqual(writeSpec.Key, key);

            // Hand mutation (a): journal.jsonl MUST already exist on disk with Status == Capturing BEFORE TryWriteExact mutates the store.
            Assert.IsTrue(File.Exists(journal.JournalJsonlPath), "journal.jsonl must exist on disk before TryWriteExact is called.");
            var diskReader = new JournalStore(tempDir.Path, () => now);
            IReadOnlyList<JournalEntry> diskEntries = diskReader.GetAllEntries();
            Assert.AreEqual(1, diskEntries.Count, "Expected exactly 1 journal entry on disk at the moment TryWriteExact is called.");
            Assert.AreEqual(JournalEntryStatus.Capturing, diskEntries[0].Status, "Journal entry on disk must be in Capturing state before store write.");
            Assert.AreEqual("explorer.show_hidden", diskEntries[0].TweakId);
            Assert.IsFalse(diskEntries[0].Writes[0].Original.Absent);
            Assert.IsTrue(preExistingValue.ValueEquals(diskEntries[0].Writes[0].Original.Value));
        };

        TweakOperationResult result = engine.ApplyToggleOn("explorer.show_hidden");
        Assert.IsTrue(callbackInvoked, "Expected OnBeforeWrite to fire during ApplyToggleOn.");
        Assert.AreEqual(TweakOperationStatus.Applied, result.Status);

        var postApplyReader = new JournalStore(tempDir.Path, () => now);
        IReadOnlyList<JournalEntry> finalEntries = postApplyReader.GetAllEntries();
        Assert.AreEqual(1, finalEntries.Count);
        Assert.AreEqual(JournalEntryStatus.Applied, finalEntries[0].Status);
        Assert.IsTrue(File.Exists(journal.RestoreScriptPath), "restore.ps1 must be written after apply.");
    }

    [TestMethod]
    public void VerificationMismatchRollsBackStoreToOriginalAndMarksJournalEntryFailed()
    {
        using var tempDir = new TemporaryTestDirectory();
        var store = new FakePreferenceStore();
        DateTimeOffset now = new(2026, 10, 25, 12, 10, 0, TimeSpan.Zero);
        var journal = new JournalStore(tempDir.Path, () => now);
        var engine = new TweakEngine(store, journal, isElevatedProvider: () => false, clock: () => now);

        TweakDefinition tweak = TweakCatalog.ById["explorer.show_hidden"];
        TweakWriteSpec writeSpec = tweak.Writes[0];
        TypedTweakValue originalValue = FakePreferenceStore.CreateDifferentValue(writeSpec.TargetValue);
        store.SetPresent(writeSpec.Domain, writeSpec.Key, originalValue);

        // Hand mutation (b): corrupt the post-write verification read so ReadExact returns a mismatched value.
        store.CorruptNextVerificationRead(writeSpec.Domain, writeSpec.Key);

        TweakOperationResult result = engine.ApplyToggleOn("explorer.show_hidden");
        Assert.AreEqual(TweakOperationStatus.RefusedVerificationMismatch, result.Status);

        // Store must be rolled back to the captured original value.
        PreferenceReadResult afterRollback = store.ReadExact(writeSpec.Domain, writeSpec.Key);
        Assert.AreEqual(PreferenceReadStatus.Present, afterRollback.Status);
        Assert.IsTrue(originalValue.ValueEquals(afterRollback.Value), "Store must be rolled back to original value on verification mismatch.");

        // Journal entry must be marked Failed with a failure description.
        IReadOnlyList<JournalEntry> entries = journal.GetAllEntries();
        Assert.AreEqual(1, entries.Count);
        Assert.AreEqual(JournalEntryStatus.Failed, entries[0].Status);
        Assert.IsFalse(string.IsNullOrWhiteSpace(entries[0].Failure));
    }

    [TestMethod]
    public void CrashRecoveryDetectsInterruptedCapturingEntryAndRestoresCapturedOriginal()
    {
        using var tempDir = new TemporaryTestDirectory();
        var store = new FakePreferenceStore();
        DateTimeOffset now = new(2026, 10, 25, 12, 20, 0, TimeSpan.Zero);
        var journal = new JournalStore(tempDir.Path, () => now);

        TweakDefinition tweak = TweakCatalog.ById["explorer.show_extensions"];
        TweakWriteSpec writeSpec = tweak.Writes[0];

        // Simulate a crash after writing the Capturing entry and mutating the key, before marking Applied.
        var capturingEntry = new JournalEntry(
            Id: "interrupted-entry-001",
            TweakId: tweak.Id,
            Kind: JournalEntryKind.Preference,
            Direction: JournalDirection.On,
            ChoiceId: null,
            Failure: null,
            Status: JournalEntryStatus.Capturing,
            AppliedAt: now,
            RestoredAt: null,
            OsVersion: "10.0.26100",
            Writes: new[]
            {
                new JournalWriteRecord(
                    writeSpec.Domain,
                    writeSpec.Key,
                    JournalValueRecord.AbsentValue,
                    JournalValueRecord.FromPresent(writeSpec.TargetValue))
            });

        Assert.IsTrue(journal.TryWriteCapturing(capturingEntry, out string? err), err);
        store.SetPresent(writeSpec.Domain, writeSpec.Key, writeSpec.TargetValue);

        // New launch detects the interrupted entry and recovers it.
        var restartedJournal = new JournalStore(tempDir.Path, () => now.AddMinutes(1));
        var restartedEngine = new TweakEngine(store, restartedJournal, isElevatedProvider: () => false, clock: () => now.AddMinutes(1));

        IReadOnlyList<JournalEntry> interrupted = restartedEngine.DetectInterruptedEntries();
        Assert.AreEqual(1, interrupted.Count);
        Assert.AreEqual("interrupted-entry-001", interrupted[0].Id);

        TweakOperationResult recovery = restartedEngine.RecoverInterruptedEntry("interrupted-entry-001");
        Assert.AreEqual(TweakOperationStatus.Restored, recovery.Status);
        Assert.AreEqual(PreferenceReadStatus.Absent, store.ReadExact(writeSpec.Domain, writeSpec.Key).Status);
        Assert.AreEqual(0, restartedEngine.DetectInterruptedEntries().Count);
    }

    [TestMethod]
    public void NewerJournalFormatIsRefusedWithoutModifyingJournalFilesOnDisk()
    {
        using var tempDir = new TemporaryTestDirectory();
        string jsonPath = Path.Combine(tempDir.Path, "journal.json");
        string jsonlPath = Path.Combine(tempDir.Path, "journal.jsonl");

        byte[] futureJsonBytes = Encoding.UTF8.GetBytes("{\"format\":2,\"entries\":[]}\n");
        byte[] futureJsonlBytes = Encoding.UTF8.GetBytes("{\"format\":2}\n");
        File.WriteAllBytes(jsonPath, futureJsonBytes);
        File.WriteAllBytes(jsonlPath, futureJsonlBytes);

        var store = new FakePreferenceStore();
        var journal = new JournalStore(tempDir.Path);
        Assert.IsTrue(journal.IsRefusedNewerFormat, "Expected JournalStore to flag format 2 as refused.");
        Assert.IsFalse(string.IsNullOrWhiteSpace(journal.RefusalMessage));

        var engine = new TweakEngine(store, journal, isElevatedProvider: () => false);
        TweakOperationResult result = engine.ApplyToggleOn("explorer.show_hidden");
        Assert.AreEqual(TweakOperationStatus.RefusedJournalFormatTooNew, result.Status);

        CollectionAssert.AreEqual(futureJsonBytes, File.ReadAllBytes(jsonPath), "journal.json must remain byte-identical when format > 1.");
        CollectionAssert.AreEqual(futureJsonlBytes, File.ReadAllBytes(jsonlPath), "journal.jsonl must remain byte-identical when format > 1.");
    }

    [TestMethod]
    public void RefusalBoundariesRejectElevatedPolicyPerMachineUnreadableUnsupportedAndUnknownTweaks()
    {
        using var tempDir = new TemporaryTestDirectory();
        var store = new FakePreferenceStore();
        var journal = new JournalStore(tempDir.Path);

        // Hand mutation (c) part 1: Elevated process guard.
        var elevatedEngine = new TweakEngine(store, journal, isElevatedProvider: () => true);
        TweakOperationResult elevatedResult = elevatedEngine.ApplyToggleOn("explorer.show_hidden");
        Assert.AreEqual(TweakOperationStatus.RefusedElevatedProcess, elevatedResult.Status);
        Assert.AreEqual(0, journal.GetAllEntries().Count);

        var standardEngine = new TweakEngine(store, journal, isElevatedProvider: () => false);

        // Unknown tweak ID.
        Assert.AreEqual(TweakOperationStatus.RefusedUnknownTweak, standardEngine.ApplyToggleOn("does.not_exist").Status);

        // Hand mutation (c) part 2: Group Policy lock guard.
        store.SetPolicyLocked("priv.no_windows_tips", "Locked by HKLM\\Software\\Policies\\Microsoft\\Windows\\CloudContent");
        TweakOperationResult policyResult = standardEngine.ApplyToggleOn("priv.no_windows_tips");
        Assert.AreEqual(TweakOperationStatus.RefusedManagedByPolicy, policyResult.Status);

        // Per-machine override guard.
        TweakDefinition darkApps = TweakCatalog.ById["theme.dark_apps"];
        store.SetMachineOverride(darkApps.Writes[0].Domain, darkApps.Writes[0].Key);
        TweakOperationResult machineResult = standardEngine.ApplyToggleOn("theme.dark_apps");
        Assert.AreEqual(TweakOperationStatus.RefusedSetPerMachine, machineResult.Status);

        // Unreadable original guard.
        TweakDefinition hideWidgets = TweakCatalog.ById["taskbar.hide_widgets"];
        store.SetUnreadable(hideWidgets.Writes[0].Domain, hideWidgets.Writes[0].Key);
        TweakOperationResult unreadableResult = standardEngine.ApplyToggleOn("taskbar.hide_widgets");
        Assert.AreEqual(TweakOperationStatus.RefusedUnreadableOriginal, unreadableResult.Status);

        // Unsupported value type guard (REG_BINARY).
        TweakDefinition showSeconds = TweakCatalog.ById["taskbar.show_seconds"];
        store.SetUnsupportedType(showSeconds.Writes[0].Domain, showSeconds.Writes[0].Key, "REG_BINARY");
        TweakOperationResult unsupportedResult = standardEngine.ApplyToggleOn("taskbar.show_seconds");
        Assert.AreEqual(TweakOperationStatus.RefusedUnsupportedValueType, unsupportedResult.Status);
        Assert.IsTrue(unsupportedResult.Message.Contains("REG_BINARY", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    [TestCategory("Admin")]
    public void RealElevatedProcessIsRefusedByEngineAndStore()
    {
        using var tempDir = new TemporaryTestDirectory();
        using var regScope = new IsolatedRegistryTestScope();

        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        bool isActuallyAdmin = principal.IsInRole(WindowsBuiltInRole.Administrator);

        Func<bool>? provider = isActuallyAdmin ? null : () => true;
        var store = new Win32RegistryPreferenceStore(isolatedTestRootPrefix: regScope.RootPrefix, isElevatedProvider: provider);
        var journal = new JournalStore(tempDir.Path);
        var engine = new TweakEngine(store, journal, isElevatedProvider: provider);

        TweakOperationResult engineResult = engine.ApplyToggleOn("explorer.show_hidden");
        Assert.AreEqual(TweakOperationStatus.RefusedElevatedProcess, engineResult.Status);

        TweakWriteSpec writeSpec = TweakCatalog.ById["explorer.show_hidden"].Writes[0];
        bool storeWrite = store.TryWriteExact(writeSpec.Domain, writeSpec.Key, writeSpec.TargetValue, out string? errorMessage);
        Assert.IsFalse(storeWrite, "Win32RegistryPreferenceStore must refuse writes when running elevated.");
        Assert.IsFalse(string.IsNullOrWhiteSpace(errorMessage));
    }

    [TestMethod]
    public void Win32RegistryPreferenceStoreEnforcesAllowListAndNeverTouchListAndRoundTripsIsolatedKeys()
    {
        using var regScope = new IsolatedRegistryTestScope();
        var store = new Win32RegistryPreferenceStore(isolatedTestRootPrefix: regScope.RootPrefix, isElevatedProvider: () => false);

        // Hand mutation (d): Non-allowed fake domain and never-touch security domains must be refused.
        const string fakeDomain = @"Software\Ambysto\TuneTests\FakeNotAllowed";
        Assert.IsFalse(TweakCatalog.IsAllowedDomainKey(fakeDomain, "SomeValue"));
        Assert.IsFalse(store.TryWriteExact(fakeDomain, "SomeValue", TypedTweakValue.FromInt(1), out _));
        Assert.IsFalse(store.TryDeleteExact(fakeDomain, "SomeValue", out _));

        (string Domain, string Key)[] neverTouchSamples =
        {
            (@"Software\Microsoft\Windows Defender", "DisableAntiSpyware"),
            (@"Software\Policies\Microsoft\Windows Defender", "DisableAntiSpyware"),
            (@"System\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\StandardProfile", "EnableFirewall"),
            (@"Software\Microsoft\Windows\CurrentVersion\Explorer", "SmartScreenEnabled"),
            (@"Software\Policies\Microsoft\FVE", "UseAdvancedStartup"),
            (@"Software\Policies\Microsoft\Windows\WindowsUpdate\AU", "NoAutoUpdate"),
            (@"Software\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA")
        };

        foreach ((string domain, string key) in neverTouchSamples)
        {
            Assert.IsTrue(
                TweakCatalog.IsNeverTouchSecurityKey(domain, key),
                $"Expected ({domain}, {key}) to be recognized as a NeverTouchSecurityKey.");
            Assert.IsFalse(
                store.TryWriteExact(domain, key, TypedTweakValue.FromInt(0), out _),
                $"Win32RegistryPreferenceStore must refuse writing never-touch key ({domain}, {key}).");
            Assert.IsFalse(
                store.TryDeleteExact(domain, key, out _),
                $"Win32RegistryPreferenceStore must refuse deleting never-touch key ({domain}, {key}).");
        }

        // Round-trip allowed catalog key inside the isolated test prefix.
        TweakWriteSpec allowedSpec = TweakCatalog.ById["explorer.show_hidden"].Writes[0];
        Assert.AreEqual(PreferenceReadStatus.Absent, store.ReadExact(allowedSpec.Domain, allowedSpec.Key).Status);

        Assert.IsTrue(store.TryWriteExact(allowedSpec.Domain, allowedSpec.Key, allowedSpec.TargetValue, out string? writeErr), writeErr);
        store.Flush(allowedSpec.Domain);

        PreferenceReadResult readBack = store.ReadExact(allowedSpec.Domain, allowedSpec.Key);
        Assert.AreEqual(PreferenceReadStatus.Present, readBack.Status);
        Assert.IsTrue(allowedSpec.TargetValue.ValueEquals(readBack.Value));

        Assert.IsTrue(store.TryDeleteExact(allowedSpec.Domain, allowedSpec.Key, out string? delErr), delErr);
        Assert.AreEqual(PreferenceReadStatus.Absent, store.ReadExact(allowedSpec.Domain, allowedSpec.Key).Status);

        // Also round-trip a String catalog key (shot.folder) inside the isolated test prefix.
        TweakWriteSpec folderSpec = TweakCatalog.ById["shot.folder"].Writes[0];
        TypedTweakValue folderVal = TypedTweakValue.FromString(@"C:\Users\alice\Pictures\ScreenshotsTest");
        Assert.IsTrue(store.TryWriteExact(folderSpec.Domain, folderSpec.Key, folderVal, out string? strErr), strErr);
        PreferenceReadResult folderRead = store.ReadExact(folderSpec.Domain, folderSpec.Key);
        Assert.AreEqual(PreferenceReadStatus.Present, folderRead.Status);
        Assert.IsTrue(folderVal.ValueEquals(folderRead.Value));
        Assert.IsTrue(store.TryDeleteExact(folderSpec.Domain, folderSpec.Key, out _));
    }

    [TestMethod]
    public void DriftDetectionSingleRestoreAndRestoreAllEnforceConfirmationAndNewestFirstOrder()
    {
        using var tempDir = new TemporaryTestDirectory();
        var store = new FakePreferenceStore();
        DateTimeOffset currentClock = new(2026, 10, 25, 13, 0, 0, TimeSpan.Zero);
        var journal = new JournalStore(tempDir.Path, () => currentClock);
        var engine = new TweakEngine(store, journal, isElevatedProvider: () => false, clock: () => currentClock);

        // Apply 3 tweaks at strictly increasing timestamps.
        TweakOperationResult apply1 = engine.ApplyToggleOn("explorer.show_hidden"); // 13:00:00Z, ExplorerRelaunch
        Assert.AreEqual(TweakOperationStatus.Applied, apply1.Status);

        currentClock = currentClock.AddMinutes(1);
        TweakOperationResult apply2 = engine.ApplyToggleOn("theme.dark_apps"); // 13:01:00Z, Immediate
        Assert.AreEqual(TweakOperationStatus.Applied, apply2.Status);

        currentClock = currentClock.AddMinutes(1);
        TweakOperationResult apply3 = engine.ApplyToggleOn("kb.prtscn_snipping"); // 13:02:00Z, Immediate
        Assert.AreEqual(TweakOperationStatus.Applied, apply3.Status);

        // Simulate external drift on theme.dark_apps.
        TweakWriteSpec darkAppsWrite = TweakCatalog.ById["theme.dark_apps"].Writes[0];
        TypedTweakValue externalValue = FakePreferenceStore.CreateDifferentValue(darkAppsWrite.TargetValue);
        store.SetPresent(darkAppsWrite.Domain, darkAppsWrite.Key, externalValue);

        IReadOnlyList<DriftedEntryInfo> drifted = engine.CheckDrift();
        Assert.AreEqual(1, drifted.Count);
        Assert.AreEqual(apply2.JournalEntryId, drifted[0].Entry.Id);

        // Hand mutation (e) part 1: Single restore without allowOverwriteDrift must require confirmation and not overwrite.
        TweakOperationResult singleRefused = engine.RestoreEntry(apply2.JournalEntryId!, allowOverwriteDrift: false);
        Assert.AreEqual(TweakOperationStatus.DriftConfirmationRequired, singleRefused.Status);
        Assert.IsTrue(externalValue.ValueEquals(store.ReadExact(darkAppsWrite.Domain, darkAppsWrite.Key).Value));

        TweakOperationResult toggleOffRefused = engine.ApplyToggleOff("theme.dark_apps", allowOverwriteDrift: false);
        Assert.AreEqual(TweakOperationStatus.DriftConfirmationRequired, toggleOffRefused.Status);

        // RestoreAll without confirmedDriftedEntryIds and skipDriftedEntries: false prompts for drift confirmation first.
        RestoreAllReport promptReport = engine.RestoreAll(confirmedDriftedEntryIds: null, skipDriftedEntries: false);
        Assert.IsTrue(promptReport.RequiresDriftConfirmation);
        Assert.AreEqual(1, promptReport.DriftedEntries.Count);
        Assert.AreEqual(0, promptReport.Results.Count);

        // Hand mutation (e) part 2: RestoreAll with confirmed drifted entry restores all 3 in reverse AppliedAt order (newest first).
        currentClock = currentClock.AddMinutes(1);
        var confirmedSet = new HashSet<string>(StringComparer.Ordinal) { apply2.JournalEntryId! };
        RestoreAllReport restoreAllReport = engine.RestoreAll(confirmedDriftedEntryIds: confirmedSet, skipDriftedEntries: false);

        Assert.IsFalse(restoreAllReport.RequiresDriftConfirmation);
        Assert.AreEqual(3, restoreAllReport.Results.Count);
        CollectionAssert.AreEqual(
            ExpectedReverseRestoreOrder,
            restoreAllReport.Results.Select(r => r.TweakId).ToArray(),
            "RestoreAll must restore active entries in reverse AppliedAt order (newest first).");

        Assert.IsTrue(restoreAllReport.PendingRelaunchEffects.Contains(TweakEffectClass.ExplorerRelaunch));
        Assert.AreEqual(0, journal.GetActiveEntriesNewestFirst().Count);
    }

    [TestMethod]
    public void RestoreScriptGeneratorEscapesHostileSingleQuotesAndGeneratesGuardedAndUnguardedLines()
    {
        // Hand mutation (f): Single quote escaping for PowerShell single-quoted strings.
        const string hostileInput = "it's \"here\"; Remove-Item ~";
        string quoted = RestoreScriptGenerator.QuotePowerShellSingle(hostileInput);
        Assert.AreEqual("'it''s \"here\"; Remove-Item ~'", quoted);

        DateTimeOffset stamp = new(2026, 10, 25, 14, 0, 0, TimeSpan.Zero);

        // Empty active entries script.
        string emptyScript = RestoreScriptGenerator.GeneratePowerShellScript(Array.Empty<JournalEntry>(), stamp);
        Assert.IsTrue(
            emptyScript.Contains("Nothing to restore: Tune has no active change on record.", StringComparison.Ordinal),
            "Empty restore script must print the nothing-to-restore message.");

        // Non-empty script with hostile folder path and two entries at different times.
        var olderEntry = new JournalEntry(
            Id: "entry-1",
            TweakId: "explorer.show_hidden",
            Kind: JournalEntryKind.Preference,
            Direction: JournalDirection.On,
            ChoiceId: null,
            Failure: null,
            Status: JournalEntryStatus.Applied,
            AppliedAt: stamp.AddMinutes(-5),
            RestoredAt: null,
            OsVersion: "10.0.26100",
            Writes: new[]
            {
                new JournalWriteRecord(
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced",
                    "Hidden",
                    JournalValueRecord.AbsentValue,
                    JournalValueRecord.FromPresent(TypedTweakValue.FromInt(1)))
            });

        var newerEntry = new JournalEntry(
            Id: "entry-2",
            TweakId: "shot.folder",
            Kind: JournalEntryKind.Preference,
            Direction: JournalDirection.On,
            ChoiceId: null,
            Failure: null,
            Status: JournalEntryStatus.Applied,
            AppliedAt: stamp,
            RestoredAt: null,
            OsVersion: "10.0.26100",
            Writes: new[]
            {
                new JournalWriteRecord(
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders",
                    "{B7BEDE81-DF94-4682-A7D8-57A52620B86F}",
                    JournalValueRecord.FromPresent(TypedTweakValue.FromString(hostileInput)),
                    JournalValueRecord.FromPresent(TypedTweakValue.FromString(@"C:\Temp\Shots")))
            });

        string script = RestoreScriptGenerator.GeneratePowerShellScript(new[] { olderEntry, newerEntry }, stamp);

        // Newest entry (shot.folder) must appear before older entry (explorer.show_hidden).
        int newerIndex = script.IndexOf("shot.folder", StringComparison.Ordinal);
        int olderIndex = script.IndexOf("explorer.show_hidden", StringComparison.Ordinal);
        Assert.IsTrue(newerIndex >= 0 && olderIndex > newerIndex, "restore.ps1 must list newest active entry first.");

        // Hostile string must be single-quote escaped with doubled single quotes.
        Assert.IsTrue(
            script.Contains("'it''s \"here\"; Remove-Item ~'", StringComparison.Ordinal),
            "restore.ps1 must single-quote escape hostile strings.");
        Assert.IsTrue(
            script.Contains("Remove-ItemProperty", StringComparison.Ordinal) &&
            script.Contains("Set-ItemProperty", StringComparison.Ordinal),
            "restore.ps1 must use Remove-ItemProperty for absent originals and Set-ItemProperty for present originals.");
    }
}
