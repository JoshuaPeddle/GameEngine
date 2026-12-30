using Avalonia;
using GameEngine.Audio.Sdl;
using GameEngine.Core.Systems;
using GameEngine.Runner.Avalonia;
using System;

namespace GameTemplate.Desktop;

internal sealed class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        AudioBackends.Factory = SdlAudioBackend.Create;
        App.StartupScene = () => new MainScene();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
