using System;
using System.IO;
using System.Text.Json;
using System.Windows.Automation;
using Ambysto.Tune.UiTests.Support;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Ambysto.Tune.UiTests;

[TestClass]
[DoNotParallelize]
public sealed class ScaffoldUiTests
{
    private static readonly TimeSpan WinTimeout = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan ElemTimeout = TimeSpan.FromSeconds(15);

    [TestMethod]
    [TestCategory("Console")]
    public void HeadlessSnapshotWritesValidJsonAndExitsZero()
    {
        string seedId = $"tune-ui-snap-{Guid.NewGuid():N}";
        string tempRoot = Path.Combine(Path.GetTempPath(), seedId);
        Directory.CreateDirectory(tempRoot);
        string snapPath = Path.Combine(tempRoot, "snapshot.json");

        try
        {
            using var session = AppSession.Start("--snapshot-json", snapPath, "--test-seed", tempRoot);
            Assert.IsTrue(session.Process.WaitForExit(20_000), "Headless snapshot did not exit within 20s.");
            Assert.AreEqual(0, session.Process.ExitCode);
            Assert.IsTrue(File.Exists(snapPath), "Expected snapshot.json to be written.");

            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(snapPath));
            Assert.AreEqual("tune", doc.RootElement.GetProperty("appId").GetString());
            Assert.IsTrue(doc.RootElement.GetProperty("tweakCount").GetInt32() >= 30);
            Assert.AreEqual(8, doc.RootElement.GetProperty("privacyCardCount").GetInt32());
        }
        finally
        {
            CleanupTestSeed(tempRoot, seedId);
        }
    }

    [TestMethod]
    [TestCategory("Console")]
    public void TweaksCatalogAppliesExplainsAndRestoresAllInIsolatedRegistry()
    {
        string seedId = $"tune-ui-tweaks-{Guid.NewGuid():N}";
        string tempRoot = Path.Combine(Path.GetTempPath(), seedId);
        Directory.CreateDirectory(tempRoot);

        try
        {
            using var session = AppSession.Start("--open", "tweaks", "--test-seed", tempRoot);
            AutomationElement mainWin = session.MainWindow(WinTimeout);

            AutomationElement explainBtn = AppSession.Find(mainWin, "TweakExplain_explorer.show_hidden", ElemTimeout);
            AppSession.Click(explainBtn);

            AutomationElement expTitle = AppSession.Find(mainWin, "ExplanationTitleText", ElemTimeout);
            Assert.IsTrue(
                AppSession.WaitUntil(() => expTitle.Current.Name.Contains("explorer.show_hidden", StringComparison.Ordinal), ElemTimeout),
                $"Expected ExplanationTitleText to mention explorer.show_hidden, got '{expTitle.Current.Name}'.");

            AutomationElement toggleBtn = AppSession.Find(mainWin, "TweakToggle_explorer.show_hidden", ElemTimeout);
            AppSession.Click(toggleBtn);

            AutomationElement activeCount = AppSession.Find(mainWin, "SidebarActiveCountText", ElemTimeout);
            Assert.IsTrue(
                AppSession.WaitUntil(() => activeCount.Current.Name.Contains("Active changes: 1", StringComparison.Ordinal), ElemTimeout),
                $"Expected SidebarActiveCountText to be 'Active changes: 1', got '{activeCount.Current.Name}'.");

            string journalJsonl = Path.Combine(tempRoot, "Journal", "journal.jsonl");
            Assert.IsTrue(File.Exists(journalJsonl), "Expected journal.jsonl to exist after applying tweak.");

            AutomationElement restoreAllBtn = AppSession.Find(mainWin, "RestoreAllTopButton", ElemTimeout);
            AppSession.Click(restoreAllBtn);

            Assert.IsTrue(
                AppSession.WaitUntil(() => AppSession.Find(mainWin, "SidebarActiveCountText", ElemTimeout).Current.Name.Contains("Active changes: 0", StringComparison.Ordinal), ElemTimeout),
                "Expected SidebarActiveCountText to return to 'Active changes: 0' after Restore All.");
        }
        finally
        {
            CleanupTestSeed(tempRoot, seedId);
        }
    }

    [TestMethod]
    [TestCategory("Console")]
    public void StartupPrivacyAndSearchViewsRenderAndMarkReviewed()
    {
        string seedId = $"tune-ui-priv-{Guid.NewGuid():N}";
        string tempRoot = Path.Combine(Path.GetTempPath(), seedId);
        string userStartup = Path.Combine(tempRoot, "UserStartup");
        Directory.CreateDirectory(userStartup);
        File.WriteAllBytes(Path.Combine(userStartup, "SampleUserStartup.lnk"), new byte[] { 0x4C, 0x00, 0x00, 0x00 });

        try
        {
            using var session = AppSession.Start("--open", "startup", "--test-seed", tempRoot);
            AutomationElement mainWin = session.MainWindow(WinTimeout);

            AutomationElement startupToggle = AppSession.Find(mainWin, "StartupToggle_SampleUserStartup.lnk", ElemTimeout);
            AppSession.Click(startupToggle);

            Assert.IsTrue(
                AppSession.WaitUntil(() => AppSession.Find(mainWin, "SidebarActiveCountText", ElemTimeout).Current.Name.Contains("Active changes: 1", StringComparison.Ordinal), ElemTimeout),
                "Expected disabling startup item to record 1 active journal change.");

            AutomationElement privacyNav = AppSession.Find(mainWin, "PrivacyNavButton", ElemTimeout);
            AppSession.Click(privacyNav);

            AutomationElement searchSummary = AppSession.Find(mainWin, "SearchServiceSummaryText", ElemTimeout);
            Assert.IsFalse(string.IsNullOrWhiteSpace(searchSummary.Current.Name));

            AutomationElement markReviewedBtn = AppSession.Find(mainWin, "PrivacyMarkReviewed_privacy.general", ElemTimeout);
            AppSession.Click(markReviewedBtn);

            AutomationElement reviewedStatus = AppSession.Find(mainWin, "PrivacyReviewedStatus_privacy.general", ElemTimeout);
            Assert.IsTrue(
                AppSession.WaitUntil(() => reviewedStatus.Current.Name.StartsWith("Reviewed on ", StringComparison.Ordinal), ElemTimeout),
                $"Expected PrivacyReviewedStatus_privacy.general to start with 'Reviewed on ', got '{reviewedStatus.Current.Name}'.");
        }
        finally
        {
            CleanupTestSeed(tempRoot, seedId);
        }
    }

    [TestMethod]
    [TestCategory("ProDebug")]
    public void DebugProAndUpdateQaUnlockPresetsReportAndUpdateCheck()
    {
        string seedId = $"tune-ui-pro-{Guid.NewGuid():N}";
        string tempRoot = Path.Combine(Path.GetTempPath(), seedId);
        Directory.CreateDirectory(tempRoot);

        try
        {
            using var session = AppSession.Start(
                "--pro",
                "--update-qa",
                "available:1.2.0",
                "--open",
                "presets",
                "--test-seed",
                tempRoot);

            AutomationElement mainWin = session.MainWindow(WinTimeout);

            AutomationElement editionText = AppSession.Find(mainWin, "SidebarEditionText", ElemTimeout);
            Assert.AreEqual("Pro Edition", editionText.Current.Name);

            // Presets and the report need the private module (Ambysto.Tune.Pro.dll next to the exe) as well as Pro.
            bool hasModule = File.Exists(Path.Combine(Path.GetDirectoryName(AppSession.AppPath())!, "Ambysto.Tune.Pro.dll"));
            AssertModuleMatchesTree(hasModule);
            if (hasModule)
            {
                AutomationElement applyDevPresetBtn = AppSession.Find(mainWin, "ApplyPreset_preset.developer", ElemTimeout);
                AppSession.Click(applyDevPresetBtn);

                AutomationElement presetStatus = AppSession.Find(mainWin, "PresetApplyStatusText", ElemTimeout);
                Assert.IsTrue(
                    AppSession.WaitUntil(() => presetStatus.Current.Name.Contains("Developer", StringComparison.Ordinal), ElemTimeout),
                    $"Expected PresetApplyStatusText to mention 'Developer', got '{presetStatus.Current.Name}'.");

                AutomationElement reportBtn = AppSession.Find(mainWin, "GenerateReportButton", ElemTimeout);
                AppSession.Click(reportBtn);

                AutomationElement reportBox = AppSession.Find(mainWin, "GeneratedReportTextBox", ElemTimeout);
                Assert.IsTrue(
                    AppSession.WaitUntil(() => reportBox.Current.Name.Contains("What changed on this PC", StringComparison.Ordinal), ElemTimeout),
                    "Expected GeneratedReportTextBox to contain 'What changed on this PC'.");

            }
            else
            {
                AutomationElement gateText = AppSession.Find(mainWin, "PresetsProGateText", ElemTimeout);
                StringAssert.Contains(gateText.Current.Name, "not part of this build");
                Assert.IsNull(AppSession.TryFind(mainWin, "ApplyPreset_preset.developer"), "No preset may be offered without the module.");
            }

            AutomationElement aboutNav = AppSession.Find(mainWin, "AboutNavButton", ElemTimeout);
            AppSession.Click(aboutNav);

            AutomationElement checkUpdatesBtn = AppSession.Find(mainWin, "CheckForUpdatesButton", ElemTimeout);
            AppSession.Click(checkUpdatesBtn);

            AutomationElement updateStatus = AppSession.Find(mainWin, "UpdateStatusText", ElemTimeout);
            Assert.IsTrue(
                AppSession.WaitUntil(() => updateStatus.Current.Name.Contains("1.2.0", StringComparison.Ordinal), ElemTimeout),
                $"Expected UpdateStatusText to mention '1.2.0', got '{updateStatus.Current.Name}'.");
        }
        finally
        {
            CleanupTestSeed(tempRoot, seedId);
        }
    }


    // Where the private module folder exists in the tree, the built app must carry the module too (a lost project reference would
    // otherwise pass on the no-module branch); TUNE_PRO_OFF=1 is the public variant built from the private tree on purpose.
    private static void AssertModuleMatchesTree(bool hasModule)
    {
        DirectoryInfo? dir = new(Path.GetDirectoryName(AppSession.AppPath())!);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Ambysto.Tune.slnx")))
        {
            dir = dir.Parent;
        }

        if (dir is null)
        {
            Assert.Fail("Ambysto.Tune.slnx not found above " + Path.GetDirectoryName(AppSession.AppPath()));
        }

        if (string.Equals(Environment.GetEnvironmentVariable("TUNE_PRO_OFF"), "1", StringComparison.Ordinal))
        {
            // The public variant built from the private tree on purpose: it must carry no module DLL.
            Assert.IsFalse(hasModule, "TUNE_PRO_OFF=1 builds the public variant, so the app must not carry Ambysto.Tune.Pro.dll.");
            return;
        }

        bool folderExists = File.Exists(Path.Combine(dir.FullName, "pro", "Ambysto.Tune.Pro", "Ambysto.Tune.Pro.csproj"));
        Assert.AreEqual(folderExists, hasModule, "The module folder and the module DLL next to the app must agree.");
    }

    private static void CleanupTestSeed(string tempRoot, string seedId)
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree($@"Software\Ambysto\TuneTests\{seedId}", throwOnMissingSubKey: false);
        }
        catch (Exception)
        {
        }

        try
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
        catch (Exception)
        {
        }
    }
}
