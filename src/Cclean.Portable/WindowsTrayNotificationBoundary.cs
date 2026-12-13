using System.Diagnostics;
using System.Runtime.InteropServices;
using Cclean.Boundaries;

namespace Cclean.Portable;

public sealed class WindowsTrayNotificationBoundary : INotificationBoundary
{
    private const string HiddenWindowClassName = "STATIC";
    private const string TrayTooltipText = "C-Clean Portable";
    private const uint TrayIconId = 1u;
    private const uint NimAdd = 0x00000000u;
    private const uint NimDelete = 0x00000002u;
    private const uint NifIcon = 0x00000002u;
    private const uint NifTip = 0x00000004u;
    private const uint NifInfo = 0x00000010u;
    private const uint NiifInfo = 0x00000001u;
    private const uint NiifWarning = 0x00000002u;
    private const int TipBufferLength = 128;
    private const int MaxTipLength = TipBufferLength - 1;
    private const int InfoBodyBufferLength = 256;
    private const int MaxInfoBodyLength = InfoBodyBufferLength - 1;
    private const int InfoTitleBufferLength = 64;
    private const int MaxInfoTitleLength = InfoTitleBufferLength - 1;
    private const int ShellRegistrationDelayMs = 250;

    private static readonly IntPtr HwndMessage = new(-3);
    private static readonly IntPtr IdiWarning = new(32515);
    private static readonly IntPtr IdiInformation = new(32516);

    public bool TryShowNotification(NotificationMessage message)
    {
        if (message is null
            || (string.IsNullOrWhiteSpace(message.Title) && string.IsNullOrWhiteSpace(message.Body)))
        {
            return false;
        }

        try
        {
            return ShowViaShellNotifyIcon(message);
        }
        catch (Exception ex)
        {
            // Best-effort tray notifications must never crash headless background checks.
            Trace.TraceWarning($"Tray notification failed gracefully: {ex.Message}");
            return false;
        }
    }

    private static bool ShowViaShellNotifyIcon(NotificationMessage message)
    {
        IntPtr hiddenWindowHandle = CreateHiddenMessageWindow();
        if (hiddenWindowHandle == IntPtr.Zero)
        {
            return false;
        }

        LoadedIcon notificationIcon = default;
        NotifyIconData iconData = default;
        bool iconAdded = false;

        try
        {
            IntPtr fallbackStockIcon = message.IsWarning ? IdiWarning : IdiInformation;
            notificationIcon = LoadNotificationIcon(fallbackStockIcon);
            iconData = BuildNotifyIconData(hiddenWindowHandle, notificationIcon.Handle, message);

            iconAdded = Shell_NotifyIconW(NimAdd, ref iconData);
            if (!iconAdded)
            {
                return false;
            }

            // Allow Windows Shell / Action Center to register the balloon payload before icon teardown.
            Thread.Sleep(ShellRegistrationDelayMs);
            return true;
        }
        finally
        {
            if (iconAdded)
            {
                Shell_NotifyIconW(NimDelete, ref iconData);
            }

            DestroyWindowAndIcon(notificationIcon, hiddenWindowHandle);
        }
    }

    private static IntPtr CreateHiddenMessageWindow() =>
        CreateWindowExW(
            dwExStyle: 0u,
            lpClassName: HiddenWindowClassName,
            lpWindowName: string.Empty,
            dwStyle: 0u,
            x: 0,
            y: 0,
            nWidth: 0,
            nHeight: 0,
            hWndParent: HwndMessage,
            hMenu: IntPtr.Zero,
            hInstance: IntPtr.Zero,
            lpParam: IntPtr.Zero);

    private static LoadedIcon LoadNotificationIcon(IntPtr fallbackStockIcon)
    {
        string? processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            IntPtr[] smallIcons = new IntPtr[1];
            uint extractedCount = ExtractIconExW(processPath, 0, null, smallIcons, 1u);
            if (extractedCount > 0u && extractedCount != uint.MaxValue && smallIcons[0] != IntPtr.Zero)
            {
                return new LoadedIcon(smallIcons[0], OwnsHandle: true);
            }
        }

        IntPtr stockIconHandle = LoadIconW(IntPtr.Zero, fallbackStockIcon);
        return new LoadedIcon(stockIconHandle, OwnsHandle: false);
    }

    private static NotifyIconData BuildNotifyIconData(
        IntPtr windowHandle,
        IntPtr iconHandle,
        NotificationMessage message)
    {
        uint flags = NifTip | NifInfo | (iconHandle != IntPtr.Zero ? NifIcon : 0u);
        return new NotifyIconData
        {
            CbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
            HWnd = windowHandle,
            UId = TrayIconId,
            UFlags = flags,
            HIcon = iconHandle,
            SzTip = TruncateForNotifyField(TrayTooltipText, MaxTipLength),
            SzInfo = TruncateForNotifyField(message.Body, MaxInfoBodyLength),
            SzInfoTitle = TruncateForNotifyField(message.Title, MaxInfoTitleLength),
            DwInfoFlags = message.IsWarning ? NiifWarning : NiifInfo
        };
    }

    private static void DestroyWindowAndIcon(LoadedIcon notificationIcon, IntPtr hiddenWindowHandle)
    {
        if (notificationIcon.OwnsHandle && notificationIcon.Handle != IntPtr.Zero)
        {
            DestroyIcon(notificationIcon.Handle);
        }

        if (hiddenWindowHandle != IntPtr.Zero)
        {
            DestroyWindow(hiddenWindowHandle);
        }
    }

    private static string TruncateForNotifyField(string? rawText, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return string.Empty;
        }

        int nullIndex = rawText.IndexOf('\0');
        string sanitized = (nullIndex >= 0 ? rawText[..nullIndex] : rawText).Trim();
        if (sanitized.Length <= maxLength)
        {
            return sanitized;
        }

        int cutLength = maxLength;
        if (cutLength > 0 && char.IsHighSurrogate(sanitized[cutLength - 1]))
        {
            cutLength--;
        }

        return sanitized[..cutLength];
    }

    private readonly record struct LoadedIcon(IntPtr Handle, bool OwnsHandle);

    // Win32 NOTIFYICONDATAW (956 bytes on x86, 976 bytes on x64).
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint CbSize;
        public IntPtr HWnd;
        public uint UId;
        public uint UFlags;
        public uint UCallbackMessage;
        public IntPtr HIcon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = TipBufferLength)]
        public string? SzTip;

        public uint DwState;
        public uint DwStateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = InfoBodyBufferLength)]
        public string? SzInfo;

        public uint UTimeoutOrVersion;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = InfoTitleBufferLength)]
        public string? SzInfoTitle;

        public uint DwInfoFlags;
        public Guid GuidItem;
        public IntPtr HBalloonIcon;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint ExtractIconExW(
        string lpszFile,
        int nIconIndex,
        [Out] IntPtr[]? phiconLarge,
        [Out] IntPtr[]? phiconSmall,
        uint nIcons);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconData lpData);
}
