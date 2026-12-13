using System.Runtime.InteropServices;

namespace Cclean.Portable;

public interface IExistingWindowActivator
{
    bool TryActivateExistingWindow(string windowTitle);
}

public sealed class WindowsForegroundWindowActivator : IExistingWindowActivator
{
    private const int SwShow = 5;
    private const int SwRestore = 9;

    public bool TryActivateExistingWindow(string windowTitle)
    {
        if (string.IsNullOrWhiteSpace(windowTitle))
        {
            return false;
        }

        IntPtr existingWindowHandle = FindWindowW(null, windowTitle);
        if (existingWindowHandle == IntPtr.Zero)
        {
            return false;
        }

        int showCommand = IsIconic(existingWindowHandle) ? SwRestore : SwShow;
        ShowWindow(existingWindowHandle, showCommand);
        return SetForegroundWindow(existingWindowHandle);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}

public sealed class SingleInstanceGuard : IDisposable
{
    public const string DefaultMutexName = @"Local\C-Clean-Portable-SingleInstance-v4";
    public const string DefaultWindowTitle = "C-Clean Portable";

    private Mutex? _mutex;
    private int _hasOwnership;

    private SingleInstanceGuard(Mutex? mutex, bool isPrimaryInstance, bool activatedExistingInstance)
    {
        _mutex = mutex;
        _hasOwnership = isPrimaryInstance && mutex is not null ? 1 : 0;
        IsPrimaryInstance = isPrimaryInstance;
        ActivatedExistingInstance = activatedExistingInstance;
    }

    public bool IsPrimaryInstance { get; }

    public bool ActivatedExistingInstance { get; }

    public static SingleInstanceGuard TryAcquire(
        string mutexName = DefaultMutexName,
        TimeSpan acquireTimeout = default,
        IExistingWindowActivator? windowActivator = null,
        string windowTitle = DefaultWindowTitle)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mutexName);
        ArgumentOutOfRangeException.ThrowIfLessThan(acquireTimeout, TimeSpan.Zero);

        Mutex? candidateMutex = TryAcquireMutex(mutexName, acquireTimeout);
        if (candidateMutex is not null)
        {
            return new SingleInstanceGuard(
                candidateMutex,
                isPrimaryInstance: true,
                activatedExistingInstance: false);
        }

        IExistingWindowActivator activator = windowActivator ?? new WindowsForegroundWindowActivator();
        bool activatedExisting = activator.TryActivateExistingWindow(windowTitle);
        return new SingleInstanceGuard(
            mutex: null,
            isPrimaryInstance: false,
            activatedExistingInstance: activatedExisting);
    }

    public void Release()
    {
        Mutex? ownedMutex = Interlocked.Exchange(ref _mutex, null);
        bool hadOwnership = Interlocked.Exchange(ref _hasOwnership, 0) == 1;
        if (ownedMutex is null)
        {
            return;
        }

        try
        {
            if (hadOwnership)
            {
                ownedMutex.ReleaseMutex();
            }
        }
        catch (ApplicationException)
        {
            // Shutdown may release on a different thread than the acquirer; disposing still frees the kernel handle.
        }
        catch (ObjectDisposedException)
        {
            // Already disposed by an earlier release call.
        }
        finally
        {
            ownedMutex.Dispose();
        }
    }

    public void Dispose() => Release();

    private static Mutex? TryAcquireMutex(string mutexName, TimeSpan acquireTimeout)
    {
        Mutex? mutex = null;
        try
        {
            mutex = new Mutex(initiallyOwned: false, name: mutexName);
            if (WaitForOwnership(mutex, acquireTimeout))
            {
                return mutex;
            }
        }
        catch (UnauthorizedAccessException)
        {
            // An elevated primary instance may restrict the mutex ACL from standard-user processes.
        }
        catch
        {
            mutex?.Dispose();
            throw;
        }

        mutex?.Dispose();
        return null;
    }

    private static bool WaitForOwnership(Mutex mutex, TimeSpan acquireTimeout)
    {
        try
        {
            return mutex.WaitOne(acquireTimeout);
        }
        catch (AbandonedMutexException)
        {
            // An abandoned mutex still transfers ownership to this process after a prior crash.
            return true;
        }
    }
}
