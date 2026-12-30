using System.IO.Compression;
using System.Text.RegularExpressions;
using GameEngine.Editor.Operations.Building;
using GameEngine.Editor.Operations.Workspace;

namespace GameEngine.Editor.Operations.Packaging;

/// <summary>Who a finished package says it is from, read back from the package itself.</summary>
public sealed record SignedBy(string Sha256, string Owner)
{
    public bool IsDebugKey => Owner.Contains("CN=Android Debug", StringComparison.OrdinalIgnoreCase);
}

// Signs a finished Android package. The project's build knows nothing of this: its targets run
// whatever they like, so a password it could see is a password it could give away. Here the
// passwords go only to Java's and Android's own tools, by the name of their variable.
public sealed partial class PackageSigner(string java, string? androidSdk, string workFolder)
{
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Finds the certificate that signing will use. Wrong passwords and aliases show up here, in
    /// a second, and not after minutes of building.
    /// </summary>
    public async Task<SignedBy> FindKeyAsync(AndroidSigning signing, Secrets secrets, CancellationToken cancellation)
    {
        var (keystore, environment) = Resolve(signing, secrets);
        var listed = await RunAsync(Tool("keytool"),
            ["-J-Duser.language=en", "-list", "-v", "-keystore", keystore, "-alias", signing.KeyAlias, "-storepass:env", signing.KeystorePasswordVariable],
            environment, cancellation);
        if (listed.ExitCode != 0)
            throw new OperationException(Explain(string.Join('\n', listed.Output), signing));

        return Certificate(string.Join('\n', listed.Output))
            ?? throw new OperationException($"The key '{signing.KeyAlias}' has no certificate, so it cannot sign.");
    }

    /// <summary>Replaces whatever signature a package has, and checks that the result carries the wanted one.</summary>
    public async Task SignAsync(string package, AndroidSigning signing, Secrets secrets, SignedBy wanted, CancellationToken cancellation)
    {
        var (keystore, environment) = Resolve(signing, secrets);
        var keyPassword = signing.KeyPasswordVariable ?? signing.KeystorePasswordVariable;

        ProcessOutcome signed;
        if (IsBundle(package))
        {
            RemoveSignatures(package);
            signed = await RunAsync(Tool("jarsigner"),
                ["-J-Duser.language=en", "-sigalg", "SHA256withRSA", "-digestalg", "SHA-256", "-keystore", keystore, "-storepass:env", signing.KeystorePasswordVariable,
                    "-keypass:env", keyPassword, package, signing.KeyAlias], environment, cancellation);
        }
        else
        {
            signed = await RunAsync(Tool("java"),
                ["-jar", ApkSigner(), "sign", "--ks", keystore, "--ks-key-alias", signing.KeyAlias, "--ks-pass", "env:" + signing.KeystorePasswordVariable,
                    "--key-pass", "env:" + keyPassword, package], environment, cancellation);
        }

        if (signed.ExitCode != 0)
            throw new OperationException(Explain(string.Join('\n', signed.Output), signing));

        var actual = await ReadAsync(package, cancellation);
        if (actual?.Sha256 != wanted.Sha256)
            throw new OperationException(
                $"The package was signed, but reading it back shows {(actual == null ? "no valid signature" : $"the key of '{actual.Owner}'")} and not '{signing.KeyAlias}'. It was not kept.");
    }

    /// <summary>The one valid signer of a package, or null when it is unsigned or its signature does not hold.</summary>
    public async Task<SignedBy?> ReadAsync(string package, CancellationToken cancellation)
    {
        if (!IsBundle(package))
        {
            var shown = await RunAsync(Tool("java"), ["-jar", ApkSigner(), "verify", "--print-certs", package], null, cancellation);
            var apk = string.Join('\n', shown.Output);
            var digests = ApkDigest().Matches(apk).Select(match => match.Groups[1].Value.ToUpperInvariant()).Distinct().ToArray();
            return shown.ExitCode == 0 && digests.Length == 1 ? new SignedBy(digests[0], ApkOwner().Match(apk).Groups[1].Value.Trim()) : null;
        }

        var verified = await RunAsync(Tool("jarsigner"), ["-J-Duser.language=en", "-verify", package], null, cancellation);
        if (verified.ExitCode != 0 || !verified.Output.Any(line => line.StartsWith("jar verified", StringComparison.Ordinal)))
            return null;

        var printed = string.Join('\n', (await RunAsync(Tool("keytool"), ["-J-Duser.language=en", "-printcert", "-jarfile", package], null, cancellation)).Output);
        return printed.Contains("Signer #2", StringComparison.Ordinal) ? null : Certificate(printed);
    }

    private static bool IsBundle(string package) => package.EndsWith(".aab", StringComparison.OrdinalIgnoreCase);

