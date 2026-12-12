namespace Cclean.Boundaries;

public interface IFileVersionInspector
{
    Version? TryGetFileVersion(string filePath);
}
