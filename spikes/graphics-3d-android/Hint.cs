using System.Runtime.InteropServices;

namespace Proof3D;

// Tells Android how long a frame may take and how long it took, so that it does not lower the clock too far.
public sealed unsafe class Hint : IDisposable
{
    [DllImport("android")] private static extern nint APerformanceHint_getManager();
    [DllImport("android")] private static extern nint APerformanceHint_createSession(nint manager, int* threads, nuint count, long target);
    [DllImport("android")] private static extern int APerformanceHint_reportActualWorkDuration(nint session, long spent);
    [DllImport("android")] private static extern void APerformanceHint_closeSession(nint session);

    private nint _session;

    public Hint(long target, params int[] threads)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return;
        nint manager = APerformanceHint_getManager();
        fixed (int* first = threads) _session = manager == 0 ? 0 : APerformanceHint_createSession(manager, first, (nuint)threads.Length, target);
    }

    public bool Works => _session != 0;

    public void Report(long spent) { if (_session != 0 && spent > 0) APerformanceHint_reportActualWorkDuration(_session, spent); }

    public void Dispose()
    {
        if (_session != 0) APerformanceHint_closeSession(_session);
        _session = 0;
    }
}
