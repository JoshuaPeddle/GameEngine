using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using GameEngine.Editor.Operations.Building;
using GameEngine.Editor.Operations.Workspace;

namespace GameEngine.Editor.Operations.Packaging;

/// <summary>Who a finished package says it is from, read back from the package itself.</summary>
public sealed record SignedBy(string Sha256, string Owner)
{
    public bool IsDebugKey => Owner.Contains("CN=Android Debug", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A key as its certificate describes it.</summary>
public sealed record KeyFacts(SignedBy Signs, DateTime Expires, string Algorithm)
{
    // It has to be valid until after 22 October 2033: https://developer.android.com/studio/publish/app-signing
    private static readonly DateTime FirstDayThatWillDo = new(2033, 10, 23, 0, 0, 0, DateTimeKind.Utc);

    public bool EndsTooEarlyForGooglePlay => Expires < FirstDayThatWillDo;
}

// Signs a finished Android package, as a step of its own after the project's build. Passwords go
// to Java's and Android's own tools through the environment of that one process.
public sealed partial class PackageSigner(string java, string? androidSdk, string workFolder)
{
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Looks up the certificate that signing will use. Wrong passwords, wrong aliases and keys
    /// that have run out show up here, in a second, and not after minutes of building.
    /// </summary>
    public async Task<KeyFacts> FindKeyAsync(SigningKey key, CancellationToken cancellation)
    {
        var exported = await RunAsync(Tool("keytool"),
            ["-J-Duser.language=en", "-exportcert", "-rfc", "-keystore", key.Keystore, "-alias", key.Alias, "-storepass:env", StoreVariable],
            Passwords(key), cancellation);
        var text = string.Join('\n', exported.Output);
        if (exported.ExitCode != 0)
            throw new OperationException(Explain(text, key));

        var start = text.IndexOf("-----BEGIN CERTIFICATE-----", StringComparison.Ordinal);
        if (start < 0)
            throw new OperationException($"The key '{key.Alias}' has no certificate, so it cannot sign.");

        using var certificate = X509Certificate2.CreateFromPem(text.AsSpan(start));
        var expires = certificate.NotAfter.ToUniversalTime();
        if (expires < DateTime.UtcNow)
            throw new OperationException($"The key '{key.Alias}' ran out on {expires:yyyy-MM-dd}. Google Play refuses what it signs. Google Play can reset an upload key; ask the user which key to use.");
        if (certificate.NotBefore.ToUniversalTime() > DateTime.UtcNow)
            throw new OperationException($"The key '{key.Alias}' is not valid before {certificate.NotBefore.ToUniversalTime():yyyy-MM-dd}.");

        return new KeyFacts(new SignedBy(Convert.ToHexString(SHA256.HashData(certificate.RawData)), certificate.Subject), expires, certificate.PublicKey.Oid.FriendlyName ?? certificate.PublicKey.Oid.Value ?? "unknown");
    }

    /// <summary>Replaces whatever signature a package has, and checks that the result carries the wanted one.</summary>
    public async Task SignAsync(string package, SigningKey key, KeyFacts wanted, CancellationToken cancellation)
    {
        ProcessOutcome signed;
        if (IsBundle(package))
        {
            // Google Play refuses a second signature beside the first.
            RemoveSignatures(package);
            signed = await RunAsync(Tool("jarsigner"),
                ["-J-Duser.language=en", "-sigalg", JarAlgorithm(wanted.Algorithm), "-digestalg", "SHA-256", "-keystore", key.Keystore,
                    "-storepass:env", StoreVariable, "-keypass:env", KeyVariable, package, key.Alias], Passwords(key), cancellation);
        }
        else
        {
            signed = await RunAsync(Tool("java"),
                ["-jar", ApkSigner(), "sign", "--ks", key.Keystore, "--ks-key-alias", key.Alias, "--ks-pass", "env:" + StoreVariable,
                    "--key-pass", "env:" + KeyVariable, package], Passwords(key), cancellation);
        }

        if (signed.ExitCode != 0)
            throw new OperationException(Explain(string.Join('\n', signed.Output), key));

        var actual = await ReadAsync(package, cancellation);
        if (actual?.Sha256 != wanted.Signs.Sha256)
            throw new OperationException(
                $"The package was signed, but reading it back shows {(actual == null ? "no valid signature" : $"the key of '{actual.Owner}'")} and not '{key.Alias}'. It was not kept.");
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

    private const string StoreVariable = "SIGNING_STORE_PASSWORD";
    private const string KeyVariable = "SIGNING_KEY_PASSWORD";

    private static Dictionary<string, string> Passwords(SigningKey key) => new() { [StoreVariable] = key.StorePassword, [KeyVariable] = key.KeyPassword };

    private static string JarAlgorithm(string key) => key switch
    {
        "RSA" => "SHA256withRSA",
        "ECC" or "EC" or "1.2.840.10045.2.1" => "SHA256withECDSA",
        "DSA" => "SHA256withDSA",
        _ => throw new OperationException($"An app bundle is signed with an RSA, EC or DSA key, but this one is {key}.")
    };

    private static string Explain(string output, SigningKey key)
    {
        bool Says(params string[] words) => words.Any(word => output.Contains(word, StringComparison.OrdinalIgnoreCase));
        return output switch
        {
            _ when Says("password was incorrect", "tampered with") => "The storePassword in the signing file does not open its keystore.",
            _ when Says("does not exist", "does not contain a key", "key associated with", "Certificate chain not found")
                => $"The keystore has no key called '{key.Alias}', the keyAlias in the signing file. Its owner can list them with keytool -list.",
            _ when Says("Unrecognized keystore", "Invalid keystore", "toDerInputStream", "DerInputStream") => "The storeFile in the signing file is not a keystore.",
            _ when Says("cannot recover key", "wrong password", "Failed to obtain key") => $"The keyPassword in the signing file does not open the key '{key.Alias}', although the storePassword opens the keystore.",
            _ => $"Signing failed: {string.Join('\n', output.Split('\n').TakeLast(5))}"
        };
    }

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
