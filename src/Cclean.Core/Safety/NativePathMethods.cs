using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Cclean.Safety;

internal static class NativePathMethods
{
    internal const uint InvalidFileAttributes = 0xFFFFFFFFu;
    internal const uint FileShareRead = 0x00000001u;
    internal const uint FileShareWrite = 0x00000002u;
    internal const uint FileShareDelete = 0x00000004u;
    internal const uint OpenExisting = 3u;
    internal const uint FileFlagBackupSemantics = 0x02000000u;
    internal const uint FileFlagOpenNoRecall = 0x00100000u;
    internal const uint VolumeNameDos = 0x0u;
    internal const int GetFileExInfoStandard = 0;

    internal const int ErrorFileNotFound = 2;
    internal const int ErrorPathNotFound = 3;
    internal const int ErrorAccessDenied = 5;
    internal const int ErrorSharingViolation = 32;
    internal const int ErrorLockViolation = 33;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Win32FileAttributeData
    {
        public uint FileAttributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint FileSizeHigh;
        public uint FileSizeLow;

        public long FileSize => ((long)FileSizeHigh << 32) | FileSizeLow;

        public DateTime LastWriteTimeUtc =>
            DateTime.FromFileTimeUtc(((long)LastWriteTimeHigh << 32) | LastWriteTimeLow);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    internal static extern uint GetFileAttributesW(string lpFileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetFileAttributesExW(
        string lpFileName,
        int fInfoLevelId,
        out Win32FileAttributeData lpFileInformation);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    internal static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    internal static extern uint GetFinalPathNameByHandleW(
        SafeFileHandle hFile,
        [Out] char[] lpszFilePath,
        uint cchFilePath,
        uint dwFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    internal static extern uint GetLongPathNameW(
        string lpszShortPath,
        [Out] char[] lpszLongPath,
        uint cchBuffer);
}
