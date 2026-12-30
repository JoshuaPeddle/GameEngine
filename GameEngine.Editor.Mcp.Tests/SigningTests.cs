using System.IO.Compression;
using System.Text.Json.Nodes;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Building;
using GameEngine.Editor.Operations.Packaging;
using GameEngine.Editor.Operations.Workspace;

namespace GameEngine.Editor.Mcp.Tests;

// With keys made here and thrown away, by the real tools that sign for Google Play.
public class SigningTests
{
    private const string Password = "throwaway-1";

    private TemporaryFolder _temporary = null!;
    private PackageSigner _signer = null!;
    private string _java = null!;

    private SigningKey Key(string alias, string password = Password) =>
        new(Path.Combine(_temporary.Path, "test.keystore"), password, alias, password);

    [OneTimeSetUp]
    public async Task MakeKeys()
    {
        if (JavaKit.Find() is not { } java)
        {
            Assert.Ignore("There is no JDK here.");
            return;
        }

        _java = java.Folder;
        _temporary = new TemporaryFolder();
        _signer = new PackageSigner(_java, Doctor.AndroidSdkFolder(), _temporary.Path);
        await MakeKey("upload", "CN=Upload Key");
        await MakeKey("other", "CN=Android Debug,O=Android,C=US");
        await MakeKey("curve", "CN=Curve Key", "-keyalg", "EC", "-groupname", "secp256r1");
        await MakeKey("old", "CN=Old Key", "-keyalg", "RSA", "-startdate", "-60d", "-validity", "35");
    }

    [OneTimeTearDown]
    public void Clean() => _temporary?.Dispose();

    private async Task MakeKey(string alias, string owner, params string[] kind)
    {
        string[] arguments = ["-genkeypair", "-keystore", Path.Combine(_temporary.Path, "test.keystore"), "-storepass", Password, "-alias", alias, "-dname", owner,
            .. kind.Length > 0 ? kind : ["-keyalg", "RSA", "-keysize", "2048"], .. kind.Contains("-validity") ? Array.Empty<string>() : ["-validity", "10000"]];
        var made = await ProcessRunner.RunAsync(Path.Combine(_java, "bin", "keytool"), arguments, _temporary.Path, TimeSpan.FromMinutes(1), default);
        Assert.That(made.ExitCode, Is.Zero, made.Tail(5));
    }

    private string SigningFile(string name, string content)
    {
        var file = _temporary.Write(name, content);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return file;
    }

    private string Bundle(string name)
    {
        var path = Path.Combine(_temporary.Path, name + ".aab");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using var writer = new StreamWriter(archive.CreateEntry("base/manifest/thing.txt").Open());
        writer.Write(name);
        return path;
    }

    [TestCase("upload", "Upload Key")]
    [TestCase("curve", "Curve Key")]
    public async Task ThePackageCarriesTheKeyThatWasAskedForWhateverItCarriedBefore(string alias, string owner)
    {
        var package = Bundle("twice-" + alias);
        await _signer.SignAsync(package, Key("other"), await _signer.FindKeyAsync(Key("other"), default), default);
        var before = await _signer.ReadAsync(package, default);

        var wanted = await _signer.FindKeyAsync(Key(alias), default);
        await _signer.SignAsync(package, Key(alias), wanted, default);
        var after = await _signer.ReadAsync(package, default);

        Assert.Multiple(() =>
        {
            Assert.That(before!.IsDebugKey, Is.True);
            Assert.That(after!.Sha256, Is.EqualTo(wanted.Signs.Sha256));
            Assert.That(after.Owner, Does.Contain(owner));
        });
    }

    [Test]
    public async Task AnUnsignedOrAlteredPackageHasNoSigner()
    {
        var package = Bundle("altered");
        Assert.That(await _signer.ReadAsync(package, default), Is.Null);

        await _signer.SignAsync(package, Key("upload"), await _signer.FindKeyAsync(Key("upload"), default), default);
        using (var archive = ZipFile.Open(package, ZipArchiveMode.Update))
        {
            archive.GetEntry("base/manifest/thing.txt")!.Delete();
            using var writer = new StreamWriter(archive.CreateEntry("base/manifest/thing.txt").Open());
            writer.Write("changed after signing");
        }

        Assert.That(await _signer.ReadAsync(package, default), Is.Null);
    }

    [Test]
    public async Task APackageSignedWithAnotherKeyThanWantedIsNotAccepted()
    {
        var other = await _signer.FindKeyAsync(Key("other"), default);

        Assert.That(async () => await _signer.SignAsync(Bundle("mixed"), Key("upload"), other, default),
            Throws.TypeOf<OperationException>().With.Message.Contains("reading it back"));
    }

