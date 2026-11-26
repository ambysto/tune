using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Ambysto.Tune.Core.Relaunch;

public enum ExplorerRestartStatus
{
    Restarted,
    DryRunPrinted,
    RefusedDidNotExitInTime,
    RefusedNoShellWindowFound,
    RefusedStartFailed
}

public sealed record ExplorerRestartResult(
    ExplorerRestartStatus Status,
    string Message);

public interface IExplorerProcessController
{
    bool TryRequestPoliteExit(out int explorerPid);
    bool WaitForExit(int explorerPid, TimeSpan timeout);
    bool TryStartExplorer();
    bool WaitForNewExplorer(int previousPid, TimeSpan timeout);
}

public sealed partial class ExplorerRestarter
{
    public static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(10);

    private readonly IExplorerProcessController _controller;
    private readonly bool _dryRun;

    public ExplorerRestarter(IExplorerProcessController? controller = null, bool dryRun = false)
    {
        _controller = controller ?? new Win32ExplorerProcessController();
        _dryRun = dryRun;
    }

    public ExplorerRestartResult RestartPolite()
    {
        if (_dryRun)
        {
            Console.WriteLine("[DRY-RUN] Would politely request Windows Explorer exit (0x05B4) and relaunch explorer.exe.");
            return new ExplorerRestartResult(
                ExplorerRestartStatus.DryRunPrinted,
                "Dry-run: would politely restart Windows Explorer.");
        }

        if (!_controller.TryRequestPoliteExit(out int explorerPid))
        {
            return new ExplorerRestartResult(
                ExplorerRestartStatus.RefusedNoShellWindowFound,
                "Could not locate the Windows Explorer taskbar window (Shell_TrayWnd) to request a polite exit.");
        }

        if (!_controller.WaitForExit(explorerPid, ExitTimeout))
        {
            return new ExplorerRestartResult(
                ExplorerRestartStatus.RefusedDidNotExitInTime,
                "Windows Explorer did not exit within 5 seconds; Tune did not force-terminate it.");
        }

        if (!_controller.TryStartExplorer())
        {
            return new ExplorerRestartResult(
                ExplorerRestartStatus.RefusedStartFailed,
                "Could not launch a new Windows Explorer process.");
        }

        if (!_controller.WaitForNewExplorer(explorerPid, StartTimeout))
        {
            return new ExplorerRestartResult(
                ExplorerRestartStatus.RefusedStartFailed,
                "Started Windows Explorer, but the shell window did not reappear within 10 seconds.");
        }

        return new ExplorerRestartResult(
            ExplorerRestartStatus.Restarted,
            "Windows Explorer was politely restarted.");
    }

    private sealed partial class Win32ExplorerProcessController : IExplorerProcessController
    {
        private const uint WmExitExplorerPolite = 0x05B4;

        [LibraryImport("user32.dll", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
        private static partial IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

        [LibraryImport("user32.dll", SetLastError = true)]
        private static partial uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [LibraryImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        public bool TryRequestPoliteExit(out int explorerPid)
        {
            explorerPid = 0;
            IntPtr trayHwnd = FindWindowW("Shell_TrayWnd", null);
            if (trayHwnd == IntPtr.Zero)
            {
                return false;
            }

            _ = GetWindowThreadProcessId(trayHwnd, out uint pid);
            if (pid == 0)
            {
                return false;
            }

            explorerPid = (int)pid;
            return PostMessageW(trayHwnd, WmExitExplorerPolite, IntPtr.Zero, IntPtr.Zero);
        }

        public bool WaitForExit(int explorerPid, TimeSpan timeout)
        {
            try
            {
                using Process proc = Process.GetProcessById(explorerPid);
                return proc.WaitForExit((int)timeout.TotalMilliseconds);
            }
            catch (ArgumentException)
            {
                // Already exited.
                return true;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }

        public bool TryStartExplorer()
        {
            try
            {
                string explorerExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                var psi = new ProcessStartInfo
                {
                    FileName = explorerExe,
                    UseShellExecute = false
                };
                using Process? started = Process.Start(psi);
                return started is not null;
            }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                return false;
            }
        }

        public bool WaitForNewExplorer(int previousPid, TimeSpan timeout)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.Elapsed < timeout)
            {
                IntPtr trayHwnd = FindWindowW("Shell_TrayWnd", null);
                if (trayHwnd != IntPtr.Zero)
                {
                    _ = GetWindowThreadProcessId(trayHwnd, out uint pid);
                    if (pid != 0 && (int)pid != previousPid)
                    {
                        return true;
                    }
                }

                Thread.Sleep(100);
            }

            return false;
        }
    }
}
