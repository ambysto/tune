using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Ambysto.Tune.Core.Journal;
using Ambysto.Tune.Core.Licensing;
using Ambysto.Tune.Core.Presets;
using Ambysto.Tune.Core.Registry;
using Ambysto.Tune.Core.Startup;
using Ambysto.Tune.Core.Tests.TestHelpers;
using Ambysto.Tune.Core.Tweaks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Ambysto.Tune.Core.Tests;

[TestClass]
public sealed partial class PresetsReportAndLicensingAcceptanceTests
{
    [TestMethod]
    public void SafetyClassesHaveZeroDependencyOnLicensingOrEntitlement()
    {
        Type[] safetyTypes =
        {
            typeof(TweakEngine),
            typeof(JournalStore),
            typeof(RestoreScriptGenerator),
            typeof(StartupManager),
            typeof(Win32RegistryPreferenceStore),
            typeof(Win32StartupApprovedStore)
        };

        Type[] forbiddenLicenseTypes =
        {
            typeof(EntitlementService),
            typeof(EntitlementSnapshot),
            typeof(ILicenseCheck),
            typeof(TuneLicenseConfig)
        };

        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        foreach (Type safetyType in safetyTypes)
        {
            foreach (FieldInfo field in safetyType.GetFields(flags))
            {
                Assert.IsFalse(
                    forbiddenLicenseTypes.Contains(field.FieldType),
                    $"Safety type {safetyType.Name} must not have field '{field.Name}' of licensing type {field.FieldType.Name}.");
            }

            foreach (ConstructorInfo ctor in safetyType.GetConstructors(flags))
            {
                foreach (ParameterInfo param in ctor.GetParameters())
                {
                    Assert.IsFalse(
                        forbiddenLicenseTypes.Contains(param.ParameterType),
                        $"Safety type {safetyType.Name} constructor must not accept licensing parameter '{param.Name}' ({param.ParameterType.Name}).");
                }
            }

            foreach (MethodInfo method in safetyType.GetMethods(flags))
            {
                foreach (ParameterInfo param in method.GetParameters())
                {
                    Assert.IsFalse(
                        forbiddenLicenseTypes.Contains(param.ParameterType),
                        $"Safety type {safetyType.Name}.{method.Name} must not accept licensing parameter '{param.Name}' ({param.ParameterType.Name}).");
                }
            }
        }
    }