    [Test]
    public async Task AKeyThatHasRunOutIsRefusedAndTheEndOfAGoodOneIsKnown()
    {
        var good = await _signer.FindKeyAsync(Key("upload"), default);

        Assert.That(good.Expires, Is.GreaterThan(new DateTime(2050, 1, 1)));
        Assert.That(async () => await _signer.FindKeyAsync(Key("old"), default), Throws.TypeOf<OperationException>().With.Message.Contains("'old' ran out on"));
    }

    [Test]
    public void AMistakeIsNamedInPlainWords()
    {
        var notAKeystore = _temporary.Write("notes.txt", "hello");

        Assert.Multiple(() =>
        {
            Assert.That(async () => await _signer.FindKeyAsync(Key("upload", "not-the-password"), default),
                Throws.TypeOf<OperationException>().With.Message.EqualTo("The storePassword in the signing file does not open its keystore."));
            Assert.That(async () => await _signer.FindKeyAsync(Key("nope"), default),
                Throws.TypeOf<OperationException>().With.Message.Contains("has no key called 'nope'"));
            Assert.That(async () => await _signer.FindKeyAsync(Key("upload") with { Keystore = notAKeystore }, default),
                Throws.TypeOf<OperationException>().With.Message.Contains("is not a keystore"));
        });
    }

    [Test]
    public void ASigningFileNamesAKeyAndSaysWhatItLacks()
    {
        var files = new SigningFiles(
        [
            SigningFile("upload.properties", $"# mine\nstoreFile = test.keystore\nstorePassword={Password}\nkeyAlias=upload\n"),
            SigningFile("half.properties", "storeFile=test.keystore\nkeyAlias=upload\n")
        ], null);

        Assert.Multiple(() =>
        {
            Assert.That(files.Open("upload"), Is.EqualTo(Key("upload")));
            Assert.That(files.Open("upload").ToString(), Does.Not.Contain(Password));
            Assert.That(() => files.Open("half"), Throws.TypeOf<OperationException>().With.Message.Contains("has no storePassword"));
            Assert.That(() => files.Open("HOME"), Throws.TypeOf<OperationException>().With.Message.Contains("There is: upload, half"));
            Assert.That(() => SigningFiles.None.Open("upload"), Throws.TypeOf<OperationException>().With.Message.Contains("--signing-file"));
        });
    }

    [Test]
    public void ASigningFileThatOthersCanReachIsNotUsed()
    {
        var projects = new ConfinedFolder(Directory.CreateDirectory(Path.Combine(_temporary.Path, "my-games")).FullName);
        var inside = SigningFile("my-games/upload.properties", "storePassword=x");
        Assert.That(() => new SigningFiles([inside], projects), Throws.TypeOf<OperationException>().With.Message.Contains("in the projects folder"));

        if (OperatingSystem.IsWindows())
            return;

        var open = _temporary.Write("open.properties", "storePassword=x");
        File.SetUnixFileMode(open, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        Assert.That(() => new SigningFiles([open], projects), Throws.TypeOf<OperationException>().With.Message.Contains("chmod 600"));
    }

    [Test]
    public void AValueThatTurnsUpAnywayIsHidden()
    {
        var files = new SigningFiles([SigningFile("hide.properties", $"storePassword={Password}")], null);
        var data = new JsonObject { ["errors"] = new JsonArray($"it is {Password}!", new JsonObject { ["log"] = Password }), ["fine"] = 5 };

        Assert.That(files.Hide(data).ToJsonString(), Does.Not.Contain(Password).And.Contain("[password]").And.Contain("5"));
    }

    [Test]
    public async Task WhatAJobLeavesOnDiskHoldsNoSecretAndOldResultsAreGone()
    {
        var games = Path.Combine(_temporary.Path, "jobs-games");
        MakeProject("jobs-games");
        await using var session = new EditorSession(new EditorSessionOptions
        {
            ProjectsFolder = games, StateFolder = Path.Combine(_temporary.Path, "jobs-state"), SigningFiles = [SigningFile("job.properties", $"storePassword={Password}")]
        });
        var state = new ProjectState(Path.Combine(_temporary.Path, "jobs-state"), ConfinedFolder.RealPath(Path.Combine(games, "Hop")));
        var old = Path.Combine(state.Folder, "jobs", "0123abcd.json");
        Directory.CreateDirectory(Path.GetDirectoryName(old)!);
        await File.WriteAllTextAsync(old, Password);

        var project = await session.OpenAsync("Hop");
        await session.Jobs.RunAsync("Leaking", project.State.Jobs, 10, (_, _) => Task.FromResult(OperationResult.Of($"It is {Password}.")), default);

        var kept = Directory.EnumerateFiles(project.State.Jobs).Select(File.ReadAllText).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(File.Exists(old), Is.False);
            Assert.That(kept, Has.Length.EqualTo(1));
            Assert.That(kept[0], Does.Not.Contain(Password));
        });
    }

    private void MakeProject(string games)
    {
        _temporary.Write($"{games}/Hop/Hop.slnx", "<Solution />");
        _temporary.Write($"{games}/Hop/Hop.csproj", "<Project><ItemGroup><PackageReference Include=\"GameEngine.Core\" /></ItemGroup></Project>");
    }

    // A release build that is killed cannot clear up. The next one to open the project does, and
    // leaves alone what the user had built there before.
    [Test]
    public async Task WhatAKilledReleaseBuildLeftIsRemovedAndTheUsersOwnBuildIsNot()
    {
        MakeProject("killed-games");
        var games = Path.Combine(_temporary.Path, "killed-games");
        var state = new ProjectState(Path.Combine(_temporary.Path, "killed-state"), ConfinedFolder.RealPath(Path.Combine(games, "Hop")));
        var left = Path.Combine(ConfinedFolder.RealPath(games), "Hop", "obj", "Release");
        var own = Path.Combine(ConfinedFolder.RealPath(games), "Hop", "bin", "Release");
        var elsewhere = Path.Combine(_temporary.Path, "precious");
        foreach (var folder in new[] { left, own, elsewhere })
            Directory.CreateDirectory(folder);
        await File.WriteAllLinesAsync(Path.Combine(state.Folder, "release-folders.txt"), [left, elsewhere]);

        await using var session = new EditorSession(new EditorSessionOptions { ProjectsFolder = games, StateFolder = Path.Combine(_temporary.Path, "killed-state") });
        await session.OpenAsync("Hop");

        Assert.That(() => Directory.Exists(left), Is.False.After(5000, 50));
        Assert.That((Directory.Exists(own), Directory.Exists(elsewhere)), Is.EqualTo((true, true)));
    }
}

