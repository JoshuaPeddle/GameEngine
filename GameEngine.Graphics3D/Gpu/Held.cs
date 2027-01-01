using WebGpuSharp.FFI;

namespace GameEngine.Graphics3D.Gpu;

/// <summary>One reference to one GPU object, given back once. The binding's own wrappers take a second one and never return it.</summary>
internal sealed class Held<T> : IDisposable where T : unmanaged, IEquatable<T>, IWebGpuHandle<T>
{
    private readonly T _handle;
    private int _released;

    public Held(T handle)
    {
        if (T.IsNull(handle)) throw new InvalidOperationException($"The GPU gave no {typeof(T).Name.Replace("Handle", "")}.");
        _handle = handle;
    }

    public T Handle => _released == 0 ? _handle : throw new ObjectDisposedException(typeof(T).Name);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) == 0) T.Release(_handle);
    }
}
