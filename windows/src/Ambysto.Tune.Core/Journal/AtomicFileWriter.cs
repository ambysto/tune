using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Ambysto.Tune.Core.Journal;

internal static partial class AtomicFileWriter
{
    private const uint MoveFileReplaceExisting = 0x00000001;
    private const uint MoveFileWriteThrough = 0x00000008;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FlushFileBuffers(SafeFileHandle hFile);

    [LibraryImport("kernel32.dll", EntryPoint = "MoveFileExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MoveFileExW(string lpExistingFileName, string lpNewFileName, uint dwFlags);

    internal static bool TryWriteAtomically(string targetPath, byte[] utf8Bytes, out string? errorMessage)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        ArgumentNullException.ThrowIfNull(utf8Bytes);

        try
        {
            string? parentDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            string tempPath = $"{targetPath}.tmp.{Guid.NewGuid():N}";
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.Write(utf8Bytes, 0, utf8Bytes.Length);
                fs.Flush(flushToDisk: true);
                _ = FlushFileBuffers(fs.SafeFileHandle);
            }

            if (!MoveFileExW(tempPath, targetPath, MoveFileReplaceExisting | MoveFileWriteThrough))
            {
                int err = Marshal.GetLastWin32Error();
                errorMessage = $"MoveFileExW failed with Win32 error {err}.";
                return false;
            }

            errorMessage = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errorMessage = ex.Message;
            return false;
        }
    }
}
