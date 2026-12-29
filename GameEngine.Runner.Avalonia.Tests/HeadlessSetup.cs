using Avalonia;
using Avalonia.Headless;
using GameEngine.Runner.Avalonia.Tests;

[assembly: AvaloniaTestApplication(typeof(HeadlessAppBuilder))]

namespace GameEngine.Runner.Avalonia.Tests;

public static class HeadlessAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<HeadlessApp>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public class HeadlessApp : Application
{
}
