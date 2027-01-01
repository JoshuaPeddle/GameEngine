using Avalonia;
using GameEngine.Audio.Sdl;
using GameEngine.Core.Systems;
using GameEngine.Runner.Avalonia;
using System;

namespace CoinDash.Desktop;

internal sealed class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        AudioBackends.Factory = SdlAudioBackend.Create;
        App.WindowTitle = "Coin Dash";
        App.StartupScene = () => new MainScene();
        return BuildAvaloniaApp().StartGame(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
