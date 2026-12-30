using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using GameEngine.Editor.Operations.Building;
using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Operations.Workspace;

namespace GameEngine.Editor.Operations.Packaging;

public sealed record ReleasePackage(string Path, long Bytes, string Sha256, string Signing, string HowToRun, string Licences, IReadOnlyList<string>? LicencesToLookUp = null);

public sealed record ReleaseOutcome(ReleasePackage? Package, IReadOnlyList<BuildDiagnostic> Diagnostics, double Seconds, string Log);

public sealed record ReleaseOrder(GamePlatform Platform, string? Runtime, bool AppBundle, string? AndroidKey, IosSigning? Ios);

public sealed class ReleaseBuilder(OpenProject project, SigningFiles signing)
{
    public static readonly string[] DesktopRuntimes = ["osx-arm64", "osx-x64", "win-x64", "win-arm64", "linux-x64", "linux-arm64"];

    private const string OutputFolder = "artifacts";


    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(40);
    private static readonly TimeSpan LockPatience = TimeSpan.FromMinutes(10);

    // Everything a release build makes on the way, some hundred megabytes, goes here and not into
    // the project's own bin and obj. It belongs to the session, which deletes it, or the next
    // session does if this one is killed. Nothing in the project has to be told apart from the
    // user's own files.
    private string _intermediate = string.Empty;

    private string PackageName => $"{project.Game.Name}-{new ProjectSettings(project).Read().Version ?? "1.0"}";

    public async Task<ReleaseOutcome> BuildAsync(ReleaseOrder order, JobBoard.Progress progress, CancellationToken cancellation)
    {
        using var held = await project.State.LockAsync("build", LockPatience, cancellation);
        var temporary = Path.Combine(project.SessionFolder, "release-" + Guid.NewGuid().ToString("n")[..6]);
        var work = Path.Combine(temporary, "out");
        _intermediate = Path.Combine(temporary, "build");
        Directory.CreateDirectory(temporary);
        try
        {
            return order.Platform switch
            {
                GamePlatform.Desktop => await DesktopAsync(order, work, progress, cancellation),
                GamePlatform.Browser => await BrowserAsync(work, progress, cancellation),
                GamePlatform.Android => await AndroidAsync(order, work, progress, cancellation),
                _ => await IosAsync(order, work, progress, cancellation)
            };
        }
        finally
        {
            Directory.Delete(temporary, recursive: true);
        }
    }

    private async Task<ReleaseOutcome> DesktopAsync(ReleaseOrder order, string work, JobBoard.Progress progress, CancellationToken cancellation)
    {
        var runtime = order.Runtime ?? ThisMachine();
        var head = project.Game.Heads[GamePlatform.Desktop];
        var mac = runtime.StartsWith("osx", StringComparison.Ordinal);
        var outcome = await RunAsync(["publish", head, "-c", "Release", "-r", runtime, "--self-contained", "true", "-p:DebugType=none",
            .. mac ? ["-p:PublishSingleFile=true"] : Array.Empty<string>(), "-o", work], progress, cancellation);
        if (outcome.ExitCode != 0)
            return Failed(outcome);

        progress.Latest = "Packing it.";
        foreach (var symbols in Directory.EnumerateFiles(work, "*.pdb"))
            File.Delete(symbols);

        WriteNotices(head, runtime, work);
        var name = $"{PackageName}-{runtime}";
        var program = Path.GetFileNameWithoutExtension(head);

        if (mac)
        {
            var bundle = await MacAppAsync(work, program, cancellation);
            var open = $"Unpack it in Finder and open {Path.GetFileName(bundle)}.";
            return OperatingSystem.IsMacOS()
                ? Done(outcome, await MacZipAsync(bundle, name + ".zip", cancellation),
                    "ad hoc: runs on this Mac; other Macs refuse it until it is signed and notarized with a Developer ID", open)
                : Done(outcome, await TarAsync(bundle, name + ".tar.gz", cancellation), "none: macOS will not open it until it is signed on a Mac", open);
        }

        return runtime.StartsWith("win", StringComparison.Ordinal)
            ? Done(outcome, Zip(work, name + ".zip", name), "none: Windows warns before the first start", $"Unpack it and run {program}.exe.")
            : Done(outcome, await TarAsync(work, name + ".tar.gz", cancellation, name), "not needed on Linux",
                $"Unpack it and run ./{program}.{(runtime == "linux-arm64" ? " For sound, players on ARM Linux need SDL2: sudo apt install libsdl2-2.0-0" : string.Empty)}");
    }

