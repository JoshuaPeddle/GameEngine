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
        await _server.DoAsync("undo", new { });

        Assert.Multiple(() =>
        {
            Assert.That((ios.Width, ios.GetPixel(5, 5).Alpha), Is.EqualTo((1024, (byte)255)), "the App Store refuses transparency");
            Assert.That(android.Width, Is.EqualTo(512));
            Assert.That(plist, Does.Contain("AppIcon.appiconset").And.Contain("<string>3.0</string>"), "both changes to one file survive");
            Assert.That(page, Does.Contain("rel=\"icon\""));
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
        var built = await _server.DoAsync("release_build", new { platform = "desktop" });
        Assert.That(built["succeeded"]!.GetValue<bool>(), Is.True, built.ToJsonString());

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
            });
            return;
        }

        var entries = new Dictionary<string, UnixFileMode>();
        await using var file = File.OpenRead(package);
        await using var plain = new GZipStream(file, CompressionMode.Decompress);
        await using var tar = new TarReader(plain);
        while (await tar.GetNextEntryAsync() is { } entry)
            entries[entry.Name] = entry.Mode;

        var program = entries.Single(entry => entry.Key.EndsWith("/Shipped.Desktop", StringComparison.Ordinal));
        Assert.Multiple(() =>
        {
            Assert.That(program.Value.HasFlag(UnixFileMode.UserExecute), Is.True);
            Assert.That(entries.Keys, Has.Some.EndsWith("levels/level1.json").And.Some.EndsWith("assets/images/player.png"));
            Assert.That(entries.Keys, Has.None.EndsWith(".pdb"));
        });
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

    [Test]
    public void SigningNamesASecretAndNeverCarriesIt()
    {
        using var keystore = new TemporaryFolder();
        Environment.SetEnvironmentVariable("TEST_KEYSTORE", keystore.Write("release.keystore", "key"));
        Environment.SetEnvironmentVariable("TEST_STORE_PASSWORD", "hunter2");
        try
        {
            var arguments = new List<string>();
            var signing = new AndroidSigning { KeystoreVariable = "TEST_KEYSTORE", KeystorePasswordVariable = "TEST_STORE_PASSWORD", KeyAlias = "upload" };

            var secrets = signing.Resolve(arguments);

            Assert.Multiple(() =>
            {
                Assert.That(string.Join(' ', arguments), Does.Not.Contain("hunter2").And.Contain("env:TEST_STORE_PASSWORD"));
                Assert.That(secrets["TEST_STORE_PASSWORD"], Is.EqualTo("hunter2"));
                Assert.That(() => (signing with { KeystoreVariable = "NOT_SET" }).Resolve([]),
                    Throws.TypeOf<OperationException>().With.Message.Contains("NOT_SET is not set"));
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable("TEST_KEYSTORE", null);
            Environment.SetEnvironmentVariable("TEST_STORE_PASSWORD", null);
        }
    }
}
