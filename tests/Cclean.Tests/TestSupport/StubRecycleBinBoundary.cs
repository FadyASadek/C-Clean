using System.Collections.Concurrent;
using System.ComponentModel;
using Cclean.Boundaries;

namespace Cclean.Tests.TestSupport;

public sealed class StubRecycleBinBoundary : IRecycleBinBoundary
{
    private readonly object _stateLock = new();
    private readonly ConcurrentQueue<string> _queryCalls = new();
    private readonly ConcurrentQueue<string> _emptyCalls = new();
    private RecycleBinInfo _info;

    public StubRecycleBinBoundary(long sizeBytes = 0L, long itemCount = 0L)
        : this(new RecycleBinInfo(sizeBytes, itemCount))
    {
    }

    public StubRecycleBinBoundary(RecycleBinInfo info)
    {
        _info = info;
    }

    public RecycleBinInfo Info
    {
        get
        {
            lock (_stateLock)
            {
                return _info;
            }
        }
        set
        {
            lock (_stateLock)
            {
                _info = value;
            }
        }
    }

    public Win32Exception? QueryException { get; set; }

    public Win32Exception? EmptyException { get; set; }

    public bool ClearInfoOnEmpty { get; set; } = true;

    public IReadOnlyList<string> QueryCalls => _queryCalls.ToArray();

    public IReadOnlyList<string> EmptyCalls => _emptyCalls.ToArray();

    public RecycleBinInfo Query(string rootPath)
    {
        _queryCalls.Enqueue(rootPath);

        if (QueryException is not null)
        {
            throw QueryException;
        }

        return Info;
    }

    public void Empty(string rootPath)
    {
        _emptyCalls.Enqueue(rootPath);

        if (EmptyException is not null)
        {
            throw EmptyException;
        }

        if (ClearInfoOnEmpty)
        {
            Info = new RecycleBinInfo(0L, 0L);
        }
    }
}
