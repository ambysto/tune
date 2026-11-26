using System;
using System.IO;
using System.Windows.Automation;
using Ambysto.Tune.UiTests.Support;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Ambysto.Tune.UiTests;

[TestClass]
[DoNotParallelize]
public sealed class AboutStarButtonTests
{
    private static readonly TimeSpan WinTimeout = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan ElemTimeout = TimeSpan.FromSeconds(15);

    [TestMethod]
    [TestCategory("Console")]
    public void StarOnGitHubButtonIsOnTheAboutPageAndClickingItKeepsTheAppRunning()
    {
        string seedId = $"tune-ui-star-{Guid.NewGuid():N}";
        string tempRoot = Path.Combine(Path.GetTempPath(), seedId);
        Directory.CreateDirectory(tempRoot);

        try
        {
            using var session = AppSession.Start("--no-shell-launch", "--test-seed", tempRoot);
            AutomationElement mainWin = session.MainWindow(WinTimeout);

            AppSession.Click(AppSession.Find(mainWin, "AboutNavButton", ElemTimeout));

            AutomationElement starBtn = AppSession.Find(mainWin, "StarOnGitHubButton", ElemTimeout);
            Assert.AreEqual("Star us on GitHub", starBtn.Current.Name);
            Assert.IsTrue(starBtn.Current.IsEnabled, "Expected StarOnGitHubButton to be enabled.");
            Assert.IsTrue(starBtn.Current.IsKeyboardFocusable, "Expected StarOnGitHubButton to be keyboard-focusable.");

            AutomationElement websiteBtn = AppSession.Find(mainWin, "OpenWebsiteButton", ElemTimeout);
            Assert.IsFalse(websiteBtn.Current.IsOffscreen, "Expected OpenWebsiteButton to be visible on the About page.");

            AppSession.Click(starBtn);

            Assert.IsFalse(
                session.Process.WaitForExit(1500),
                "Expected the app to keep running after clicking StarOnGitHubButton.");

            AutomationElement websiteText = AppSession.Find(mainWin, "AboutWebsiteText", ElemTimeout);
            Assert.IsFalse(websiteText.Current.IsOffscreen, "Expected the About view to still be shown.");
        }
        finally
        {
            CleanupTestSeed(tempRoot, seedId);
        }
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
