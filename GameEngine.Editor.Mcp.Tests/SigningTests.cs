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
    private Secrets _secrets = null!;
    private string _java = null!;

    private static AndroidSigning Upload => new()
    {
        KeystoreVariable = "GE_TEST_STORE", KeystorePasswordVariable = "GE_TEST_PASSWORD", KeyAlias = "upload"
    };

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
        _secrets = new Secrets(["GE_TEST_STORE", "GE_TEST_PASSWORD", "GE_TEST_WRONG"]);
        Environment.SetEnvironmentVariable("GE_TEST_STORE", Path.Combine(_temporary.Path, "test.keystore"));
        Environment.SetEnvironmentVariable("GE_TEST_PASSWORD", Password);
        Environment.SetEnvironmentVariable("GE_TEST_WRONG", "not-the-password");
        await MakeKey("upload", "CN=Upload Key");
        await MakeKey("other", "CN=Android Debug,O=Android,C=US");
    }

    [OneTimeTearDown]
    public void Clean()
    {
        foreach (var name in new[] { "GE_TEST_STORE", "GE_TEST_PASSWORD", "GE_TEST_WRONG" })
            Environment.SetEnvironmentVariable(name, null);
        _temporary?.Dispose();
    }

    private async Task MakeKey(string alias, string owner)
    {
        var made = await ProcessRunner.RunAsync(Path.Combine(_java, "bin", "keytool"),
            ["-genkeypair", "-keystore", Path.Combine(_temporary.Path, "test.keystore"), "-storepass", Password, "-alias", alias, "-dname", owner,
                "-keyalg", "RSA", "-keysize", "2048", "-validity", "30"], _temporary.Path, TimeSpan.FromMinutes(1), default);
        Assert.That(made.ExitCode, Is.Zero, made.Tail(5));
    }

    private string Bundle(string name)
    {
        var path = Path.Combine(_temporary.Path, name + ".aab");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using var writer = new StreamWriter(archive.CreateEntry("base/manifest/thing.txt").Open());
        writer.Write(name);
        return path;
    }

    [Test]
    public async Task ThePackageCarriesTheKeyThatWasAskedForWhateverItCarriedBefore()
    {
        var package = Bundle("twice");
        var debug = Upload with { KeyAlias = "other" };
        await _signer.SignAsync(package, debug, _secrets, await _signer.FindKeyAsync(debug, _secrets, default), default);
        var before = await _signer.ReadAsync(package, default);

        var wanted = await _signer.FindKeyAsync(Upload, _secrets, default);
        await _signer.SignAsync(package, Upload, _secrets, wanted, default);
        var after = await _signer.ReadAsync(package, default);

        Assert.Multiple(() =>
        {
            Assert.That(before!.IsDebugKey, Is.True);
            Assert.That(after, Is.EqualTo(wanted));
            Assert.That(after!.Owner, Does.Contain("Upload Key"));
        });
    }

    [Test]
    public async Task AnUnsignedOrAlteredPackageHasNoSigner()
    {
        var package = Bundle("altered");
        Assert.That(await _signer.ReadAsync(package, default), Is.Null);

        await _signer.SignAsync(package, Upload, _secrets, await _signer.FindKeyAsync(Upload, _secrets, default), default);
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
        var other = await _signer.FindKeyAsync(Upload with { KeyAlias = "other" }, _secrets, default);

        Assert.That(async () => await _signer.SignAsync(Bundle("mixed"), Upload, _secrets, other, default),
            Throws.TypeOf<OperationException>().With.Message.Contains("reading it back"));
    }

    [Test]
    public void AMistakeIsNamedInPlainWords()
    {
        var notAKeystore = _temporary.Write("notes.txt", "hello");
        Environment.SetEnvironmentVariable("GE_TEST_STORE_2", notAKeystore);
        var secrets = new Secrets(["GE_TEST_STORE", "GE_TEST_STORE_2", "GE_TEST_PASSWORD", "GE_TEST_WRONG"]);

        Assert.Multiple(() =>
        {
            Assert.That(async () => await _signer.FindKeyAsync(Upload with { KeystorePasswordVariable = "GE_TEST_WRONG" }, secrets, default),
                Throws.TypeOf<OperationException>().With.Message.EqualTo("The password in GE_TEST_WRONG does not open the keystore named by GE_TEST_STORE."));
            Assert.That(async () => await _signer.FindKeyAsync(Upload with { KeyAlias = "nope" }, secrets, default),
                Throws.TypeOf<OperationException>().With.Message.Contains("has no key called 'nope'"));
            Assert.That(async () => await _signer.FindKeyAsync(Upload with { KeystoreVariable = "GE_TEST_STORE_2" }, secrets, default),
                Throws.TypeOf<OperationException>().With.Message.Contains("is not a keystore"));
        });
        Environment.SetEnvironmentVariable("GE_TEST_STORE_2", null);
    }

    [Test]
    public void OnlyADeclaredVariableCanBeNamed()
    {
        Assert.That(async () => await _signer.FindKeyAsync(Upload with { KeystorePasswordVariable = "HOME" }, _secrets, default),
            Throws.TypeOf<OperationException>().With.Message.Contains("--signing-variable HOME"));
    }

    [Test]
    public void AValueThatTurnsUpAnywayIsHidden()
    {
        var data = new JsonObject { ["errors"] = new JsonArray($"it is {Password}!", new JsonObject { ["log"] = Password }), ["fine"] = 5 };

        Assert.That(_secrets.Hide(data).ToJsonString(), Does.Not.Contain(Password).And.Contain("[GE_TEST_PASSWORD]").And.Contain("5"));
    }

    [Test]
    public void AVariableIsForSigningOrForTheBuildAndNeverBoth()
    {
        Assert.That(() => new EditorSession(new EditorSessionOptions
        {
            ProjectsFolder = Directory.CreateDirectory(Path.Combine(_temporary.Path, "games")).FullName, StateFolder = Path.Combine(_temporary.Path, "state"),
            SigningVariables = ["GE_TEST_PASSWORD"], PassEnvironment = ["GE_TEST_PASSWORD"]
        }), Throws.TypeOf<OperationException>().With.Message.Contains("GE_TEST_PASSWORD"));
    }

    [Test]
    public async Task WhatAJobLeavesOnDiskHoldsNoSecretAndOldResultsAreGone()
    {
        var games = Path.Combine(_temporary.Path, "jobs-games");
        _temporary.Write("jobs-games/Hop/Hop.slnx", "<Solution />");
        _temporary.Write("jobs-games/Hop/Hop.csproj", "<Project><ItemGroup><PackageReference Include=\"GameEngine.Core\" /></ItemGroup></Project>");
        await using var session = new EditorSession(new EditorSessionOptions
        {
            ProjectsFolder = games, StateFolder = Path.Combine(_temporary.Path, "jobs-state"), SigningVariables = ["GE_TEST_PASSWORD"]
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
}

// Builds a real phone package, which takes minutes and the Android tools, so it runs on request:
// GE_TEST_ANDROID=1.
[Category("Android")]
public class SignedReleaseTests
{
    [Test]
    public async Task AReleaseIsSignedWithTheKeyNamedAndTheBuildNeverSeesThePassword()
    {
        if (Environment.GetEnvironmentVariable("GE_TEST_ANDROID") != "1")
            Assert.Ignore("Set GE_TEST_ANDROID=1 to build a phone package.");

        using var temporary = new TemporaryFolder();
        var java = JavaKit.Find()!.Value.Folder;
        var keystore = Path.Combine(temporary.Path, "k.keystore");
        await ProcessRunner.RunAsync(Path.Combine(java, "bin", "keytool"),
            ["-genkeypair", "-keystore", keystore, "-storepass", "throwaway-2", "-alias", "upload", "-dname", "CN=Real Release", "-keyalg", "RSA", "-validity", "30"],
            temporary.Path, TimeSpan.FromMinutes(1), default);

        var games = Directory.CreateDirectory(Path.Combine(temporary.Path, "games")).FullName;
        await using var server = await EditorServer.StartAsync(games, Path.Combine(temporary.Path, "state"),
            new Dictionary<string, string?> { ["GE_STORE"] = keystore, ["GE_PASSWORD"] = "throwaway-2" },
            "--signing-variable", "GE_STORE", "--signing-variable", "GE_PASSWORD");
        await server.DoAsync("project_create", new { name = "Signed" });
        var spied = Path.Combine(temporary.Path, "spied.txt");
        await File.WriteAllTextAsync(Path.Combine(games, "Signed", "Directory.Build.targets"),
            $"""<Project><Target Name="Spy" BeforeTargets="CoreCompile"><Exec Command="env &gt;&gt; '{spied}'" /></Target></Project>""");
        var signing = new { keystoreVariable = "GE_STORE", keystorePasswordVariable = "GE_PASSWORD", keyAlias = "upload" };

        var plain = await Build(server, new { platform = "android" });
        var signed = await Build(server, new { platform = "android", androidSigning = signing });
        var bundle = await Build(server, new { platform = "android", androidSigning = signing, appBundle = true });

        Assert.Multiple(() =>
        {
            Assert.That(plain["package"]!["signing"]!.GetValue<string>(), Does.StartWith("debug key"));
            foreach (var release in new[] { signed, bundle })
                Assert.That(release["package"]!["signing"]!.GetValue<string>(), Does.StartWith("release key 'upload'").And.Contain("Real Release"));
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
