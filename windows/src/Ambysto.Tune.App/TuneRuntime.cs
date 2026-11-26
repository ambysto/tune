using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Ambysto.Tune.Core.Journal;
using Ambysto.Tune.Core.Licensing;
using Ambysto.Tune.Core.Presets;
using Ambysto.Tune.Core.Privacy;
using Ambysto.Tune.Core.Registry;
using Ambysto.Tune.Core.Relaunch;
using Ambysto.Tune.Core.Search;
using Ambysto.Tune.Core.Startup;
using Ambysto.Tune.Core.Tweaks;

namespace Ambysto.Tune.App;

internal sealed partial class AppOptions
{
    public string OpenTarget { get; set; } = "tweaks";
    public string? SnapshotJsonPath { get; set; }
    public string? TestSeedFolder { get; set; }
    public string? JournalDirectory { get; set; }
    public string? RegistryRootPrefix { get; set; }
    public string? UserStartupFolder { get; set; }
    public string? CommonStartupFolder { get; set; }
    public bool SuppressShellLaunch { get; set; }
    public bool DevProOverride { get; set; }
    public bool DryRun { get; set; }
    public string? UpdateQaSpec { get; set; }

    public static AppOptions Parse(string[] args)
    {
        var options = new AppOptions();
        for (int i = 1; i < args.Length; i++)
        {
            string arg = args[i];
            if (string.Equals(arg, "--open", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                options.OpenTarget = args[++i].ToLowerInvariant();
            }
            else if (string.Equals(arg, "--snapshot-json", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                options.SnapshotJsonPath = args[++i];
            }
            else if (string.Equals(arg, "--test-seed", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                string seed = Path.GetFullPath(args[++i]);
                options.TestSeedFolder = seed;
                options.JournalDirectory = Path.Combine(seed, "Journal");
                string leaf = Path.GetFileName(seed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrWhiteSpace(leaf))
                {
                    leaf = "DefaultSeed";
                }
                options.RegistryRootPrefix = $@"Software\Ambysto\TuneTests\{leaf}";
                options.UserStartupFolder = Path.Combine(seed, "UserStartup");
                options.CommonStartupFolder = Path.Combine(seed, "CommonStartup");
                options.SuppressShellLaunch = true;
            }
            else if (string.Equals(arg, "--no-shell-launch", StringComparison.OrdinalIgnoreCase))
            {
                options.SuppressShellLaunch = true;
            }
        }

        ParseDebugFlags(args, options);
        return options;
    }

    static partial void ParseDebugFlags(string[] args, AppOptions options);

#if DEBUG
    static partial void ParseDebugFlags(string[] args, AppOptions options)
    {
        for (int i = 1; i < args.Length; i++)
        {
            string arg = args[i];
            if (string.Equals(arg, "--pro", StringComparison.OrdinalIgnoreCase))
            {
                options.DevProOverride = true;
            }
            else if (string.Equals(arg, "--journal-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                options.JournalDirectory = Path.GetFullPath(args[++i]);
            }
            else if (string.Equals(arg, "--registry-root", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                options.RegistryRootPrefix = args[++i];
            }
            else if (string.Equals(arg, "--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                options.DryRun = true;
            }
            else if (string.Equals(arg, "--update-qa", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                options.UpdateQaSpec = args[++i];
                options.SuppressShellLaunch = true;
            }
        }
    }
#endif
}

internal sealed class TuneRuntime : IDisposable
{
    public static readonly Version InstalledAppVersion = new(0, 1, 1);

    private MainWindow? _mainWindow;
    private bool _disposed;

    public TuneRuntime(AppOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Options = options;
        SystemLauncher.SuppressExternalLaunch = options.SuppressShellLaunch;

        string journalDir = !string.IsNullOrWhiteSpace(options.JournalDirectory)
            ? options.JournalDirectory
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ambysto", "Tune");
        Directory.CreateDirectory(journalDir);

        if (!string.IsNullOrWhiteSpace(options.UserStartupFolder))
        {
            Directory.CreateDirectory(options.UserStartupFolder);
        }
        if (!string.IsNullOrWhiteSpace(options.CommonStartupFolder))
        {
            Directory.CreateDirectory(options.CommonStartupFolder);
        }

        PreferenceStore = new Win32RegistryPreferenceStore(isolatedTestRootPrefix: options.RegistryRootPrefix);
        Journal = new JournalStore(journalDir);
        StartupStore = new Win32StartupApprovedStore(
            isolatedTestRootPrefix: options.RegistryRootPrefix,
            userStartupFolder: options.UserStartupFolder,
            commonStartupFolder: options.CommonStartupFolder);

        Engine = new TweakEngine(
            PreferenceStore,
            Journal,
            dryRun: options.DryRun)
        {
            StartupApprovedStore = StartupStore
        };

        Startup = new StartupManager(StartupStore, Journal);
        PrivacyReviews = new PrivacyReviewStore(journalDir);
        SearchService = new WindowsSearchService();
        Restarter = new ExplorerRestarter(dryRun: options.DryRun);
        Presets = ProFeatures.CreatePresetService(Engine);
        Entitlements = new EntitlementService(
            storageDirectory: journalDir,
            licenseCheck: TuneLicenseConfig.Instance,
            devProOverride: options.DevProOverride,
            purchaseUrl: null);
        Updates = CreateUpdateChecker(options.UpdateQaSpec);
    }

    public AppOptions Options { get; }
    public Win32RegistryPreferenceStore PreferenceStore { get; }
    public JournalStore Journal { get; }
    public Win32StartupApprovedStore StartupStore { get; }
    public TweakEngine Engine { get; }
    public StartupManager Startup { get; }
    public PrivacyReviewStore PrivacyReviews { get; }
    public WindowsSearchService SearchService { get; }
    public ExplorerRestarter Restarter { get; }
    // The Pro features come through one seam. The public build has none; a release build adds the private module.
    public IProFeatures ProFeatures { get; } = CreateProFeatures();
    public IPresetService? Presets { get; }
    public EntitlementService Entitlements { get; }
    public UpdateChecker Updates { get; }

    public static void RunHeadlessSnapshotAndExit(AppOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        using var runtime = new TuneRuntime(options);

        IReadOnlyList<TweakStateSnapshot> states = runtime.Engine.EvaluateAllStates();
        IReadOnlyList<StartupItemRow> startups = runtime.Startup.ListItems();
        IReadOnlyList<PrivacyCardView> privacyCards = runtime.PrivacyReviews.BuildViews(runtime.Engine);
        SearchStatusReport searchReport = runtime.SearchService.ReadStatus();

        string snapPath = Path.GetFullPath(options.SnapshotJsonPath!);
        string? snapDir = Path.GetDirectoryName(snapPath);
        if (!string.IsNullOrWhiteSpace(snapDir))
        {
            Directory.CreateDirectory(snapDir);
        }

        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("appId", "tune");
            writer.WriteString("version", InstalledAppVersion.ToString(3));
            writer.WriteBoolean("isPro", runtime.Entitlements.Current.IsPro);
            writer.WriteNumber("tweakCount", states.Count);
            writer.WriteNumber("startupCount", startups.Count);
            writer.WriteNumber("privacyCardCount", privacyCards.Count);
            writer.WriteString("searchServiceState", searchReport.ServiceState.ToString());
            writer.WriteNumber("activeJournalCount", runtime.Journal.GetActiveEntriesNewestFirst().Count);
            writer.WritePropertyName("tweaks");
            writer.WriteStartArray();
            foreach (TweakStateSnapshot s in states)
            {
                writer.WriteStartObject();
                writer.WriteString("id", s.Definition.Id);
                writer.WriteString("title", s.Definition.Title);
                writer.WriteString("group", s.Definition.Group.ToString());
                writer.WriteString("state", s.State.ToString());
                writer.WriteBoolean("isSwitchOn", s.IsSwitchOn);
                writer.WriteBoolean("isInteractive", s.IsInteractive);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        File.WriteAllBytes(snapPath, ms.ToArray());
    }

    public void ShowMainWindow(string section)
    {
        if (_mainWindow is null)
        {
            _mainWindow = new MainWindow(this);
        }

        _mainWindow.NavigateTo(section);
        _mainWindow.Activate();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        Updates.Dispose();
    }

    private static UpdateChecker CreateUpdateChecker(string? qaSpec)
    {
        if (string.IsNullOrWhiteSpace(qaSpec))
        {
            return new UpdateChecker();
        }

        string trimmed = qaSpec.Trim();
        if (trimmed.StartsWith("available:", StringComparison.OrdinalIgnoreCase))
        {
            string ver = trimmed.Substring("available:".Length).Trim();
            string json = $"{{\"version\":\"{ver}\",\"url\":\"https://tune.ambysto.com/windows/AmbystoTune-{ver}.msi\"}}";
            return new UpdateChecker(new QaHttpMessageHandler(HttpStatusCode.OK, json));
        }

        if (string.Equals(trimmed, "current", StringComparison.OrdinalIgnoreCase))
        {
            string ver = InstalledAppVersion.ToString(3);
            string json = $"{{\"version\":\"{ver}\",\"url\":\"https://tune.ambysto.com/windows/AmbystoTune-{ver}.msi\"}}";
            return new UpdateChecker(new QaHttpMessageHandler(HttpStatusCode.OK, json));
        }

        return new UpdateChecker(new QaHttpMessageHandler(HttpStatusCode.InternalServerError, "{}"));
    }

    private sealed class QaHttpMessageHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _code;
        private readonly byte[] _bytes;

        public QaHttpMessageHandler(HttpStatusCode code, string json)
        {
            _code = code;
            _bytes = Encoding.UTF8.GetBytes(json);
        }

        protected override System.Threading.Tasks.Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            System.Threading.CancellationToken cancellationToken)
        {
            var resp = new HttpResponseMessage(_code)
            {
                Content = new ByteArrayContent(_bytes)
            };
            return System.Threading.Tasks.Task.FromResult(resp);
        }
    }

#pragma warning disable CA1859 // the seam is the interface on purpose: the module's type exists in only one of the two builds
    private static IProFeatures CreateProFeatures()
#pragma warning restore CA1859
    {
#if TUNE_PRO
        return new Ambysto.Tune.Pro.ProModule();
#else
        return NoProFeatures.Instance;
#endif
    }
}
