using System.Runtime.InteropServices;
using WebGpuSharp;
using WebGpuSharp.FFI;
using WebGpuSharp.Marshalling;

namespace Graphics3DSpike;

// WebGPUSharp binds the standard API only. These are Dawn's native extensions for handing a
// texture to another Metal client, taken from src/dawn/dawn.json.
internal static unsafe partial class DawnNative
{
    public const int FeatureSharedTextureMemoryIOSurface = 0x00050000 + 36;
    public const int FeatureSharedFenceMTLSharedEvent = 0x00050000 + 42;
    private const uint IOSurfaceDescriptorType = 0x00050000 + 35;
    private const uint SharedEventDescriptorType = 0x00050000 + 50;
    private const uint SharedEventExportType = 0x00050000 + 51;

    [StructLayout(LayoutKind.Sequential)] public struct Chain { public Chain* Next; public uint Type; }
    [StructLayout(LayoutKind.Sequential)] public struct Label { public byte* Data; public nuint Length; }
    [StructLayout(LayoutKind.Sequential)] public struct Descriptor { public Chain* Next; public Label Label; }
    [StructLayout(LayoutKind.Sequential)] public struct IOSurfaceDescriptor { public Chain Chain; public nint Surface; public uint AllowStorage; }
    [StructLayout(LayoutKind.Sequential)] public struct SharedEventInfo { public Chain Chain; public nint Event; }
    [StructLayout(LayoutKind.Sequential)] public struct ExportInfo { public Chain* Next; public uint Type; }
    [StructLayout(LayoutKind.Sequential)]
    public struct BeginAccess { public Chain* Next; public uint ConcurrentRead; public uint Initialized; public nuint FenceCount; public nint* Fences; public nuint ValueCount; public ulong* Values; }
    [StructLayout(LayoutKind.Sequential)]
    public struct EndAccess { public Chain* Next; public uint Initialized; public nuint FenceCount; public nint* Fences; public nuint ValueCount; public ulong* Values; }

    [LibraryImport("webgpu_dawn")] private static partial nint wgpuDeviceImportSharedTextureMemory(nuint device, Descriptor* descriptor);
    [LibraryImport("webgpu_dawn")] private static partial nint wgpuDeviceImportSharedFence(nuint device, Descriptor* descriptor);
    [LibraryImport("webgpu_dawn")] private static partial nuint wgpuSharedTextureMemoryCreateTexture(nint memory, void* descriptor);
    [LibraryImport("webgpu_dawn")] private static partial int wgpuSharedTextureMemoryBeginAccess(nint memory, nuint texture, BeginAccess* descriptor);
    [LibraryImport("webgpu_dawn")] private static partial int wgpuSharedTextureMemoryEndAccess(nint memory, nuint texture, EndAccess* state);
    [LibraryImport("webgpu_dawn")] private static partial void wgpuSharedTextureMemoryEndAccessStateFreeMembers(EndAccess state);
    [LibraryImport("webgpu_dawn")] private static partial void wgpuSharedFenceExportInfo(nint fence, ExportInfo* info);
    [LibraryImport("webgpu_dawn")] private static partial void wgpuSharedTextureMemoryRelease(nint memory);
    [LibraryImport("webgpu_dawn")] private static partial void wgpuSharedFenceRelease(nint fence);

    private const int Success = 1;
    private static nuint Handle(Device device) => (nuint)WebGPUMarshal.GetHandle(device);
    private static nuint Handle(Texture texture) => (nuint)WebGPUMarshal.GetHandle(texture);

    public static nint ImportSurface(Device device, nint surface)
    {
        var io = new IOSurfaceDescriptor { Chain = { Type = IOSurfaceDescriptorType }, Surface = surface };
        var descriptor = new Descriptor { Next = &io.Chain, Label = { Length = nuint.MaxValue } };
        return wgpuDeviceImportSharedTextureMemory(Handle(device), &descriptor);
    }

    public static nint ImportEvent(Device device, nint sharedEvent)
    {
        var info = new SharedEventInfo { Chain = { Type = SharedEventDescriptorType }, Event = sharedEvent };
        var descriptor = new Descriptor { Next = &info.Chain, Label = { Length = nuint.MaxValue } };
        return wgpuDeviceImportSharedFence(Handle(device), &descriptor);
    }

