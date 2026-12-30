using System.Runtime.CompilerServices;
using Graphics3DSpike;
using WebGpuSharp;
using WebGpuSharp.FFI;
using WebGpuSharp.Internal;
using GpuBuffer = WebGpuSharp.Buffer;

namespace Headless3D;

// WebGPUSharp 0.6.0 takes a second native reference when it wraps an object it created and only ever
// gives one back, so whatever is made more than once is released here.
public static class Lifetime
{
    private static class Inner<T> where T : unmanaged, IEquatable<T>, IWebGpuHandle<T>
    {
        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_safeHandle")] public static extern ref WebGpuSafeHandle<T> Safe(WebGPUManagedHandleBase<T> value);
    }

    private static void Release<T>(WebGPUManagedHandleBase<T> value) where T : unmanaged, IEquatable<T>, IWebGpuHandle<T>
    {
        var safe = Inner<T>.Safe(value);
        if (T.IsNull(safe.Handle)) return;
        T.Release(safe.Handle);
        safe.Dispose();
    }

    public static void Free(Surface value) => Release(value);
    public static void Free(Texture value) => Release(value);
    public static void Free(TextureView value) => Release(value);
    public static void Free(GpuBuffer value) => Release(value);
    public static void Free(BindGroup value) => Release(value);
    public static void Free(Sampler value) => Release(value);
    public static void Free(RenderPipeline value) => Release(value);
    public static void Free(ShaderModule value) => Release(value);
    public static void Free(BindGroupLayout value) => Release(value);
    public static void Free(PipelineLayout value) => Release(value);

    public static void Free(Gpu gpu)
    {
        Release(gpu.Queue);
        Release(gpu.Device);
        Release(gpu.Adapter);
    }
}
