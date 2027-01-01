using System.Runtime.Versioning;
using GameEngine.Graphics3D.Gpu;
using WebGpuSharp;
using WebGpuSharp.FFI;
using static WebGpuSharp.FFI.WebGPU_FFI;

namespace GameEngine.Graphics3D;

/// <param name="Pixels">Red, green, blue and alpha, one byte each, from the top left in rows.</param>
public sealed record Picture3D(int Width, int Height, byte[] Pixels, int Draws, long Triangles);

/// <summary>
/// Draws worlds into pictures, without a window. When the GPU is lost it starts it once more and draws again, because
/// everything it needs is still in ordinary memory.
/// </summary>
public sealed class Painter3D : IDisposable
{
    private GpuDevice _gpu;
    private WorldRenderer _renderer;

    private Painter3D(GpuDevice gpu, WorldRenderer renderer) => (_gpu, _renderer) = (gpu, renderer);

    /// <summary>What draws, for example the name of the graphics chip.</summary>
    public string Device => _gpu.Name;

    /// <exception cref="GraphicsUnavailableException">This machine cannot draw 3D.</exception>
    public static async Task<Painter3D> StartAsync()
    {
        var (gpu, renderer) = await MakeAsync();
        return new Painter3D(gpu, renderer);
    }

    public Task<Picture3D> DrawAsync(World3D world, int width, int height) => DrawAsync(world.Capture(), world.Camera, width, height);

    public async Task<Picture3D> DrawAsync(WorldPicture world, Camera3D camera, int width, int height)
    {
        Check(camera, width, height);
        try { return await OnceAsync(); }
        catch (DeviceLostException)
        {
            Dispose();
            (_gpu, _renderer) = await MakeAsync();
            return await OnceAsync();
        }

        async Task<Picture3D> OnceAsync()
        {
            var reading = Begin(world, camera, width, height);
            return Finished(await _gpu.ReadAsync(reading), width, height);
        }
    }

    /// <summary>The same, holding the thread until the picture is there. For tests and tools, not for a running game.</summary>
    [UnsupportedOSPlatform("browser")]
    public Picture3D DrawNow(WorldPicture world, Camera3D camera, int width, int height)
    {
        Check(camera, width, height);
        try { return Finished(_gpu.ReadNow(Begin(world, camera, width, height)), width, height); }
        catch (DeviceLostException)
        {
            Dispose();
            (_gpu, _renderer) = Task.Run(MakeAsync).GetAwaiter().GetResult();
            return Finished(_gpu.ReadNow(Begin(world, camera, width, height)), width, height);
        }
    }

    public void Dispose()
    {
        _renderer.Dispose();
        _gpu.Dispose();
    }

    internal void LoseDevice() => _gpu.ForceLoss();

    private static async Task<(GpuDevice, WorldRenderer)> MakeAsync()
    {
        var gpu = await GpuDevice.StartAsync();
        try { return (gpu, new WorldRenderer(gpu)); }
        catch { gpu.Dispose(); throw; }
    }

    private static void Check(in Camera3D camera, int width, int height)
    {
        camera.Check();
        if (width is < 1 or > 8192 || height is < 1 or > 8192) throw new ArgumentException($"A picture of {width}x{height} cannot be drawn. Each side must be from 1 to 8192.");
    }

    private Picture3D Finished(byte[] pixels, int width, int height) => new(width, height, pixels, _renderer.Draws, _renderer.Triangles);

    private unsafe GpuDevice.Reading Begin(WorldPicture world, in Camera3D camera, int width, int height)
    {
        using var target = _gpu.Texture(width, height, WorldRenderer.Color, TextureUsage.RenderAttachment | TextureUsage.CopySrc);
        using var view = GpuDevice.View(target);
        using var encoder = new Held<CommandEncoderHandle>(DeviceCreateCommandEncoder(_gpu.Device, null));
        _renderer.Draw(encoder, world, camera, view, width, height);
        _gpu.Submit(encoder);
        return _gpu.BeginRead(target, width, height);
    }
}