    private static (string Keystore, Dictionary<string, string> Environment) Resolve(AndroidSigning signing, Secrets secrets)
    {
        var keystore = secrets.Value(signing.KeystoreVariable);
        if (!File.Exists(keystore))
            throw new OperationException($"The file named by {signing.KeystoreVariable} does not exist.");

        var password = signing.KeyPasswordVariable ?? signing.KeystorePasswordVariable;
        return (keystore, new Dictionary<string, string>
        {
            [signing.KeystorePasswordVariable] = secrets.Value(signing.KeystorePasswordVariable), [password] = secrets.Value(password)
        });
    }

    private static string Explain(string output, AndroidSigning signing)
    {
        var keyPassword = signing.KeyPasswordVariable ?? signing.KeystorePasswordVariable;
        return output switch
        {
            _ when output.Contains("password was incorrect", StringComparison.OrdinalIgnoreCase) || output.Contains("tampered with", StringComparison.OrdinalIgnoreCase)
                => $"The password in {signing.KeystorePasswordVariable} does not open the keystore named by {signing.KeystoreVariable}.",
            _ when output.Contains("does not exist", StringComparison.OrdinalIgnoreCase) || output.Contains("does not contain a key", StringComparison.OrdinalIgnoreCase)
                || output.Contains("key associated with", StringComparison.OrdinalIgnoreCase) || output.Contains("Certificate chain not found", StringComparison.OrdinalIgnoreCase)
                => $"The keystore named by {signing.KeystoreVariable} has no key called '{signing.KeyAlias}'. Its owner can list them with keytool -list.",
            _ when output.Contains("Unrecognized keystore", StringComparison.OrdinalIgnoreCase) || output.Contains("Invalid keystore", StringComparison.OrdinalIgnoreCase)
                || output.Contains("toDerInputStream", StringComparison.Ordinal) || output.Contains("DerInputStream", StringComparison.Ordinal)
                => $"The file named by {signing.KeystoreVariable} is not a keystore.",
            _ when output.Contains("cannot recover key", StringComparison.OrdinalIgnoreCase) || output.Contains("wrong password", StringComparison.OrdinalIgnoreCase)
                || output.Contains("Failed to obtain key", StringComparison.OrdinalIgnoreCase)
                => $"The password in {keyPassword} opens the keystore but not the key '{signing.KeyAlias}'.",
            _ => $"Signing failed: {string.Join('\n', output.Split('\n').TakeLast(5))}"
        };
    }

    // A second signature beside the first is something Google Play refuses.
    private static void RemoveSignatures(string package)
    {
        using var archive = ZipFile.Open(package, ZipArchiveMode.Update);
        foreach (var entry in archive.Entries.Where(entry => SignatureFile().IsMatch(entry.FullName)).ToArray())
            entry.Delete();
    }

    private static SignedBy? Certificate(string text) =>
        ListedDigest().Match(text) is { Success: true } digest
            ? new SignedBy(digest.Groups[1].Value.Replace(":", string.Empty).ToUpperInvariant(), ListedOwner().Match(text).Groups[1].Value.Trim())
            : null;

    private string Tool(string name) => Path.Combine(java, "bin", OperatingSystem.IsWindows() ? name + ".exe" : name);

    private string ApkSigner()
    {
        var versions = androidSdk == null ? null : Path.Combine(androidSdk, "build-tools");
        return (Directory.Exists(versions) ? Directory.EnumerateDirectories(versions) : [])
            .OrderByDescending(folder => Version.TryParse(Path.GetFileName(folder), out var version) ? version : new Version())
            .Select(folder => Path.Combine(folder, "lib", "apksigner.jar")).FirstOrDefault(File.Exists)
            ?? throw new OperationException("The Android SDK has no build-tools with apksigner, which signs and checks packages. Install build-tools with sdkmanager.");
    }

    private Task<ProcessOutcome> RunAsync(string program, string[] arguments, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellation) =>
        ProcessRunner.RunAsync(program, arguments, workFolder, Patience, cancellation, null, environment);

    [GeneratedRegex(@"SHA256: ([0-9A-Fa-f:]{95})")]
    private static partial Regex ListedDigest();

    [GeneratedRegex(@"Owner: (.*)")]
    private static partial Regex ListedOwner();

    [GeneratedRegex(@"certificate SHA-256 digest: ([0-9a-fA-F]{64})")]
    private static partial Regex ApkDigest();

    [GeneratedRegex(@"certificate DN: (.*)")]
    private static partial Regex ApkOwner();

    [GeneratedRegex(@"^META-INF/([^/]+\.(SF|RSA|DSA|EC)|MANIFEST\.MF)$", RegexOptions.IgnoreCase)]
    private static partial Regex SignatureFile();
}
