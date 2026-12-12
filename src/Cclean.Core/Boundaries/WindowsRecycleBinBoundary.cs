using System.ComponentModel;
using System.Runtime.InteropServices;
using Cclean.Safety;

namespace Cclean.Boundaries;

public sealed class WindowsRecycleBinBoundary : IRecycleBinBoundary
{
    private const string RequiredSystemDriveRoot = @"C:\";
    private const uint SherbNoConfirmation = 0x00000001u;
    private const uint SherbNoProgressUi = 0x00000002u;
    private const uint SherbNoSound = 0x00000004u;
    private const uint SilentEmptyFlags = SherbNoConfirmation | SherbNoProgressUi | SherbNoSound;
    private const int HResultUnexpected = unchecked((int)0x8000FFFF);

    public RecycleBinInfo Query(string rootPath)
    {
        string validatedRoot = ValidateSystemDriveRoot(rootPath);
        ShQueryRbInfo recycleBinStats = new()
        {
            CbSize = (uint)Marshal.SizeOf<ShQueryRbInfo>()
        };

        int hresult = SHQueryRecycleBinW(validatedRoot, ref recycleBinStats);
        if (hresult < 0)
        {
            throw new Win32Exception(hresult);
        }

        return new RecycleBinInfo(
            Math.Max(0L, recycleBinStats.SizeBytes),
            Math.Max(0L, recycleBinStats.NumItems));
    }

    public void Empty(string rootPath)
    {
        string validatedRoot = ValidateSystemDriveRoot(rootPath);
        int hresult = SHEmptyRecycleBinW(IntPtr.Zero, validatedRoot, SilentEmptyFlags);

        // SHEmptyRecycleBinW returns E_UNEXPECTED when the target Recycle Bin is already empty.
        if (hresult == HResultUnexpected)
        {
            return;
        }

        if (hresult < 0)
        {
            throw new Win32Exception(hresult);
        }
    }

    // Never pass null or non-C:\ roots to shell32.dll: null empties Recycle Bins across all drives.
    public static string ValidateSystemDriveRoot(string? rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            throw new ArgumentException(
                $"Recycle Bin boundary requires explicit drive root {RequiredSystemDriveRoot}.",
                nameof(rootPath));
        }

        string normalizedRoot = NormalizeOrThrowArgumentException(rootPath);
        if (!string.Equals(normalizedRoot, RequiredSystemDriveRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"Recycle Bin boundary is strictly restricted to {RequiredSystemDriveRoot}; refusing '{rootPath}'.",
                nameof(rootPath));
        }

        return RequiredSystemDriveRoot;
    }

    private static string NormalizeOrThrowArgumentException(string rootPath)
    {
        try
        {
            return PathNormalization.NormalizeDriveRoot(rootPath);
        }
        catch (InvalidDataException exception)
        {
            throw new ArgumentException(
                $"Recycle Bin boundary requires drive root {RequiredSystemDriveRoot}; received '{rootPath}'.",
                nameof(rootPath),
                exception);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ShQueryRbInfo
    {
        public uint CbSize;
        public long SizeBytes;
        public long NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHQueryRecycleBinW(string pszRootPath, ref ShQueryRbInfo pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHEmptyRecycleBinW(IntPtr hwnd, string pszRootPath, uint dwFlags);
}
