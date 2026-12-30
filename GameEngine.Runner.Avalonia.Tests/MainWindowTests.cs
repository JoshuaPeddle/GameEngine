using Avalonia.Headless.NUnit;
using GameEngine.Runner.Avalonia.Views;
using SkiaSharp;

namespace GameEngine.Runner.Avalonia.Tests;

public class MainWindowTests
{
    private static string IconFile => Path.Combine(AppContext.BaseDirectory, "icon.png");

    [TearDown]
    public void Restore()
    {
        App.WindowTitle = null;
        File.Delete(IconFile);
    }

    [AvaloniaTest]
    public void TheWindowIsTheGamesOwn()
    {
        var before = new MainWindow();
        App.WindowTitle = "Moth & Light";
        using (var bitmap = new SKBitmap(64, 64))
        using (var data = bitmap.Encode(SKEncodedImageFormat.Png, 100))
            File.WriteAllBytes(IconFile, data.ToArray());

        var window = new MainWindow();

        Assert.Multiple(() =>
        {
            Assert.That(window.Title, Is.EqualTo("Moth & Light"));
            Assert.That(window.Icon, Is.Not.Null.And.Not.SameAs(before.Icon));
            Assert.That(before.Title, Is.EqualTo("GameEngine.Runner.Avalonia"), "without a name nothing changes");
        });
    }
}
