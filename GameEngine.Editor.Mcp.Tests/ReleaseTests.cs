using System.Formats.Tar;
using System.IO.Compression;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Packaging;
using SkiaSharp;

namespace GameEngine.Editor.Mcp.Tests;

[Category("EndToEnd")]
public class ReleaseTests
{
    private TemporaryFolder _temporary = null!;
    private EditorServer _server = null!;

    private string Game => Path.Combine(_temporary.Path, "games", "Shipped");

    [OneTimeSetUp]
    public async Task MakeAGame()
    {
        _temporary = new TemporaryFolder();
        Directory.CreateDirectory(Path.Combine(_temporary.Path, "games"));
        _server = await EditorServer.StartAsync(Path.Combine(_temporary.Path, "games"), Path.Combine(_temporary.Path, "state"));
        await _server.DoAsync("project_create", new { name = "Shipped", displayName = "Ship & Go" });
    }

    [OneTimeTearDown]
    public async Task Close()
    {
        if (_server != null)
            await _server.DisposeAsync();
        _temporary.Dispose();
    }

    private static string[] Problems(System.Text.Json.Nodes.JsonObject check, string kind) =>
        [.. check["findings"]!.AsArray().Where(finding => finding!["kind"]!.GetValue<string>() == kind)
            .Select(finding => finding!["problem"]!.GetValue<string>())];

