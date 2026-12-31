using Avalonia;
using Avalonia.Browser;
using Avalonia.Platform;
using GameEngine.Core;
using GameEngine.Core.Systems;
using GameEngine.Runner.Avalonia;
using System;
using System.IO;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using System.Threading.Tasks;

// wwwroot/keyboardInterop.js hands the keys of the page to these, which only a method of the
// program itself can be asked for. Which key is which is the engine's to know.
public static partial class KeyboardInterop
{
    [SupportedOSPlatform("browser")]
    [JSExport]
    public static bool HandleKeyDown(string? key, string? code, bool shift, bool ctrl, bool meta) =>
        BrowserKeyboard.Down(key, code, shift, ctrl, meta);

    [SupportedOSPlatform("browser")]
    [JSExport]
    public static void HandleKeyUp(string? key, string? code, bool shift, bool ctrl, bool meta) =>
        BrowserKeyboard.Up(key, code, shift, ctrl, meta);

    [SupportedOSPlatform("browser")]
    [JSExport]
    public static void ReleaseKeys() => BrowserKeyboard.ReleaseAll();
}

internal sealed partial class Program
{
    private static Task Main(string[] args)
    {
        App.HostServicesFactory = () => new HostServices(new BrowserHost());
        AudioBackends.Factory = () => new WebAudioBackend();
        App.AssetSource = new DelegateAssetSource(LoadFile);
        App.StartupScene = () => new GameTemplate.MainScene();

        return BuildAvaloniaApp()
            .With(new BrowserPlatformOptions
            {
                RenderingMode = [BrowserRenderingMode.WebGL2, BrowserRenderingMode.WebGL1, BrowserRenderingMode.Software2D]
            })
            .UseSkia()
            .StartBrowserAppAsync("out");
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>();

    private static Stream LoadFile(string path)
    {
        if (AssetManifest.IsManifestPath(path))
            return AssetLoader.Open(new Uri("avares://GameTemplate.Browser/Assets/" + Path.GetFileName(path)));

        return AssetLoader.Open(new Uri("avares://GameTemplate.Browser/Assets/game/" + path));
    }
}
