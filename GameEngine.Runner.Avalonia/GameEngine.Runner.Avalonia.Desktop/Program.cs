using Avalonia;
using GameEngine.Audio.Sdl;
using GameEngine.Core.Systems;
using System;

namespace GameEngine.Runner.Avalonia.Desktop
{
    internal sealed class Program
    {
        // Initialization code. Don't use any Avalonia, third-party APIs or any
        // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
        // yet and stuff might break.
        [STAThread]
        public static void Main(string[] args)
        {
            if (Array.IndexOf(args, "--ui-gallery") >= 0)
            {
                AppBuilder.Configure<UiGalleryApp>().UsePlatformDetect().LogToTrace().StartWithClassicDesktopLifetime(args);
                return;
            }
            // Core has no audio integration of its own; a desktop head supplies one. Without
            // this the engine still runs, reporting audio as unavailable.
            AudioBackends.Factory = SdlAudioBackend.Create;

            App.StartupScene = () => new Demo.SceneMenu();
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }

        // Avalonia configuration, don't remove; also used by visual designer.
        public static AppBuilder BuildAvaloniaApp()
            => AppBuilder.Configure<App>()
                // The processor comes last: a virtual machine or a remote desktop may have no graphics chip.
                .With(new Win32PlatformOptions
                {
                    RenderingMode = [Win32RenderingMode.Wgl, Win32RenderingMode.Vulkan, Win32RenderingMode.AngleEgl, Win32RenderingMode.Software]
                })
                .With(new X11PlatformOptions 
                { 
                    RenderingMode = [X11RenderingMode.Egl, X11RenderingMode.Vulkan, X11RenderingMode.Software]
                })
                .UsePlatformDetect()
                .LogToTrace();
    }
}
