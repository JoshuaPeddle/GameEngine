using Avalonia;
using GameEngine.Audio.Sdl;
using GameEngine.Core.Systems;
using GameEngine.Runner.Avalonia;
using System;

namespace GameTemplate.Desktop;

internal sealed class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        AudioBackends.Factory = SdlAudioBackend.Create;
        App.WindowTitle = "GameTemplate";
        App.ApplicationId = "com.example.GameTemplate";
        App.StartupScene = () => new MainScene();
        return BuildAvaloniaApp().StartGame(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
