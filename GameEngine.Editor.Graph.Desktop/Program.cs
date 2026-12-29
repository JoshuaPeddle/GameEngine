using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using GameEngine.Editor.Graph.Controls;
using GameEngine.Editor.Graph.Runtime;

namespace GameEngine.Editor.Graph.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--export")) return Exporter.RunAsync(args).GetAwaiter().GetResult();
        return AppBuilder.Configure<GraphApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
}

internal sealed class GraphApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var panel = new LogicPanel();
            var window = new Window { Title = "Scene logic", Width = 1500, Height = 900, Content = panel };
            desktop.MainWindow = window;
            window.Opened += async (_, _) =>
            {
                var args = desktop.Args ?? [];
                try
                {
                    string path = Option(args, "--project") ?? args.FirstOrDefault(a => a.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)) ?? Path.Combine("GameEngine.Demo", "GameEngine.Demo.csproj");
                    window.Title = "Reading " + Path.GetFileName(path);
                    var project = await Task.Run(() => LogicProject.OpenAsync(path));
                    window.Title = "Scene logic: " + Path.GetFileNameWithoutExtension(path);
                    await panel.OpenAsync(project, Option(args, "--scene"));
                }
                catch (Exception problem) when (problem is IOException or InvalidOperationException or ArgumentException)
                {
                    window.Title = "Could not open the project";
                    window.Content = new TextBlock { Text = problem.Message, Margin = new Thickness(24), TextWrapping = Avalonia.Media.TextWrapping.Wrap };
                }
            };
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static string? Option(string[] args, string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
}