    [TestMethod]
    public void HistoryWindowFiltersToSevenDaysInFreeAndReturnsAllInProWithoutDeletingOldFiles()
    {
        using var tempDir = new TemporaryTestDirectory();
        var store = new FakePreferenceStore();
        DateTimeOffset dayTenAgo = new(2026, 10, 15, 10, 0, 0, TimeSpan.Zero);
        DateTimeOffset dayTwoAgo = new(2026, 10, 23, 10, 0, 0, TimeSpan.Zero);
        DateTimeOffset nowUtc = new(2026, 10, 25, 10, 0, 0, TimeSpan.Zero);

        DateTimeOffset currentClock = dayTenAgo;
        var journal = new JournalStore(tempDir.Path, () => currentClock);
        var engine = new TweakEngine(store, journal, isElevatedProvider: () => false, clock: () => currentClock);

        Assert.AreEqual(TweakOperationStatus.Applied, engine.ApplyToggleOn("explorer.show_hidden").Status);

        currentClock = dayTwoAgo;
        Assert.AreEqual(TweakOperationStatus.Applied, engine.ApplyToggleOn("theme.dark_apps").Status);

        string oldHistoryFile = Path.Combine(journal.HistoryDirectory, "2026-10-15.jsonl");
        string recentHistoryFile = Path.Combine(journal.HistoryDirectory, "2026-10-23.jsonl");
        Assert.IsTrue(File.Exists(oldHistoryFile), "Expected 2026-10-15.jsonl history file on disk.");
        Assert.IsTrue(File.Exists(recentHistoryFile), "Expected 2026-10-23.jsonl history file on disk.");

        IReadOnlyList<HistoryEventRecord> freeHistory = journal.ReadHistory(proUnlimitedWindow: false, nowUtc);
        Assert.IsTrue(freeHistory.Count >= 1);
        Assert.IsTrue(
            freeHistory.All(h => h.At >= nowUtc.AddDays(-7)),
            "Free 7-day history view must only return events from the last 7 days.");
        Assert.IsTrue(File.Exists(oldHistoryFile), "Free history read must never delete older history files.");

        IReadOnlyList<HistoryEventRecord> proHistory = journal.ReadHistory(proUnlimitedWindow: true, nowUtc);
        Assert.IsTrue(proHistory.Count > freeHistory.Count, "Pro unlimited history must include events older than 7 days.");
        Assert.IsTrue(proHistory.Any(h => string.Equals(h.Entry.TweakId, "explorer.show_hidden", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void EntitlementServiceUnlocksProForValidTuneKeyRefusesOtherProductKeysAndKeepsPurchaseUiOff()
    {
        using var tempDir = new TemporaryTestDirectory();

        var fakeVerifier = new StubLicenseCheck(key =>
        {
            if (string.Equals(key.Trim(), "VALID-TUNE-KEY", StringComparison.Ordinal))
            {
                return new LicenseCheckResult(
                    new LicenseFacts("Alice Vibeworker", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "tune", "lean" }),
                    null);
            }

            if (string.Equals(key.Trim(), "OPTIMER-ONLY-KEY", StringComparison.Ordinal))
            {
                return new LicenseCheckResult(
                    new LicenseFacts("Bob Builder", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "optimer" }),
                    null);
            }

            return new LicenseCheckResult(null, "Invalid signature or malformed license key.");
        });

        var service = new EntitlementService(tempDir.Path, fakeVerifier, devProOverride: false, purchaseUrl: null);
        Assert.IsFalse(service.Current.IsPro);
        Assert.IsNull(service.Current.PurchaseUrl);
        Assert.IsFalse(service.Current.ShowPurchaseUi, "ShowPurchaseUi must be false while PurchaseUrl is null.");

        // Key for another product (optimer) must not unlock Tune Pro.
        EntitlementSnapshot wrongProduct = service.ActivateKey("OPTIMER-ONLY-KEY");
        Assert.IsFalse(wrongProduct.IsPro);
        Assert.IsFalse(string.IsNullOrWhiteSpace(wrongProduct.StatusMessage));

        // Valid Tune key unlocks Pro and persists to disk.
        EntitlementSnapshot activated = service.ActivateKey("VALID-TUNE-KEY");
        Assert.IsTrue(activated.IsPro);
        Assert.AreEqual("Alice Vibeworker", activated.RegisteredTo);
        Assert.IsFalse(activated.ShowPurchaseUi);

        var reloaded = new EntitlementService(tempDir.Path, fakeVerifier);
        Assert.IsTrue(reloaded.Current.IsPro);
        Assert.AreEqual("Alice Vibeworker", reloaded.Current.RegisteredTo);

        // Deactivate clears Pro without deleting the file.
        reloaded.DeactivateKey();
        Assert.IsFalse(reloaded.Current.IsPro);
    }

    [TestMethod]
    public async Task UpdateCheckerHandlesAvailableCurrentNonHttpsAndOversizedPayloadsAsync()
    {
        var installed = new Version(1, 0, 0);

        // 1. Newer HTTPS release available.
        using (var checker = new UpdateChecker(new StubHttpMessageHandler(
            HttpStatusCode.OK,
            """{"version":"1.2.0","url":"https://tune.ambysto.com/windows/AmbystoTune-1.2.0.msi"}""")))
        {
            UpdateResult available = await checker.CheckAsync(installed, CancellationToken.None).ConfigureAwait(false);
            Assert.AreEqual(UpdateState.Available, available.State);
            Assert.AreEqual(new Version(1, 2, 0), available.Version);
            Assert.AreEqual(new Uri("https://tune.ambysto.com/windows/AmbystoTune-1.2.0.msi"), available.DownloadPage);
        }

        // 2. Installed version is already current.
        using (var checker = new UpdateChecker(new StubHttpMessageHandler(
            HttpStatusCode.OK,
            """{"version":"1.0.0","url":"https://tune.ambysto.com/windows/AmbystoTune-1.0.0.msi"}""")))
        {
            UpdateResult current = await checker.CheckAsync(installed, CancellationToken.None).ConfigureAwait(false);
            Assert.AreEqual(UpdateState.Current, current.State);
        }

        // 3. Non-HTTPS download URL is refused as Failed.
        using (var checker = new UpdateChecker(new StubHttpMessageHandler(
            HttpStatusCode.OK,
            """{"version":"1.2.0","url":"http://tune.ambysto.com/windows/AmbystoTune-1.2.0.msi"}""")))
        {
            UpdateResult insecure = await checker.CheckAsync(installed, CancellationToken.None).ConfigureAwait(false);
            Assert.AreEqual(UpdateState.Failed, insecure.State);
        }

        // 4. Oversized payload (> MaxManifestBytes) is refused as Failed.
        string oversized = "{\"version\":\"1.2.0\",\"url\":\"https://tune.ambysto.com/" + new string('a', UpdateChecker.MaxManifestBytes + 512) + "\"}";
        using (var checker = new UpdateChecker(new StubHttpMessageHandler(HttpStatusCode.OK, oversized)))
        {
            UpdateResult tooBig = await checker.CheckAsync(installed, CancellationToken.None).ConfigureAwait(false);
            Assert.AreEqual(UpdateState.Failed, tooBig.State);
        }
    }

    private sealed class StubLicenseCheck : ILicenseCheck
    {
        private readonly Func<string, LicenseCheckResult> _fn;

        public StubLicenseCheck(Func<string, LicenseCheckResult> fn)
        {
            _fn = fn;
        }

        public LicenseCheckResult Verify(string keyText) => _fn(keyText);
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _statusCode;
        private readonly byte[] _payload;

        public StubHttpMessageHandler(HttpStatusCode statusCode, string json)
        {
            _statusCode = statusCode;
            _payload = Encoding.UTF8.GetBytes(json);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(_statusCode)
            {
                Content = new ByteArrayContent(_payload)
            };
            return Task.FromResult(response);
        }
    }
}
