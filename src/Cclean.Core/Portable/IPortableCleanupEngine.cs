using Cclean.Boundaries;
using Cclean.Safety;

namespace Cclean.Portable;

public sealed record PortableEngineBoundaries(
    IFileSystemBoundary FileSystem,
    IProcessInspector ProcessInspector,
    IRecycleBinBoundary RecycleBin,
    ISystemEnvironmentBoundary SystemEnvironment);

public interface IPortableCleanupEngine
{
    DriveSpaceSnapshot GetCurrentDriveSpace();

    bool IsElevated { get; }

    bool IsReadOnlyUsbFallback { get; }

    string TargetDrive { get; }

    string MachineName { get; }

    Task<PortableScanResult> ScanAsync(
        IProgress<PortableScanProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<PortableCleanResult> CleanAsync(
        PortableScanResult scanResult,
        IReadOnlySet<string> selectedCategoryIds,
        IProgress<PortableCleanProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