    private void Paint(string path, int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(new SKColor(200, 40, 40, 128));
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(Game, path), data.ToArray());
    }

    [Test]
    public async Task WhatAStoreWouldRefuseIsFoundAndCanBeFixedHere()
    {
        var before = Problems(await _server.DoAsync("release_check", new { platforms = new[] { "android", "browser" } }), "blocker");
        Paint("art.png", 640, 640);
        await _server.DoAsync("project_configure", new { applicationId = "com.studio.shipped", version = "2.1", buildNumber = 5, icon = "art.png" });
        var after = Problems(await _server.DoAsync("release_check", new { platforms = new[] { "android", "browser" } }), "blocker");
        await _server.DoAsync("undo", new { });

        Assert.Multiple(() =>
        {
            Assert.That(before, Has.Some.Contains("placeholder").And.Some.Contains("template's icon"));
            Assert.That(after.Where(problem => !problem.StartsWith("This machine cannot")), Is.Empty);
            Assert.That(File.Exists(Path.Combine(Game, "store", "icon.png")), Is.False, "one undo takes all of it back");
        });
    }

    [Test]
    public async Task AnIconReachesEveryPlatformInTheFormItNeeds()
    {
        Paint("art.png", 640, 640);
        await _server.DoAsync("project_configure", new { icon = "art.png", version = "3.0" });

        using var ios = SKBitmap.Decode(Path.Combine(Game, "src", "Shipped.iOS", "Assets.xcassets", "AppIcon.appiconset", "AppIcon.png"));
        using var android = SKBitmap.Decode(Path.Combine(Game, "src", "Shipped.Android", "Icon.png"));
        var plist = File.ReadAllText(Path.Combine(Game, "src", "Shipped.iOS", "Info.plist"));
        var page = File.ReadAllText(Path.Combine(Game, "src", "Shipped.Browser", "wwwroot", "index.html"));
        var window = File.Exists(Path.Combine(Game, "src", "Shipped.Desktop", "icon.png"));
        var program = File.ReadAllText(Path.Combine(Game, "src", "Shipped.Desktop", "Program.cs"));
        await _server.DoAsync("undo", new { });

        Assert.Multiple(() =>
        {
            Assert.That((ios.Width, ios.GetPixel(5, 5).Alpha), Is.EqualTo((1024, (byte)255)), "the App Store refuses transparency");
            Assert.That(android.Width, Is.EqualTo(512));
            Assert.That(plist, Does.Contain("AppIcon.appiconset").And.Contain("<string>3.0</string>"), "both changes to one file survive");
            Assert.That(page, Does.Contain("rel=\"icon\""));
            Assert.That(window, Is.True);
            Assert.That(program, Does.Contain("App.WindowTitle = \"Ship & Go\";"));
        });
    }

    [Test]
    public async Task ASmallOrLopsidedIconIsRefused()
    {
        Paint("wide.png", 800, 600);

        Assert.That(await _server.FailAsync("project_configure", new { icon = "wide.png" }), Does.Contain("square and at least 512 pixels, but is 800x600"));
    }

    [Test]
    public async Task ADesktopPackageHasEverythingAndStaysRunnable()
    {
        // As it is in life: built for playing before, and with something of the user's own in the way.
        await _server.DoAsync("game_build", new { });
        var own = Path.Combine(Game, "src", "Shipped.Desktop", "obj", "Release", "notes.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(own)!);
        await File.WriteAllTextAsync(own, "mine");
        var before = Directory.EnumerateFiles(Path.Combine(Game, "src"), "*", SearchOption.AllDirectories).Order().ToArray();

        var built = await _server.DoAsync("release_build", new { platform = "desktop" });
        Assert.That(built["succeeded"]!.GetValue<bool>(), Is.True, built.ToJsonString());

        Assert.That(built["package"]!["licencesToLookUp"], Is.Null, "every package it ships has its terms");
        Assert.That(Directory.EnumerateDirectories(Path.Combine(_temporary.Path, "state"), "release-*", SearchOption.AllDirectories), Is.Empty);
        Assert.That(Directory.EnumerateFiles(Path.Combine(Game, "src"), "*", SearchOption.AllDirectories).Order(), Is.EqualTo(before), "nothing is added to the project or taken from it");

        var package = Path.Combine(Game, built["package"]!["path"]!.GetValue<string>());
        if (OperatingSystem.IsWindows())
        {
            using var zip = ZipFile.OpenRead(package);
            Assert.That(zip.Entries.Select(entry => entry.Name), Does.Contain("Shipped.Desktop.exe").And.Contain("level1.json"));
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            using var unpacked = new TemporaryFolder();
            Run("ditto", "-x", "-k", package, unpacked.Path);
            var app = Path.Combine(unpacked.Path, "Ship & Go.app");
            Assert.Multiple(() =>
            {
                Assert.That(Run("codesign", "--verify", "--deep", "--strict", app), Is.Zero, "the signature survives packing");
                Assert.That(File.Exists(Path.Combine(app, "Contents", "MacOS", "levels", "level1.json")), Is.True);
                CheckNotices(File.ReadAllText(Path.Combine(app, "Contents", "Resources", "THIRD-PARTY-NOTICES.txt")));
            });

            using var unzipped = new TemporaryFolder();
            Run("unzip", "-q", package, "-d", unzipped.Path);
            Assert.That(Run("codesign", "--verify", "--deep", "--strict", Path.Combine(unzipped.Path, "Ship & Go.app")), Is.Zero,
                "an unpacker that is not Apple's keeps the signature too");
            return;
        }

        var entries = new Dictionary<string, UnixFileMode>();
        await using var file = File.OpenRead(package);
        await using var plain = new GZipStream(file, CompressionMode.Decompress);
        await using var tar = new TarReader(plain);
        while (await tar.GetNextEntryAsync() is { } entry)
            entries[entry.Name] = entry.Mode;

        // An agent's machine often has no screen. The game should say that and not just crash.
        using var unpackedHere = new TemporaryFolder();
        Run("tar", "-xzf", package, "-C", unpackedHere.Path);
        var start = new System.Diagnostics.ProcessStartInfo(Directory.EnumerateFiles(unpackedHere.Path, "Shipped.Desktop", SearchOption.AllDirectories).Single())
        {
            RedirectStandardError = true
        };
        start.Environment.Remove("DISPLAY");
        using (var game = System.Diagnostics.Process.Start(start)!)
        {
            var said = await game.StandardError.ReadToEndAsync();
            await game.WaitForExitAsync();
            Assert.That(said, Does.Contain("needs a screen"));
            Assert.That(game.ExitCode, Is.EqualTo(3));
        }

        CheckNotices(await File.ReadAllTextAsync(Directory.EnumerateFiles(unpackedHere.Path, "THIRD-PARTY-NOTICES.txt", SearchOption.AllDirectories).Single()));
        var program = entries.Single(entry => entry.Key.EndsWith("/Shipped.Desktop", StringComparison.Ordinal));
        Assert.Multiple(() =>
        {
            Assert.That(program.Value.HasFlag(UnixFileMode.UserExecute), Is.True);
            Assert.That(entries.Keys, Has.Some.EndsWith("levels/level1.json").And.Some.EndsWith("assets/images/player.png"));
            Assert.That(entries.Keys, Has.None.EndsWith(".pdb"));
        });
    }

    // Whoever gets the game gets the terms of everything in it, in full.
    private static void CheckNotices(string notices)
    {
        foreach (var expected in new[] { "NVorbis 0.10.5", "Copyright (c) 2020 Andrew Ward", "NLayer 3.1.1", "Mark Heath, Andrew Ward & Contributors", "ppy.SDL2-CS", "Ethan Lee", "SkiaSharp", "Avalonia", "Microsoft.NETCore.App.Runtime" })
            Assert.That(notices, Does.Contain(expected));
        Assert.That(notices, Does.Contain("Permission is hereby granted, free of charge").And.Contain("must not be misrepresented"));
        Assert.That(notices, Does.Not.Contain("\nNUnit "), "tests do not ship");
    }

    private static int Run(string program, params string[] arguments)
    {
        using var process = System.Diagnostics.Process.Start(program, arguments);
        process.WaitForExit();
        return process.ExitCode;
    }

    [Test]
    [Platform(Exclude = "MacOsX", Reason = "A Mac may well be able to build it.")]
    public async Task ABuildThisMachineCannotDoSaysWhereItCanBeDone()
    {
        var refused = await _server.DoAsync("release_build", new { platform = "ios" });

        Assert.Multiple(() =>
        {
            Assert.That(refused["reason"]!.GetValue<string>(), Is.EqualTo("machine"));
            Assert.That(refused["missing"]!.AsArray(), Is.Not.Empty);
            Assert.That(refused["elsewhere"]!.GetValue<string>(), Does.Contain("publish.yml"));
        });
    }

    [Test]
    public async Task OptionsForAnotherPlatformAreRefused()
    {
        Assert.That(await _server.FailAsync("release_build", new { platform = "browser", runtime = "win-x64" }), Is.EqualTo("runtime is only for desktop."));
        Assert.That(await _server.FailAsync("release_build", new { platform = "desktop", runtime = "win-98" }), Does.Contain("Use one of osx-arm64"));
    }

    [TestCase("Engine!.RenderOptions.DrawFps = false;", false)]
    [TestCase("Engine!.RenderOptions.DrawFps = true;", true)]
    [TestCase("// DrawFps = false", true)]
    public async Task AnFpsCounterThatShipsIsNoticed(string line, bool warned)
    {
        var file = Path.Combine(Game, "src", "Shipped", "Extra.cs");
        await File.WriteAllTextAsync(file, line);
        var warnings = Problems(await _server.DoAsync("release_check", new { platforms = new[] { "browser" } }), "warning");
        File.Delete(file);

        Assert.That(warnings.Any(problem => problem.Contains("FPS")), Is.EqualTo(warned));
    }
}