    private async Task<ReleaseOutcome> BrowserAsync(string work, JobBoard.Progress progress, CancellationToken cancellation)
    {
        var outcome = await RunAsync(["publish", project.Game.Heads[GamePlatform.Browser], "-c", "Release", "-o", work], progress, cancellation);
        if (outcome.ExitCode != 0)
            return Failed(outcome);

        progress.Latest = "Packing it.";
        WriteNotices(project.Game.Heads[GamePlatform.Browser], null, Path.Combine(work, "wwwroot"));
        return Done(outcome, Zip(Path.Combine(work, "wwwroot"), $"{PackageName}-browser.zip", null), "not needed for the web",
            "Unpack it on any web server, or upload the zip to itch.io as an HTML game. Opening index.html from disk does not work.");
    }

    private async Task<ReleaseOutcome> AndroidAsync(ReleaseOrder order, string work, JobBoard.Progress progress, CancellationToken cancellation)
    {
        var extension = order.AppBundle ? ".aab" : ".apk";
        var temporary = Path.GetDirectoryName(work)!;
        var signer = new PackageSigner(JavaKit.Find()!.Value.Folder, Doctor.AndroidSdkFolder(), temporary);

        progress.Latest = "Looking at the key.";
        var wanted = order.AndroidKey == null ? null : await signer.FindKeyAsync(signing.Open(order.AndroidKey), cancellation);

        var outcome = await RunAsync(
        [
            "publish", project.Game.Heads[GamePlatform.Android], "-c", "Release", $"-p:AndroidPackageFormat={extension[1..]}", "-p:AndroidKeyStore=false",
            $"-p:JavaSdkDirectory={JavaKit.Find()!.Value.Folder}", $"-p:AndroidSdkDirectory={Doctor.AndroidSdkFolder()}", "-o", work
        ], progress, cancellation);
        if (outcome.ExitCode != 0)
            return Failed(outcome);

        var built = Directory.EnumerateFiles(work, "*" + extension).OrderByDescending(file => file.EndsWith("-Signed" + extension, StringComparison.Ordinal)).FirstOrDefault()
            ?? throw new OperationException($"The build succeeded but made no {extension}: {outcome.Tail(5)}");

        WriteNotices(project.Game.Heads[GamePlatform.Android], null, null);
        var package = Path.Combine(temporary, "package" + extension);
        File.Move(built, package);
        progress.Latest = "Signing it.";
        var alias = string.Empty;
        if (wanted != null)
        {
            var key = signing.Open(order.AndroidKey!);
            alias = key.Alias;
            await signer.SignAsync(package, key, wanted, cancellation);
        }

        // What is said about the signature is what the finished file says, never what was asked for.
        var signature = await signer.ReadAsync(package, cancellation) switch
        {
            null => "unsigned: phones and Google Play refuse it",
            { IsDebugKey: true } => "debug key: installs on a phone for testing; Google Play refuses it",
            { } by when by.Sha256 == wanted?.Signs.Sha256 => $"release key '{alias}' of {wanted.Signs.Owner}, valid until {wanted.Expires:yyyy-MM-dd}, certificate SHA-256 {by.Sha256}"
                + (!wanted.EndsTooEarlyForGooglePlay ? string.Empty : ". GOOGLE PLAY REFUSES THIS KEY: it has to be valid until after 22 October 2033"),
            { } by => $"the key of {by.Owner}, which was not asked for here; certificate SHA-256 {by.Sha256}"
        };

        return Done(outcome, Copy(package, $"{PackageName}-android{extension}"), signature,
            order.AppBundle ? "It is for uploading to Google Play, once signed with your own key. A phone cannot install an .aab directly." : "Install it with 'adb install', or open it on the phone.");
    }

