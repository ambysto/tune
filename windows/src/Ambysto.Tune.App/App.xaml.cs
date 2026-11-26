using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace Ambysto.Tune.App;

public partial class App : Application, IDisposable
{
    private const string AppUserModelId = "Ambysto.Tune";
    private TuneRuntime? _runtime;

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SetCurrentProcessExplicitAppUserModelID(string appID);

    public App()
    {
        UnhandledException += (_, e) => CrashLog.Append("UnhandledException", e.Exception, e.Message);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Append("AppDomain", e.ExceptionObject as Exception, null);
        InitializeComponent();
    }

    public void Dispose()
    {
        _runtime?.Dispose();
        GC.SuppressFinalize(this);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            _ = SetCurrentProcessExplicitAppUserModelID(AppUserModelId);
            AppOptions options = AppOptions.Parse(Environment.GetCommandLineArgs());

            if (!string.IsNullOrWhiteSpace(options.SnapshotJsonPath))
            {
                TuneRuntime.RunHeadlessSnapshotAndExit(options);
                Environment.Exit(0);
                return;
            }

            _runtime = new TuneRuntime(options);
            _runtime.ShowMainWindow(options.OpenTarget);
        }
        catch (Exception ex)
        {
            CrashLog.Append("OnLaunched", ex, null);
            throw;
        }
    }
}

internal static class CrashLog
{
    internal static void Append(string where, Exception? exception, string? message)
    {
        try
        {
            string folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Ambysto",
                "Tune");
            Directory.CreateDirectory(folder);
            string text = string.Create(
                CultureInfo.InvariantCulture,
                $"--- {DateTime.UtcNow:O} {where}\nmessage: {message}\n{exception}\n");
            File.AppendAllText(Path.Combine(folder, "crash.log"), text);
        }
        catch (Exception)
        {
        }
    }
}
