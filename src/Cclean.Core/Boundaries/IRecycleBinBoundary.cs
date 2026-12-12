namespace Cclean.Boundaries;

public readonly record struct RecycleBinInfo(long SizeBytes, long ItemCount);

public interface IRecycleBinBoundary
{
    RecycleBinInfo Query(string rootPath);

    void Empty(string rootPath);
}