    private async Task<ReleaseOutcome> IosAsync(ReleaseOrder order, string work, JobBoard.Progress progress, CancellationToken cancellation)
    {
        var head = project.Game.Heads[GamePlatform.Ios];
        if (order.Ios is { } signing)
        {
            var device = await RunAsync(
                ["publish", head, "-c", "Release", "-r", "ios-arm64", "-p:ArchiveOnBuild=true", $"-p:CodesignKey={signing.Certificate}",
                    $"-p:CodesignProvision={signing.Profile}", $"-p:IpaPackageDir={work}", "-o", work], progress, cancellation);
            if (device.ExitCode != 0)
                return Failed(device);

            var archive = Directory.EnumerateFiles(work, "*.ipa").FirstOrDefault()
                ?? throw new OperationException($"The build succeeded but made no .ipa: {device.Tail(5)}");
            var signer = await AppleSignerAsync(archive, Path.GetDirectoryName(work)!, cancellation);
            if (signer?.Contains(signing.Certificate, StringComparison.OrdinalIgnoreCase) != true)
                throw new OperationException($"The app was meant to be signed by '{signing.Certificate}', but reading it back shows {(signer == null ? "no valid signature" : $"'{signer}'")}. It was not kept.");
            WriteNotices(head, null, null);
            return Done(device, Copy(archive, $"{PackageName}-ios.ipa"), $"certificate '{signer}'", "Upload it with Transporter, or install it with Xcode.");
        }

        var outcome = await RunAsync(
            ["build", head, "-c", "Release", "-r", $"iossimulator-{(RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64")}", "-o", work],
            progress, cancellation);
        if (outcome.ExitCode != 0)
            return Failed(outcome);

