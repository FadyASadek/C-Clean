namespace Cclean.Boundaries;

public sealed record FileLockInspectionResult(
    bool IsLockedByActiveProcess,
    IReadOnlyList<string> LockingProcessNames);

public interface IFileLockInspector
{
    FileLockInspectionResult InspectFiles(IReadOnlyList<string> filePaths, TimeSpan timeout);
}