    public static Texture CreateTexture(nint memory) =>
        new TextureHandle(wgpuSharedTextureMemoryCreateTexture(memory, null)).ToSafeHandle() ?? throw new InvalidOperationException("Shared texture creation failed.");

    public static void Begin(nint memory, Texture texture, nint fence, ulong value, bool initialized)
    {
        var descriptor = new BeginAccess { Initialized = initialized ? 1u : 0u };
        if (fence != 0 && value > 0)
        {
            descriptor.FenceCount = descriptor.ValueCount = 1;
            descriptor.Fences = &fence;
            descriptor.Values = &value;
        }
        if (wgpuSharedTextureMemoryBeginAccess(memory, Handle(texture), &descriptor) != Success) throw new InvalidOperationException("BeginAccess failed.");
    }

    public static (nint Event, ulong Value) End(nint memory, Texture texture)
    {
        var state = new EndAccess();
        if (wgpuSharedTextureMemoryEndAccess(memory, Handle(texture), &state) != Success) throw new InvalidOperationException("EndAccess failed.");
        if (state.FenceCount != 1) throw new InvalidOperationException($"Expected one fence, got {state.FenceCount}.");
        var info = new SharedEventInfo { Chain = { Type = SharedEventExportType } };
        var export = new ExportInfo { Next = &info.Chain };
        wgpuSharedFenceExportInfo(state.Fences[0], &export);
        ulong value = state.Values[0];
        wgpuSharedTextureMemoryEndAccessStateFreeMembers(state);
        return (info.Event, value);
    }

    public static void ReleaseMemory(nint memory) => wgpuSharedTextureMemoryRelease(memory);
    public static void ReleaseFence(nint fence) => wgpuSharedFenceRelease(fence);
}

internal static unsafe partial class Apple
{
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string IOSurface = "/System/Library/Frameworks/IOSurface.framework/IOSurface";
    private const string Metal = "/System/Library/Frameworks/Metal.framework/Metal";
    private const string ObjC = "/usr/lib/libobjc.dylib";

