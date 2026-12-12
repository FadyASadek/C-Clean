namespace Cclean.Boundaries;

public readonly record struct DriveSpaceSnapshot(
    string DriveRoot,
    long TotalBytes,
    long FreeBytes)
{
    public long UsedBytes => Math.Max(0L, TotalBytes - FreeBytes);
}

public interface ISystemEnvironmentBoundary
{
    string GetSystemDriveRoot();

    DriveSpaceSnapshot GetDriveSpace(string driveRoot);

    bool IsElevated();

    string GetMachineName();

    string? GetEnvironmentVariable(string variableName);

    string GetCurrentUiLanguageCode();

    bool IsWindowsUpdateActive();
}
