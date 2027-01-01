using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using WebGpuSharp;
using WebGpuSharp.FFI;

// Every call to Dawn passes plain values. Without this .NET leaves out code for the browser that it then asks for.
[assembly: DisableRuntimeMarshalling]

namespace GameEngine.Graphics3D.Gpu;

/// <summary>What a device reported so far.</summary>
internal sealed class GpuEvents
{
    public readonly List<string> Errors = [];
    public string? Lost;
}

/// <summary>
/// What Dawn calls back. Each has a second entry for browsers: C hands a text over by value, which means by address in
/// WebAssembly, and .NET 10 does not translate that for a method called from outside. It also finds no such method in a nested class.
/// </summary>
internal static unsafe class GpuCallbacks
{
    public static delegate* unmanaged[Cdecl]<RequestAdapterStatus, AdapterHandle, StringViewFFI, void*, void*, void> Adapter => OperatingSystem.IsBrowser()
        ? (delegate* unmanaged[Cdecl]<RequestAdapterStatus, AdapterHandle, StringViewFFI, void*, void*, void>)(delegate* unmanaged[Cdecl]<RequestAdapterStatus, nuint, StringViewFFI*, void*, void*, void>)&BrowserAdapter : &NativeAdapter;
    public static delegate* unmanaged[Cdecl]<RequestDeviceStatus, DeviceHandle, StringViewFFI, void*, void*, void> Device => OperatingSystem.IsBrowser()
        ? (delegate* unmanaged[Cdecl]<RequestDeviceStatus, DeviceHandle, StringViewFFI, void*, void*, void>)(delegate* unmanaged[Cdecl]<RequestDeviceStatus, nuint, StringViewFFI*, void*, void*, void>)&BrowserDevice : &NativeDevice;
    public static delegate* unmanaged[Cdecl]<MapAsyncStatus, StringViewFFI, void*, void*, void> Mapped => OperatingSystem.IsBrowser()
        ? (delegate* unmanaged[Cdecl]<MapAsyncStatus, StringViewFFI, void*, void*, void>)(delegate* unmanaged[Cdecl]<MapAsyncStatus, StringViewFFI*, void*, void*, void>)&BrowserMapped : &NativeMapped;
    public static delegate* unmanaged[Cdecl]<DeviceHandle*, ErrorType, StringViewFFI, void*, void*, void> Error => OperatingSystem.IsBrowser()
        ? (delegate* unmanaged[Cdecl]<DeviceHandle*, ErrorType, StringViewFFI, void*, void*, void>)(delegate* unmanaged[Cdecl]<DeviceHandle*, ErrorType, StringViewFFI*, void*, void*, void>)&BrowserError : &NativeError;
    public static delegate* unmanaged[Cdecl]<DeviceHandle*, DeviceLostReason, StringViewFFI, void*, void*, void> Lost => OperatingSystem.IsBrowser()
        ? (delegate* unmanaged[Cdecl]<DeviceHandle*, DeviceLostReason, StringViewFFI, void*, void*, void>)(delegate* unmanaged[Cdecl]<DeviceHandle*, DeviceLostReason, StringViewFFI*, void*, void*, void>)&BrowserLost : &NativeLost;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static void NativeAdapter(RequestAdapterStatus status, AdapterHandle adapter, StringViewFFI message, void* pin, void* unused) => OnAdapter(status, adapter, message, pin);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static void NativeDevice(RequestDeviceStatus status, DeviceHandle device, StringViewFFI message, void* pin, void* unused) => OnDevice(status, device, message, pin);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static void NativeMapped(MapAsyncStatus status, StringViewFFI message, void* pin, void* unused) => OnMapped(status, pin);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static void NativeError(DeviceHandle* device, ErrorType type, StringViewFFI message, void* pin, void* unused) => OnError(type, message, pin);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static void NativeLost(DeviceHandle* device, DeviceLostReason reason, StringViewFFI message, void* pin, void* unused) => OnLost(reason, message, pin);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static void BrowserAdapter(RequestAdapterStatus status, nuint adapter, StringViewFFI* message, void* pin, void* unused) => OnAdapter(status, new(adapter), *message, pin);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static void BrowserDevice(RequestDeviceStatus status, nuint device, StringViewFFI* message, void* pin, void* unused) => OnDevice(status, new(device), *message, pin);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static void BrowserMapped(MapAsyncStatus status, StringViewFFI* message, void* pin, void* unused) => OnMapped(status, pin);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static void BrowserError(DeviceHandle* device, ErrorType type, StringViewFFI* message, void* pin, void* unused) => OnError(type, *message, pin);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static void BrowserLost(DeviceHandle* device, DeviceLostReason reason, StringViewFFI* message, void* pin, void* unused) => OnLost(reason, *message, pin);

    private static void OnAdapter(RequestAdapterStatus status, AdapterHandle adapter, StringViewFFI message, void* pin)
    {
        var reply = Kept<AdapterHandle>(pin);
        if (status == RequestAdapterStatus.Success) reply.SetResult(adapter);
        else reply.SetException(new GraphicsUnavailableException($"No GPU or driver was found that can draw 3D. {GpuDevice.Read(message)}".TrimEnd()));
    }

    private static void OnDevice(RequestDeviceStatus status, DeviceHandle device, StringViewFFI message, void* pin)
    {
        var reply = Kept<DeviceHandle>(pin);
        if (status == RequestDeviceStatus.Success) reply.SetResult(device);
        else reply.SetException(new GraphicsUnavailableException($"The GPU could not be started. {GpuDevice.Read(message)}".TrimEnd()));
    }

    private static void OnMapped(MapAsyncStatus status, void* pin) => Kept<bool>(pin).SetResult(status == MapAsyncStatus.Success);

    private static void OnError(ErrorType type, StringViewFFI message, void* listener) => ((GpuEvents)GCHandle.FromIntPtr((nint)listener).Target!).Errors.Add($"{type}: {GpuDevice.Read(message)}");

    // Comes exactly once for every device, and nothing is reported after it.
    private static void OnLost(DeviceLostReason reason, StringViewFFI message, void* listener)
    {
        var handle = GCHandle.FromIntPtr((nint)listener);
        ((GpuEvents)handle.Target!).Lost = $"{reason}. {GpuDevice.Read(message)}";
        handle.Free();
    }

    private static TaskCompletionSource<T> Kept<T>(void* pin)
    {
        var handle = GCHandle.FromIntPtr((nint)pin);
        var source = (TaskCompletionSource<T>)handle.Target!;
        handle.Free();
        return source;
    }
}