        var app = Directory.EnumerateDirectories(work, "*.app").FirstOrDefault()
            ?? throw new OperationException($"The build succeeded but made no .app: {outcome.Tail(5)}");
        WriteNotices(head, null, null);
        return Done(outcome, await TarAsync(app, $"{PackageName}-ios-simulator.tar.gz", cancellation),
            "none: runs only in the iOS Simulator", "Unpack it and run 'xcrun simctl install booted' with the .app.");
    }

    // Who the app inside an .ipa is signed by, when that signature holds.
    private static async Task<string?> AppleSignerAsync(string archive, string temporary, CancellationToken cancellation)
    {
        var unpacked = Path.Combine(temporary, "check");
        await ProcessRunner.RunAsync("ditto", ["-x", "-k", archive, unpacked], temporary, TimeSpan.FromMinutes(5), cancellation);
        var payload = Path.Combine(unpacked, "Payload");
        if (!Directory.Exists(payload) || Directory.EnumerateDirectories(payload, "*.app").FirstOrDefault() is not { } app)
            return null;

        var verified = await ProcessRunner.RunAsync("codesign", ["--verify", "--deep", "--strict", app], temporary, TimeSpan.FromMinutes(5), cancellation);
        var shown = await ProcessRunner.RunAsync("codesign", ["-dvv", app], temporary, TimeSpan.FromMinutes(1), cancellation);
        return verified.ExitCode == 0 ? shown.Output.FirstOrDefault(line => line.StartsWith("Authority=", StringComparison.Ordinal))?["Authority=".Length..] : null;
    }

    private async Task<ProcessOutcome> RunAsync(IReadOnlyList<string> arguments, JobBoard.Progress progress, CancellationToken cancellation)
    {
        progress.Latest = "Building.";
        return await ProcessRunner.RunAsync(ProcessRunner.DotNet, [.. arguments, "-p:UseArtifactsOutput=true", $"-p:ArtifactsPath={_intermediate}", "-nologo", "-v", "minimal"], project.Files.Root, Patience, cancellation,
            line => progress.Latest = line.Trim(), project.PassedEnvironment);
    }

    private (Notices Notices, bool InPackage)? _notices;

    private void WriteNotices(string head, string? runtime, string? into)
    {
        var record = Path.Combine(_intermediate, "obj", Path.GetFileNameWithoutExtension(head), "project.assets.json");
        var notices = GameNotices.Collect(record, runtime);
        _notices = (notices, into != null);
        if (into != null)
            File.WriteAllText(Path.Combine(into, GameNotices.FileName), notices.Text);
    }

    private ReleaseOutcome Failed(ProcessOutcome outcome)
    {
        var errors = BuildDiagnostic.Parse(outcome.Output, project.Files).Where(diagnostic => diagnostic.IsError).ToArray();
        return new ReleaseOutcome(null, errors, Math.Round(outcome.Duration.TotalSeconds, 1), errors.Length > 0 ? string.Empty : outcome.Tail(15));
    }

    private ReleaseOutcome Done(ProcessOutcome outcome, string package, string signing, string howToRun)
    {
        // A phone app is sealed once it is built, so there they lie beside it.
        var licences = $"in the package, as {GameNotices.FileName}";
        if (_notices is { InPackage: false } beside)
        {
            var file = Target(Path.GetFileNameWithoutExtension(package) + "-" + GameNotices.FileName);
            File.WriteAllText(file, beside.Notices.Text);
            licences = $"in {project.Files.Relative(file)}: show them in the game or on its store page";
        }

        using var content = File.OpenRead(package);
        return new ReleaseOutcome(
            new ReleasePackage(project.Files.Relative(package), content.Length, Convert.ToHexStringLower(SHA256.HashData(content)), signing, howToRun, licences,
                _notices?.Notices.Unknown is { Count: > 0 } unknown ? unknown : null),
            [], Math.Round(outcome.Duration.TotalSeconds, 1), string.Empty);
    }

    // macOS starts a loose program in a terminal window. A bundle is what people know as an app.
    private async Task<string> MacAppAsync(string published, string program, CancellationToken cancellation)
    {
        var settings = new ProjectSettings(project).Read();
        var title = settings.DisplayName ?? project.Game.Name;
        var bundle = Path.Combine(Path.GetDirectoryName(published)!, "app", string.Concat(title.Split(Path.GetInvalidFileNameChars())) + ".app");
        var contents = Path.Combine(bundle, "Contents");
        var (code, resources) = (Path.Combine(contents, "MacOS"), Path.Combine(contents, "Resources"));
        Directory.CreateDirectory(code);
        Directory.CreateDirectory(resources);

        // Only code belongs beside the program. A signature on anything else there is kept in an
        // extended attribute, which every unpacker but Apple's drops, and then the app counts as
        // damaged. The game still finds its levels and pictures beside itself, through links.
        foreach (var entry in Directory.EnumerateFileSystemEntries(published))
        {
            var name = Path.GetFileName(entry);
            if (name == program || name.EndsWith(".dylib", StringComparison.Ordinal))
            {
                File.Move(entry, Path.Combine(code, name));
                continue;
            }

            Directory.Move(entry, Path.Combine(resources, name));
            File.CreateSymbolicLink(Path.Combine(code, name), Path.Combine("..", "Resources", name));
        }

        var hasIcon = await MacIconAsync(Path.Combine(contents, "Resources", "icon.icns"), published, cancellation);
        await File.WriteAllTextAsync(Path.Combine(contents, "Info.plist"), $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
            	<key>CFBundleName</key><string>{SecurityElement.Escape(title)}</string>
            	<key>CFBundleDisplayName</key><string>{SecurityElement.Escape(title)}</string>
            	<key>CFBundleIdentifier</key><string>{settings.ApplicationId ?? ProjectSettings.PlaceholderPrefix + "game"}</string>
            	<key>CFBundleShortVersionString</key><string>{settings.Version ?? "1.0"}</string>
            	<key>CFBundleVersion</key><string>{settings.BuildNumber ?? 1}</string>
            	<key>CFBundleExecutable</key><string>{program}</string>
            	<key>CFBundlePackageType</key><string>APPL</string>{(hasIcon ? "\n	<key>CFBundleIconFile</key><string>icon</string>" : string.Empty)}
            	<key>LSMinimumSystemVersion</key><string>12.0</string>
            	<key>NSHighResolutionCapable</key><true/>
            </dict>
            </plist>

            """, cancellation);

        if (OperatingSystem.IsMacOS())
        {
            var signed = await ProcessRunner.RunAsync("codesign", ["--force", "--deep", "--sign", "-", bundle], published, TimeSpan.FromMinutes(3), cancellation);
            if (signed.ExitCode != 0)
                throw new OperationException($"The app could not be signed for this Mac: {signed.Tail(5)}");
        }

        return bundle;
    }

    private async Task<bool> MacIconAsync(string target, string scratch, CancellationToken cancellation)
    {
        var source = Path.Combine(project.Files.Root, AppIcon.Source);
        if (!OperatingSystem.IsMacOS() || !File.Exists(source))
            return false;

        var set = Path.Combine(scratch, "icon.iconset");
        Directory.CreateDirectory(set);
        using var picture = SkiaSharp.SKBitmap.Decode(source);
        foreach (var size in new[] { 16, 32, 128, 256, 512 })
        {
            await File.WriteAllBytesAsync(Path.Combine(set, $"icon_{size}x{size}.png"), AppIcon.Resize(picture, size, opaque: false), cancellation);
            await File.WriteAllBytesAsync(Path.Combine(set, $"icon_{size}x{size}@2x.png"), AppIcon.Resize(picture, size * 2, opaque: false), cancellation);
        }

        return (await ProcessRunner.RunAsync("iconutil", ["-c", "icns", set, "-o", target], scratch, TimeSpan.FromMinutes(1), cancellation)).ExitCode == 0;
    }

    private string Target(string name)
    {
        var target = Path.Combine(project.Files.ResolveForWriting(OutputFolder), name);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Delete(target);
        return target;
    }

    private string Copy(string built, string name)
    {
        var target = Target(name);
        File.Copy(built, target);
        return target;
    }

    private string Zip(string folder, string name, string? inside)
    {
        var target = Target(name);
        using var archive = ZipFile.Open(target, ZipArchiveMode.Create);
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var entry = Path.GetRelativePath(folder, file).Replace('\\', '/');
            archive.CreateEntryFromFile(file, inside == null ? entry : $"{inside}/{entry}");
        }

        return target;
    }

    // The signatures of .NET's assemblies are extended attributes, which only Apple's own
    // archiver keeps. Without them the whole app counts as damaged.
    private async Task<string> MacZipAsync(string bundle, string name, CancellationToken cancellation)
    {
        var target = Target(name);
        var packed = await ProcessRunner.RunAsync("ditto", ["-c", "-k", "--sequesterRsrc", "--keepParent", bundle, target],
            Path.GetDirectoryName(bundle)!, TimeSpan.FromMinutes(5), cancellation);
        return packed.ExitCode == 0 ? target : throw new OperationException($"The app could not be packed: {packed.Tail(5)}");
    }

    // A zip made here would lose the permission to run the program inside it.
    private async Task<string> TarAsync(string folder, string name, CancellationToken cancellation, string? inside = null)
    {
        var target = Target(name);
        await using var file = File.Create(target);
        await using var compressed = new GZipStream(file, CompressionLevel.Optimal);
        await using var archive = new TarWriter(compressed);
        var root = inside ?? Path.GetFileName(folder);

        foreach (var entry in Entries(folder))
            await archive.WriteEntryAsync(entry, $"{root}/{Path.GetRelativePath(folder, entry).Replace('\\', '/')}", cancellation);
        return target;
    }

    // Links are packed as links, not followed.
    private static IEnumerable<string> Entries(string folder)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(folder).Order(StringComparer.Ordinal))
        {
            yield return entry;
            if (!Directory.Exists(entry) || new FileInfo(entry).LinkTarget != null)
                continue;

            foreach (var inside in Entries(entry))
                yield return inside;
        }
    }

    private static string ThisMachine()
    {
        var system = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        return $"{system}-{RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}";
    }
}
