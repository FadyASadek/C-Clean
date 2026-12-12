using Cclean.Boundaries;

namespace Cclean.Portable;

public sealed class ScopedRecycleBinCleaner
{
    public const string RequiredSystemDriveRoot = @"C:\";

    private readonly IRecycleBinBoundary _recycleBinBoundary;

    public ScopedRecycleBinCleaner(IRecycleBinBoundary recycleBinBoundary)
    {
        ArgumentNullException.ThrowIfNull(recycleBinBoundary);
        _recycleBinBoundary = recycleBinBoundary;
    }

    public static string ValidateSystemDriveRoot(string? rootPath) =>
        WindowsRecycleBinBoundary.ValidateSystemDriveRoot(rootPath);

    public RecycleBinInfo QuerySystemDrive(string? rootPath)
    {
        ValidateSystemDriveRoot(rootPath);
        return _recycleBinBoundary.Query(RequiredSystemDriveRoot);
    }

    public RecycleBinInfo EmptySystemDrive(string? rootPath)
    {
        ValidateSystemDriveRoot(rootPath);
        RecycleBinInfo currentRecycleBin = _recycleBinBoundary.Query(RequiredSystemDriveRoot);

        if (currentRecycleBin.SizeBytes > 0 || currentRecycleBin.ItemCount > 0)
        {
            _recycleBinBoundary.Empty(RequiredSystemDriveRoot);
        }

        return currentRecycleBin;
    }
}