public class GameNoticesTests
{
    private const string Record = """
        {
          "targets": { "net10.0": {
            "Known/1.0.0": { "type": "package", "runtime": { "lib/net10.0/Known.dll": {} } },
            "OnlyForBuilding/1.0.0": { "type": "package", "runtime": { "lib/net10.0/_._": {} } },
            "Mystery/2.0.0": { "type": "package", "runtime": { "lib/net10.0/Mystery.dll": {} } },
            "MyGame/1.0.0": { "type": "project" } } },
          "packageFolders": { "FOLDER": {} },
          "project": { "frameworks": { "net10.0": {} } }
        }
        """;

    [Test]
    public void WhatShipsIsListedWithItsTermsAndNetWhereNuGetDoesNotKnowOfIt()
    {
        using var temporary = new TemporaryFolder();
        temporary.Write("packages/known/1.0.0/known.nuspec", "<package><metadata><authors>A. Person</authors><license type=\"expression\">MIT</license></metadata></package>");
        temporary.Write("packages/mystery/2.0.0/mystery.nuspec", "<package><metadata><projectUrl>https://example.com/mystery</projectUrl></metadata></package>");
        var record = temporary.Write("project.assets.json", Record.Replace("FOLDER", Path.Combine(temporary.Path, "packages").Replace("\\", "/")));

        var notices = GameNotices.Collect(record, null);

        Assert.Multiple(() =>
        {
            Assert.That(notices.Text, Does.Contain("Known 1.0.0").And.Contain("Copyright (c) A. Person\n\nPermission is hereby granted"));
            Assert.That(notices.Text, Does.Contain("https://example.com/mystery"));
            Assert.That(notices.Text, Does.Not.Contain("OnlyForBuilding").And.Not.Contain("MyGame"));
            Assert.That(notices.Text, Does.Contain("\n.NET 10.").And.Contain(".NET Foundation"));
            Assert.That(notices.Unknown, Is.EqualTo(new[] { "Mystery" }), "someone has to look its terms up");
        });
    }
}
