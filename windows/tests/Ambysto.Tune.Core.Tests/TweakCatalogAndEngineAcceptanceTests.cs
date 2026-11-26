using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Ambysto.Tune.Core.Journal;
using Ambysto.Tune.Core.Registry;
using Ambysto.Tune.Core.Tests.TestHelpers;
using Ambysto.Tune.Core.Tweaks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Ambysto.Tune.Core.Tests;

[TestClass]
public sealed class TweakCatalogAndEngineAcceptanceTests
{
    private static readonly string[] ExpectedCatalogIds =
    {
        "explorer.show_hidden",
        "explorer.show_extensions",
        "explorer.show_super_hidden",
        "explorer.full_path_title",
        "explorer.launch_to",
        "explorer.nav_expand_current",
        "explorer.nav_show_all_folders",
        "explorer.separate_process",
        "explorer.status_bar",
        "explorer.check_boxes",
        "taskbar.alignment",
        "taskbar.hide_task_view",
        "taskbar.hide_widgets",
        "taskbar.show_seconds",
        "taskbar.end_task_button",
        "start.no_recommendations",
        "start.no_recent_docs",
        "start.no_account_notifications",
        "theme.dark_apps",
        "theme.dark_system",
        "theme.no_transparency",
        "anim.no_taskbar_animations",
        "visual.effects_mode",
        "kb.prtscn_snipping",
        "text.no_hwkb_prediction",
        "text.no_hwkb_autocorrect",
        "shot.folder",
        "priv.no_advertising_id",
        "priv.no_welcome_experience",
        "priv.no_windows_tips",
        "priv.no_finish_setup_nags",
        "search.no_web_highlights"
    };