    [LibraryImport(CoreFoundation)] private static partial nint CFDictionaryCreateMutable(nint allocator, nint capacity, nint keys, nint values);
    [LibraryImport(CoreFoundation)] private static partial void CFDictionarySetValue(nint dictionary, nint key, nint value);
    [LibraryImport(CoreFoundation)] private static partial nint CFNumberCreate(nint allocator, nint type, int* value);
    [LibraryImport(CoreFoundation)] public static partial void CFRelease(nint value);
    [LibraryImport(IOSurface)] private static partial nint IOSurfaceCreate(nint properties);
    [LibraryImport(Metal)] private static partial nint MTLCreateSystemDefaultDevice();
    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)] private static partial nint sel_registerName(string name);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial nint Send(nint target, nint selector);

    public static nint CreateSurface(int width, int height)
    {
        nint foundation = NativeLibrary.Load(CoreFoundation), io = NativeLibrary.Load(IOSurface);
        nint properties = CFDictionaryCreateMutable(0, 0, NativeLibrary.GetExport(foundation, "kCFTypeDictionaryKeyCallBacks"), NativeLibrary.GetExport(foundation, "kCFTypeDictionaryValueCallBacks"));
        void Set(string key, int value)
        {
            nint number = CFNumberCreate(0, 3, &value);
            CFDictionarySetValue(properties, *(nint*)NativeLibrary.GetExport(io, key), number);
            CFRelease(number);
        }
        Set("kIOSurfaceWidth", width);
        Set("kIOSurfaceHeight", height);
        Set("kIOSurfaceBytesPerElement", 4);
        Set("kIOSurfacePixelFormat", 0x42475241);
        nint surface = IOSurfaceCreate(properties);
        CFRelease(properties);
        return surface != 0 ? surface : throw new InvalidOperationException("IOSurfaceCreate failed.");
    }

    public static nint CreateSharedEvent()
    {
        nint device = MTLCreateSystemDefaultDevice();
        nint sharedEvent = Send(device, sel_registerName("newSharedEvent"));
        Send(device, sel_registerName("release"));
        return sharedEvent;
    }

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial void SendValue(nint target, nint selector, ulong value);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial byte SendWait(nint target, nint selector, ulong value, ulong milliseconds);
    [LibraryImport(IOSurface)] private static partial int IOSurfaceLock(nint surface, uint options, nint seed);
    [LibraryImport(IOSurface)] private static partial int IOSurfaceUnlock(nint surface, uint options, nint seed);
    [LibraryImport(IOSurface)] private static partial byte* IOSurfaceGetBaseAddress(nint surface);
    [LibraryImport(IOSurface)] private static partial nuint IOSurfaceGetBytesPerRow(nint surface);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)] private static partial nint objc_getClass(string name);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial nint SendObject(nint target, nint selector, nint value);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial void SendEvent(nint target, nint selector, nint sharedEvent, ulong value);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial nint SendDescriptor(nint target, nint selector, nuint format, nuint width, nuint height, byte mipmapped);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial nint SendTexture(nint target, nint selector, nint descriptor, nint surface, nuint plane);
    [LibraryImport(ObjC)] private static partial nint objc_autoreleasePoolPush();
    [LibraryImport(ObjC)] private static partial void objc_autoreleasePoolPop(nint pool);

    public static (nint Device, nint Queue) CreateDevice()
    {
        nint device = MTLCreateSystemDefaultDevice();
        return (device, Send(device, sel_registerName("newCommandQueue")));
    }

    public static nint ImportEvent(nint device, nint sharedEvent)
    {
        nint handle = Send(sharedEvent, sel_registerName("newSharedEventHandle"));
        nint imported = SendObject(device, sel_registerName("newSharedEventWithHandle:"), handle);
        Release(handle);
        return imported;
    }

    public static nint ImportSurface(nint device, nint surface, int width, int height)
    {
        nint pool = objc_autoreleasePoolPush();
        nint descriptor = SendDescriptor(objc_getClass("MTLTextureDescriptor"), sel_registerName("texture2DDescriptorWithPixelFormat:width:height:mipmapped:"), 80, (nuint)width, (nuint)height, 0);
        SendValue(descriptor, sel_registerName("setUsage:"), 1 | 4);
        nint texture = SendTexture(device, sel_registerName("newTextureWithDescriptor:iosurface:plane:"), descriptor, surface, 0);
        objc_autoreleasePoolPop(pool);
        return texture != 0 ? texture : throw new InvalidOperationException("Metal could not import the IOSurface.");
    }

    public static void SubmitEvent(nint queue, nint sharedEvent, ulong value, bool signal)
    {
        nint pool = objc_autoreleasePoolPush();
        nint buffer = Send(queue, sel_registerName("commandBuffer"));
        SendEvent(buffer, sel_registerName(signal ? "encodeSignalEvent:value:" : "encodeWaitForEvent:value:"), sharedEvent, value);
        Send(buffer, sel_registerName("commit"));
        objc_autoreleasePoolPop(pool);
    }

    public static void Signal(nint sharedEvent, ulong value) => SendValue(sharedEvent, sel_registerName("setSignaledValue:"), value);
    public static bool Wait(nint sharedEvent, ulong value, ulong milliseconds) => SendWait(sharedEvent, sel_registerName("waitUntilSignaledValue:timeoutMS:"), value, milliseconds) != 0;

    public static byte[] ReadSurface(nint surface, int width, int height)
    {
        IOSurfaceLock(surface, 1, 0);
        var pixels = new byte[width * height * 4];
        byte* rows = IOSurfaceGetBaseAddress(surface);
        int stride = (int)IOSurfaceGetBytesPerRow(surface);
        for (int y = 0; y < height; y++) new ReadOnlySpan<byte>(rows + y * stride, width * 4).CopyTo(pixels.AsSpan(y * width * 4));
        IOSurfaceUnlock(surface, 1, 0);
        return pixels;
    }

    // Exported event pointers are borrowed from Dawn, so anything that keeps one takes its own reference.
    public static void Retain(nint value) => Send(value, sel_registerName("retain"));
    public static void Release(nint value) => Send(value, sel_registerName("release"));
}
