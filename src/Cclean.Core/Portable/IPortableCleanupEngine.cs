using Cclean.Boundaries;
using Cclean.Safety;

namespace Cclean.Portable;

public sealed record PortableEngineBoundaries(
    IFileSystemBoundary FileSystem,
    IProcessInspector ProcessInspector,
    IRecycleBinBoundary RecycleBin,
    ISystemEnvironmentBoundary SystemEnvironment);

public sealed record PortableEngineV3Boundaries(
    IFileLockInspector FileLockInspector,
    IProcessExecutableInspector ProcessExecutableInspector,
    IStorageDriveInspector StorageDriveInspector,
    IUserEnvironmentBoundary UserEnvironment,
    IPortableActionRunner ActionRunner,
    IFileVersionInspector FileVersionInspector,
    IRecycleBinAgedInspector? RecycleBinAgedInspector = null)
{
    public static PortableEngineV3Boundaries CreateWindowsDefaults(
        IFileSystemBoundary fileSystem,
        string? targetUserSid = null)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        return new PortableEngineV3Boundaries(
            new WindowsRestartManagerBoundary(fileSystem),
            new WindowsProcessExecutableInspector(),
            new WindowsStorageDriveInspector(),
            new WindowsUserEnvironmentBoundary(),
            new WindowsPortableActionRunner(),
            new WindowsFileVersionInspector(fileSystem),
            RecycleBinAgedService.CreateForTargetUserSid(fileSystem, targetUserSid));
    }

    public static PortableEngineV3Boundaries CreatePassiveNoOp() =>
        new(
            new PassiveFileLockInspector(),
            new PassiveProcessExecutableInspector(),
            new PassiveStorageDriveInspector(),
            new PassiveUserEnvironmentBoundary(),
            new PassivePortableActionRunner(),
            new PassiveFileVersionInspector(),
            new PassiveRecycleBinAgedInspector());

    internal static IRecycleBinAgedInspector CreatePassiveRecycleBinAgedInspector() =>
        new PassiveRecycleBinAgedInspector();

    private sealed class PassiveFileLockInspector : IFileLockInspector
    {
        private static readonly FileLockInspectionResult Unlocked = new(false, []);

        public FileLockInspectionResult InspectFiles(IReadOnlyList<string> filePaths, TimeSpan timeout) => Unlocked;
    }

    private sealed class PassiveProcessExecutableInspector : IProcessExecutableInspector
    {
        public IReadOnlyList<string> GetRunningProcessExecutablePaths() => [];
    }

    private sealed class PassiveStorageDriveInspector : IStorageDriveInspector
    {
        public IReadOnlyList<StorageDriveDescriptor> GetDrives() => [];
    }

    private sealed class PassiveUserEnvironmentBoundary : IUserEnvironmentBoundary
    {
        public string? GetUserEnvironmentVariable(string variableName) => null;

        public void SetUserEnvironmentVariable(string variableName, string value)
        {
        }
    }

    private sealed class PassivePortableActionRunner : IPortableActionRunner
    {
        public ToolCommandExecutionOutcome RunCommand(string executable, string arguments, TimeSpan timeout) =>
            new(
                ExitCode: -1,
                StandardOutput: string.Empty,
                StandardError: "External portable actions are not configured.",
                FailedToStart: true,
                ErrorMessage: "External portable actions are not configured.");

        public bool TryOpenFolder(string directoryPath) => false;
    }

    private sealed class PassiveFileVersionInspector : IFileVersionInspector
    {
        public Version? TryGetFileVersion(string filePath) => null;
    }

    private sealed class PassiveRecycleBinAgedInspector : IRecycleBinAgedInspector
    {
        private static readonly RecycleBinAgedScanSnapshot EmptySnapshot = new(0, 0, [], []);
        private static readonly RecycleBinAgedCleanOutcome EmptyCleanOutcome = new(0, 0, 0, 0);

        public RecycleBinAgedScanSnapshot InspectSystemDrive(string rootPath, TimeSpan minAge) => EmptySnapshot;

        public RecycleBinAgedCleanOutcome CleanAgedSystemDrive(
            string rootPath,
            TimeSpan minAge,
            CancellationToken cancellationToken = default) => EmptyCleanOutcome;
    }
}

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

    Task<PortableCleanResult> CleanAsync(
        PortableScanResult scanResult,
        IReadOnlySet<string> selectedCategoryIds,
        IReadOnlySet<string>? selectedSubItemIds,
        IProgress<PortableCleanProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        CleanAsync(scanResult, selectedCategoryIds, progress, cancellationToken);

    bool TryOpenFolder(string folderPath) => false;

    bool TryOpenRecycleBin() => false;

    Task<HibernationDisableResult> DisableHibernationAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new HibernationDisableResult
        {
            Succeeded = false,
            EstimatedBytesFreed = 0,
            UpdatedDriveSpace = GetCurrentDriveSpace(),
            Details = "Hibernation disable is not supported by this engine."
        });

    Task<HibernationDisableResult> EnableHibernationAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new HibernationDisableResult
        {
            Succeeded = false,
            EstimatedBytesFreed = 0,
            UpdatedDriveSpace = GetCurrentDriveSpace(),
            Details = "Hibernation enable is not supported by this engine."
        });

    Task<PortableCategoryAuditEntry> EmptyRecycleBinFullAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new PortableCategoryAuditEntry
        {
            CategoryId = PortableCategoryIds.RecycleBin,
            Status = PortableCategoryCleanStatus.Failed,
            BytesFreed = 0,
            DeletedCount = 0,
            LockedSkippedCount = 0,
            GuardrailRejectedCount = 0,
            Details = "Full Recycle Bin cleanup is not supported by this engine."
        });

    Task<DevRelocationResult> RelocateDevCachesAsync(
        string destinationDriveRoot,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new DevRelocationResult
        {
            Succeeded = false,
            TargetDevCacheRoot = string.Empty,
            BytesClearedFromSystemDrive = 0,
            AppliedEnvironmentVariables = new Dictionary<string, string>(),
            BlockingProcesses = [],
            Details = "Developer cache relocation is not supported by this engine."
        });
}
