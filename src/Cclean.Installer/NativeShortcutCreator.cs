using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace Cclean.Installer;

public sealed class NativeShortcutCreator : IShortcutBoundary
{
    public void CreateShortcut(
        string shortcutPath,
        string targetExePath,
        string workingDirectory,
        string description,
        string iconPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(shortcutPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetExePath);

        string fullShortcutPath = Path.GetFullPath(shortcutPath);
        EnsureParentDirectoryExists(fullShortcutPath);

        IShellLinkW shellLink = (IShellLinkW)new ShellLinkComClass();
        try
        {
            ConfigureShortcutLink(shellLink, targetExePath, workingDirectory, description);
            ApplyShortcutIcon(shellLink, iconPath);

            IPersistFile persistFile = (IPersistFile)shellLink;
            persistFile.Save(fullShortcutPath, fRemember: true);
        }
        finally
        {
            Marshal.FinalReleaseComObject(shellLink);
        }
    }

    public void DeleteShortcut(string shortcutPath)
    {
        if (string.IsNullOrWhiteSpace(shortcutPath))
        {
            return;
        }

        string fullShortcutPath = Path.GetFullPath(shortcutPath);
        if (File.Exists(fullShortcutPath))
        {
            File.Delete(fullShortcutPath);
        }
    }

    private static void EnsureParentDirectoryExists(string fullShortcutPath)
    {
        string? parentDirectory = Path.GetDirectoryName(fullShortcutPath);
        if (!string.IsNullOrWhiteSpace(parentDirectory))
        {
            Directory.CreateDirectory(parentDirectory);
        }
    }

    private static void ConfigureShortcutLink(
        IShellLinkW shellLink,
        string targetExePath,
        string workingDirectory,
        string description)
    {
        shellLink.SetPath(Path.GetFullPath(targetExePath));

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            shellLink.SetWorkingDirectory(Path.GetFullPath(workingDirectory));
        }

        if (!string.IsNullOrWhiteSpace(description))
        {
            shellLink.SetDescription(description);
        }
    }

    private static void ApplyShortcutIcon(IShellLinkW shellLink, string iconPath)
    {
        if (string.IsNullOrWhiteSpace(iconPath))
        {
            return;
        }

        (string resolvedIconPath, int iconIndex) = ParseIconLocation(iconPath);
        shellLink.SetIconLocation(resolvedIconPath, iconIndex);
    }

    private static (string IconFilePath, int IconIndex) ParseIconLocation(string iconLocation)
    {
        int lastCommaIndex = iconLocation.LastIndexOf(',');
        int lastSeparatorIndex = Math.Max(iconLocation.LastIndexOf('\\'), iconLocation.LastIndexOf('/'));

        if (lastCommaIndex > lastSeparatorIndex
            && int.TryParse(
                iconLocation.AsSpan(lastCommaIndex + 1).Trim(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int parsedIndex))
        {
            string filePart = iconLocation[..lastCommaIndex].Trim();
            if (!string.IsNullOrWhiteSpace(filePart))
            {
                return (Path.GetFullPath(filePart), parsedIndex);
            }
        }

        return (Path.GetFullPath(iconLocation.Trim()), 0);
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    [ClassInterface(ClassInterfaceType.None)]
    private class ShellLinkComClass
    {
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath(IntPtr pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription(IntPtr pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory(IntPtr pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments(IntPtr pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out ushort pwHotkey);
        void SetHotkey(ushort wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation(IntPtr pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
