namespace Cclean.Safety;

public static class FileAttributeFlags
{
    public const int DirectoryMask = 0x00000010;
    public const int ReparsePointMask = 0x00000400;
    public const int OfflineMask = 0x00001000;
    public const int RecallOnOpenMask = 0x00040000;
    public const int RecallOnDataAccessMask = 0x00400000;

    // Cloud Files filter drivers (e.g. OneDrive) tag unhydrated placeholders with these bits;
    // opening a data handle on any of them triggers silent network recall.
    private const int CloudPlaceholderMask = OfflineMask | RecallOnOpenMask | RecallOnDataAccessMask;

    public static bool IsDirectory(int rawAttributes) =>
        (rawAttributes & DirectoryMask) != 0;

    public static bool IsReparsePoint(int rawAttributes) =>
        (rawAttributes & ReparsePointMask) != 0;

    public static bool IsCloudPlaceholder(int rawAttributes) =>
        (rawAttributes & CloudPlaceholderMask) != 0;
}