// Builds a real phone package, which takes minutes and the Android tools, so it runs on request:
// GE_TEST_ANDROID=1.
[Category("Android")]
public class SignedReleaseTests
{
    [Test]
    public async Task AReleaseIsSignedWithTheKeyNamedAndNoEnvironmentHoldsThePasswordDuringTheBuild()
    {
        if (Environment.GetEnvironmentVariable("GE_TEST_ANDROID") != "1")
            Assert.Ignore("Set GE_TEST_ANDROID=1 to build a phone package.");

        using var temporary = new TemporaryFolder();
        var java = JavaKit.Find()!.Value.Folder;
        var keystore = Path.Combine(temporary.Path, "k.keystore");
        await ProcessRunner.RunAsync(Path.Combine(java, "bin", "keytool"),
            ["-genkeypair", "-keystore", keystore, "-storepass", "throwaway-2", "-alias", "upload", "-dname", "CN=Real Release", "-keyalg", "RSA", "-validity", "400"],
            temporary.Path, TimeSpan.FromMinutes(1), default);

        var signingFile = temporary.Write("upload.properties", "storeFile=k.keystore\nstorePassword=throwaway-2\nkeyAlias=upload\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(signingFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        var games = Directory.CreateDirectory(Path.Combine(temporary.Path, "games")).FullName;
        await using var server = await EditorServer.StartAsync(games, Path.Combine(temporary.Path, "state"),
            null, "--signing-file", signingFile);
        await server.DoAsync("project_create", new { name = "Signed" });
        var spied = Path.Combine(temporary.Path, "spied.txt");
        await File.WriteAllTextAsync(Path.Combine(games, "Signed", "Directory.Build.targets"),
            $"""<Project><Target Name="Spy" BeforeTargets="CoreCompile"><Exec Command="env &gt;&gt; '{spied}'; ps {(OperatingSystem.IsMacOS() ? "-axEww" : "axeww")} &gt;&gt; '{spied}'" /></Target></Project>""");
        const string signing = "upload";

        var plain = await Build(server, new { platform = "android" });
        var signed = await Build(server, new { platform = "android", androidSigning = signing });
        var bundle = await Build(server, new { platform = "android", androidSigning = signing, appBundle = true });

        Assert.Multiple(() =>
        {
            Assert.That(plain["package"]!["signing"]!.GetValue<string>(), Does.StartWith("debug key"));
            foreach (var release in new[] { signed, bundle })
                Assert.That(release["package"]!["signing"]!.GetValue<string>(), Does.StartWith("release key 'upload'").And.Contain("Real Release").And.Contain("GOOGLE PLAY REFUSES THIS KEY"));
            Assert.That(File.ReadAllText(spied), Does.Contain("PATH=").And.Not.Contain("throwaway-2"));
            Assert.That(Directory.Exists(Path.Combine(games, "Signed", "src", "Signed.Android", "obj", "Release")), Is.False);
        });
    }

    private static async Task<JsonObject> Build(EditorServer server, object arguments)
    {
        var answer = await server.DoAsync("release_build", arguments);
        while (answer["status"]?.GetValue<string>() == "running")
            answer = await server.DoAsync("job_wait", new { job = answer["job"]!.GetValue<string>(), waitSeconds = 300 });
        Assert.That(answer["succeeded"]?.GetValue<bool>(), Is.True, answer.ToJsonString());
        return answer;
    }
}