    [TestMethod]
    public void CatalogContainsAllExpectedTweaksAcrossAllSixGroupsAndMeetsExplanationInvariants()
    {
        IReadOnlyList<TweakDefinition> all = TweakCatalog.All;
        Assert.IsNotNull(all);
        Assert.IsTrue(all.Count >= 30, $"Expected at least 30 tweaks in TweakCatalog.All, got {all.Count}.");

        foreach (string expectedId in ExpectedCatalogIds)
        {
            Assert.IsTrue(
                TweakCatalog.ById.ContainsKey(expectedId),
                $"Expected tweak '{expectedId}' to exist in TweakCatalog.ById.");
        }

        foreach (TweakGroup group in Enum.GetValues<TweakGroup>())
        {
            Assert.IsTrue(
                all.Any(t => t.Group == group),
                $"Expected at least one tweak in group '{group}'.");
        }

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (TweakDefinition tweak in all)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(tweak.Id), "Tweak Id must not be empty.");
            Assert.IsTrue(seenIds.Add(tweak.Id), $"Duplicate tweak Id '{tweak.Id}'.");
            Assert.IsTrue(tweak.Id.Contains('.', StringComparison.Ordinal), $"Tweak Id '{tweak.Id}' must follow group.name format.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(tweak.Title), $"Tweak '{tweak.Id}' must have a non-empty Title.");
            Assert.IsNotNull(tweak.Writes, $"Tweak '{tweak.Id}' Writes must not be null.");
            Assert.IsTrue(tweak.Writes.Count >= 1, $"Tweak '{tweak.Id}' must define at least one write.");

            foreach (TweakWriteSpec write in tweak.Writes)
            {
                Assert.IsFalse(string.IsNullOrWhiteSpace(write.Domain), $"Tweak '{tweak.Id}' has empty write Domain.");
                Assert.IsFalse(string.IsNullOrWhiteSpace(write.Key), $"Tweak '{tweak.Id}' has empty write Key.");
                Assert.AreEqual(write.Type, write.TargetValue.Type, $"Tweak '{tweak.Id}' target value type must match WriteSpec.Type.");
                Assert.IsTrue(
                    TweakCatalog.IsAllowedDomainKey(write.Domain, write.Key),
                    $"Tweak '{tweak.Id}' write ({write.Domain}, {write.Key}) must be in TweakCatalog.AllowedDomainKeys.");
                Assert.IsFalse(
                    TweakCatalog.IsNeverTouchSecurityKey(write.Domain, write.Key),
                    $"Tweak '{tweak.Id}' write ({write.Domain}, {write.Key}) must not match NeverTouchSecurityKey.");
            }

            TweakExplanation exp = tweak.Explanation;
            Assert.IsNotNull(exp, $"Tweak '{tweak.Id}' Explanation must not be null.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(exp.What), $"Tweak '{tweak.Id}' Explanation.What must not be empty.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(exp.Writes), $"Tweak '{tweak.Id}' Explanation.Writes must not be empty.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(exp.Value), $"Tweak '{tweak.Id}' Explanation.Value must not be empty.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(exp.TakesEffect), $"Tweak '{tweak.Id}' Explanation.TakesEffect must not be empty.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(exp.Risk), $"Tweak '{tweak.Id}' Explanation.Risk must not be empty.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(exp.Undo), $"Tweak '{tweak.Id}' Explanation.Undo must not be empty.");

            string expectedRenderedWrites = tweak.RenderExpectedWritesText();
            Assert.AreEqual(
                expectedRenderedWrites,
                exp.Writes,
                $"Tweak '{tweak.Id}' Explanation.Writes must match RenderExpectedWritesText().");

            if (tweak.Risk == TweakRiskLevel.Medium)
            {
                Assert.IsFalse(
                    string.IsNullOrWhiteSpace(tweak.RiskConsequence),
                    $"Medium-risk tweak '{tweak.Id}' must provide a non-empty RiskConsequence.");
                Assert.IsTrue(
                    exp.Risk.Contains(tweak.RiskConsequence!, StringComparison.Ordinal),
                    $"Medium-risk tweak '{tweak.Id}' Explanation.Risk must include RiskConsequence.");
            }
        }
    }

    [TestMethod]
    public void EveryCatalogTweakRoundTripsFromAbsentOriginalAndPresentOriginal()
    {
        using var tempDir = new TemporaryTestDirectory();
        string chosenScreenshotsDir = tempDir.CreateSubdirectory("ChosenScreenshots");

        foreach (TweakDefinition tweak in TweakCatalog.All)
        {
            // Case 1: Absent original for every key of the tweak.
            {
                string journalDir = tempDir.CreateSubdirectory($"absent-{tweak.Id}");
                var store = new FakePreferenceStore();
                var journal = new JournalStore(journalDir, () => new DateTimeOffset(2026, 10, 25, 10, 0, 0, TimeSpan.Zero));
                var engine = new TweakEngine(store, journal, isElevatedProvider: () => false);

                Dictionary<(string Domain, string Key), TypedTweakValue> beforeSnapshot = store.TakeSnapshot();

                TweakOperationResult applyResult = ApplyTweakForRoundTrip(engine, tweak, chosenScreenshotsDir);
                Assert.AreEqual(
                    TweakOperationStatus.Applied,
                    applyResult.Status,
                    $"Expected Apply from absent original to succeed for '{tweak.Id}', got {applyResult.Status}: {applyResult.Message}");
                Assert.IsFalse(string.IsNullOrWhiteSpace(applyResult.JournalEntryId), $"Expected JournalEntryId for '{tweak.Id}'.");

                VerifyStoreHasExpectedAppliedValues(store, tweak, chosenScreenshotsDir);

                TweakOperationResult restoreResult = UndoTweakForRoundTrip(engine, tweak, applyResult.JournalEntryId!);
                Assert.AreEqual(
                    TweakOperationStatus.Restored,
                    restoreResult.Status,
                    $"Expected Restore to absent original to succeed for '{tweak.Id}', got {restoreResult.Status}: {restoreResult.Message}");

                store.AssertMatchesSnapshot(beforeSnapshot, $"After restore to absent original for {tweak.Id}");

                foreach (TweakWriteSpec write in tweak.Writes)
                {
                    PreferenceReadResult readAfterRestore = store.ReadExact(write.Domain, write.Key);
                    Assert.AreEqual(
                        PreferenceReadStatus.Absent,
                        readAfterRestore.Status,
                        $"Key {write.Domain}\\{write.Key} for '{tweak.Id}' must be Absent after restore.");
                }
            }

            // Case 2: Present original with a different value for every key of the tweak.
            {
                string journalDir = tempDir.CreateSubdirectory($"present-{tweak.Id}");
                var store = new FakePreferenceStore();
                foreach (TweakWriteSpec write in tweak.Writes)
                {
                    TypedTweakValue referenceTarget = GetExpectedAppliedValue(tweak, write, chosenScreenshotsDir);
                    TypedTweakValue differentOriginal = FakePreferenceStore.CreateDifferentValue(referenceTarget);
                    store.SetPresent(write.Domain, write.Key, differentOriginal);
                }

                var journal = new JournalStore(journalDir, () => new DateTimeOffset(2026, 10, 25, 10, 5, 0, TimeSpan.Zero));
                var engine = new TweakEngine(store, journal, isElevatedProvider: () => false);

                Dictionary<(string Domain, string Key), TypedTweakValue> beforeSnapshot = store.TakeSnapshot();

                TweakOperationResult applyResult = ApplyTweakForRoundTrip(engine, tweak, chosenScreenshotsDir);
                Assert.AreEqual(
                    TweakOperationStatus.Applied,
                    applyResult.Status,
                    $"Expected Apply from present original to succeed for '{tweak.Id}', got {applyResult.Status}: {applyResult.Message}");

                VerifyStoreHasExpectedAppliedValues(store, tweak, chosenScreenshotsDir);

                TweakOperationResult restoreResult = UndoTweakForRoundTrip(engine, tweak, applyResult.JournalEntryId!);
                Assert.AreEqual(
                    TweakOperationStatus.Restored,
                    restoreResult.Status,
                    $"Expected Restore to present original to succeed for '{tweak.Id}', got {restoreResult.Status}: {restoreResult.Message}");

                store.AssertMatchesSnapshot(beforeSnapshot, $"After restore to present original for {tweak.Id}");
            }
        }
    }

    [TestMethod]
    public void VisualStatesCoverOffOnByTuneChangedOutsideTuneOnByDefaultSetBeforeTunePolicyAndPerMachine()
    {
        using var tempDir = new TemporaryTestDirectory();
        var store = new FakePreferenceStore();
        var journal = new JournalStore(tempDir.Path, () => new DateTimeOffset(2026, 10, 25, 11, 0, 0, TimeSpan.Zero));
        var engine = new TweakEngine(store, journal, isElevatedProvider: () => false);

        // 1. Off state when absent and SystemDefaultValue != TargetValue.
        TweakStateSnapshot initialHidden = engine.EvaluateState("explorer.show_hidden");
        Assert.AreEqual(TweakVisualState.Off, initialHidden.State);
        Assert.IsFalse(initialHidden.IsSwitchOn);
        Assert.IsTrue(initialHidden.IsInteractive);

        // 2. OnByTune after ApplyToggleOn.
        TweakOperationResult applyHidden = engine.ApplyToggleOn("explorer.show_hidden");
        Assert.AreEqual(TweakOperationStatus.Applied, applyHidden.Status);
        TweakStateSnapshot onByTune = engine.EvaluateState("explorer.show_hidden");
        Assert.AreEqual(TweakVisualState.OnByTune, onByTune.State);
        Assert.IsTrue(onByTune.IsSwitchOn);
        Assert.IsTrue(onByTune.IsInteractive);
        Assert.AreEqual(applyHidden.JournalEntryId, onByTune.ActiveJournalEntryId);

        // 3. ChangedOutsideTune when the registry value drifts outside Tune.
        TweakDefinition showHiddenDef = TweakCatalog.ById["explorer.show_hidden"];
        TweakWriteSpec hiddenWrite = showHiddenDef.Writes[0];
        store.SetPresent(hiddenWrite.Domain, hiddenWrite.Key, FakePreferenceStore.CreateDifferentValue(hiddenWrite.TargetValue));

        TweakStateSnapshot driftedState = engine.EvaluateState("explorer.show_hidden");
        Assert.AreEqual(TweakVisualState.ChangedOutsideTune, driftedState.State);
        Assert.IsTrue(driftedState.IsSwitchOn);

        // Restore with allowOverwriteDrift: true returns it to Off.
        TweakOperationResult restoreDrifted = engine.ApplyToggleOff("explorer.show_hidden", allowOverwriteDrift: true);
        Assert.AreEqual(TweakOperationStatus.Restored, restoreDrifted.Status);
        Assert.AreEqual(TweakVisualState.Off, engine.EvaluateState("explorer.show_hidden").State);

        // 4. OnByDefault when key is absent in store and SystemDefaultValue equals TargetValue (explorer.status_bar).
        TweakStateSnapshot onByDefault = engine.EvaluateState("explorer.status_bar");
        Assert.AreEqual(TweakVisualState.OnByDefault, onByDefault.State);
        Assert.IsFalse(onByDefault.IsInteractive);

        // 5. SetBeforeTune: key is already set to TargetValue in store before Tune ever touched it.
        TweakDefinition extDef = TweakCatalog.ById["explorer.show_extensions"];
        TweakWriteSpec extWrite = extDef.Writes[0];
        store.SetPresent(extWrite.Domain, extWrite.Key, extWrite.TargetValue);

        TweakStateSnapshot setBeforeTune = engine.EvaluateState("explorer.show_extensions");
        Assert.AreEqual(TweakVisualState.SetBeforeTune, setBeforeTune.State);
        Assert.IsTrue(setBeforeTune.IsSwitchOn);
        Assert.IsTrue(setBeforeTune.IsInteractive);

        // Turning off a SetBeforeTune tweak captures X with Direction = ResetToDefault and removes the key (Written = Absent).
        TweakOperationResult resetResult = engine.ApplyToggleOff("explorer.show_extensions");
        Assert.AreEqual(TweakOperationStatus.Applied, resetResult.Status);
        Assert.IsNotNull(resetResult.JournalEntryId);

        JournalEntry? resetEntry = journal.FindActiveEntryForTweak("explorer.show_extensions");
        Assert.IsNotNull(resetEntry);
        Assert.AreEqual(JournalDirection.ResetToDefault, resetEntry.Direction);
        Assert.IsFalse(resetEntry.Writes[0].Original.Absent);
        Assert.IsTrue(extWrite.TargetValue.ValueEquals(resetEntry.Writes[0].Original.Value));
        Assert.IsTrue(resetEntry.Writes[0].Written.Absent);
        Assert.AreEqual(PreferenceReadStatus.Absent, store.ReadExact(extWrite.Domain, extWrite.Key).Status);

        // Turning it back on restores the captured SetBeforeTune value X and closes the ResetToDefault journal entry.
        TweakOperationResult undoResetResult = engine.ApplyToggleOn("explorer.show_extensions");
        Assert.AreEqual(TweakOperationStatus.Restored, undoResetResult.Status);
        PreferenceReadResult restoredExt = store.ReadExact(extWrite.Domain, extWrite.Key);
        Assert.AreEqual(PreferenceReadStatus.Present, restoredExt.Status);
        Assert.IsTrue(extWrite.TargetValue.ValueEquals(restoredExt.Value));
        Assert.IsNull(journal.FindActiveEntryForTweak("explorer.show_extensions"));

        // 6. ManagedByPolicy state.
        store.SetPolicyLocked("priv.no_windows_tips", "Locked by HKLM\\Software\\Policies\\Microsoft\\Windows\\CloudContent");
        TweakStateSnapshot policyState = engine.EvaluateState("priv.no_windows_tips");
        Assert.AreEqual(TweakVisualState.ManagedByPolicy, policyState.State);
        Assert.IsFalse(policyState.IsInteractive);

        // 7. SetPerMachine state.
        TweakDefinition darkAppsDef = TweakCatalog.ById["theme.dark_apps"];
        store.SetMachineOverride(darkAppsDef.Writes[0].Domain, darkAppsDef.Writes[0].Key);
        TweakStateSnapshot perMachineState = engine.EvaluateState("theme.dark_apps");
        Assert.AreEqual(TweakVisualState.SetPerMachine, perMachineState.State);
        Assert.IsFalse(perMachineState.IsInteractive);
    }

    [TestMethod]
    public void ChoiceTweaksAndFolderPickerTweakHandleChoicesCustomValuesAndValidation()
    {
        using var tempDir = new TemporaryTestDirectory();
        var store = new FakePreferenceStore();
        var journal = new JournalStore(tempDir.Path, () => new DateTimeOffset(2026, 10, 25, 11, 30, 0, TimeSpan.Zero));
        var engine = new TweakEngine(store, journal, isElevatedProvider: () => false);

        // Choice tweak: explorer.launch_to
        TweakDefinition launchTo = TweakCatalog.ById["explorer.launch_to"];
        Assert.IsTrue(launchTo.IsChoice);
        Assert.IsNotNull(launchTo.Choices);
        Assert.IsTrue(launchTo.Choices.Count >= 2);

        // Unknown custom integer stored before Tune shows "Custom: 99".
        store.SetPresent(launchTo.Writes[0].Domain, launchTo.Writes[0].Key, TypedTweakValue.FromInt(99));
        TweakStateSnapshot customSnapshot = engine.EvaluateState("explorer.launch_to");
        Assert.IsNotNull(customSnapshot.CustomChoiceDisplay);
        Assert.IsTrue(
            customSnapshot.CustomChoiceDisplay.Contains("Custom: 99", StringComparison.Ordinal),
            $"Expected CustomChoiceDisplay to contain 'Custom: 99', got '{customSnapshot.CustomChoiceDisplay}'.");

        // Selecting a valid choice captures the custom value 99 and writes the choice target.
        TweakChoiceOption firstChoice = launchTo.Choices[0];
        TweakOperationResult pickFirst = engine.ApplyChoice("explorer.launch_to", firstChoice.ChoiceId);
        Assert.AreEqual(TweakOperationStatus.Applied, pickFirst.Status);
        Assert.AreEqual(firstChoice.ChoiceId, engine.EvaluateState("explorer.launch_to").SelectedChoiceId);

        // Selecting a second choice updates the value while preserving the original 99 in the active journal entry.
        TweakChoiceOption secondChoice = launchTo.Choices[1];
        TweakOperationResult pickSecond = engine.ApplyChoice("explorer.launch_to", secondChoice.ChoiceId);
        Assert.AreEqual(TweakOperationStatus.Applied, pickSecond.Status);
        Assert.AreEqual(secondChoice.ChoiceId, engine.EvaluateState("explorer.launch_to").SelectedChoiceId);

        // Resetting to Windows default (choiceId: null) restores the captured original (99).
        TweakOperationResult resetChoice = engine.ApplyChoice("explorer.launch_to", choiceId: null);
        Assert.AreEqual(TweakOperationStatus.Restored, resetChoice.Status);
        Assert.AreEqual(99, store.ReadExact(launchTo.Writes[0].Domain, launchTo.Writes[0].Key).Value?.IntValue);

        // Invalid choice ID is refused.
        TweakOperationResult invalidChoice = engine.ApplyChoice("explorer.launch_to", "non-existent-choice-id");
        Assert.AreEqual(TweakOperationStatus.RefusedInvalidChoiceOrFolder, invalidChoice.Status);

        // Folder tweak: shot.folder
        string validFolder = tempDir.CreateSubdirectory("ScreenshotsTarget");
        TweakOperationResult applyFolder = engine.ApplyFolder("shot.folder", validFolder);
        Assert.AreEqual(TweakOperationStatus.Applied, applyFolder.Status);
        Assert.AreEqual(validFolder, engine.EvaluateState("shot.folder").CurrentFolderValue);

        // Missing folder path and file path are refused with RefusedInvalidChoiceOrFolder.
        string missingFolder = Path.Combine(tempDir.Path, "DoesNotExistFolder");
        TweakOperationResult refusedMissing = engine.ApplyFolder("shot.folder", missingFolder);
        Assert.AreEqual(TweakOperationStatus.RefusedInvalidChoiceOrFolder, refusedMissing.Status);

        string existingFile = Path.Combine(tempDir.Path, "not-a-directory.txt");
        File.WriteAllText(existingFile, "hello");
        TweakOperationResult refusedFile = engine.ApplyFolder("shot.folder", existingFile);
        Assert.AreEqual(TweakOperationStatus.RefusedInvalidChoiceOrFolder, refusedFile.Status);

        // Passing null folderPath restores previous location.
        TweakOperationResult restoreFolder = engine.ApplyFolder("shot.folder", folderPath: null);
        Assert.AreEqual(TweakOperationStatus.Restored, restoreFolder.Status);
    }

    private static TweakOperationResult ApplyTweakForRoundTrip(TweakEngine engine, TweakDefinition tweak, string folderPath)
    {
        if (tweak.IsFolderPicker)
        {
            return engine.ApplyFolder(tweak.Id, folderPath);
        }

        if (tweak.IsChoice)
        {
            return engine.ApplyChoice(tweak.Id, tweak.Choices![0].ChoiceId);
        }

        return engine.ApplyToggleOn(tweak.Id);
    }

    private static TweakOperationResult UndoTweakForRoundTrip(TweakEngine engine, TweakDefinition tweak, string entryId)
    {
        if (tweak.IsFolderPicker)
        {
            return engine.ApplyFolder(tweak.Id, folderPath: null);
        }

        if (tweak.IsChoice)
        {
            return engine.ApplyChoice(tweak.Id, choiceId: null);
        }

        _ = entryId;
        return engine.ApplyToggleOff(tweak.Id);
    }

    private static TypedTweakValue GetExpectedAppliedValue(TweakDefinition tweak, TweakWriteSpec write, string folderPath)
    {
        if (tweak.IsFolderPicker)
        {
            return TypedTweakValue.FromString(folderPath);
        }

        if (tweak.IsChoice)
        {
            int idx = tweak.Writes.ToList().IndexOf(write);
            return tweak.Choices![0].TargetValues[idx >= 0 ? idx : 0];
        }

        return write.TargetValue;
    }

    private static void VerifyStoreHasExpectedAppliedValues(FakePreferenceStore store, TweakDefinition tweak, string folderPath)
    {
        foreach (TweakWriteSpec write in tweak.Writes)
        {
            TypedTweakValue expected = GetExpectedAppliedValue(tweak, write, folderPath);
            PreferenceReadResult actual = store.ReadExact(write.Domain, write.Key);
            Assert.AreEqual(
                PreferenceReadStatus.Present,
                actual.Status,
                $"Expected key {write.Domain}\\{write.Key} for '{tweak.Id}' to be Present after Apply.");
            Assert.IsNotNull(actual.Value);
            Assert.IsTrue(
                expected.ValueEquals(actual.Value),
                $"Expected key {write.Domain}\\{write.Key} for '{tweak.Id}' to equal {expected.FormatDisplay()}, got {actual.Value.FormatDisplay()}.");
        }
    }
}
