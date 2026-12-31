using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.Json;

namespace GameEngine.Editor.PlayWorker;

// Resolves the assemblies a game was built against from its deps.json, so a scene runs on the
// engine version the game ships with instead of whichever one the editor was built from.
internal sealed class GameLoadContext : AssemblyLoadContext
{
    private readonly string _gameFolder;
    private readonly string[] _packageFolders;
    private readonly Dictionary<string, string> _managed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _native = new(StringComparer.OrdinalIgnoreCase);

    public GameLoadContext(string gameAssembly, string[] packageFolders) : base("game")
    {
        _gameFolder = Path.GetDirectoryName(gameAssembly)!;
        _packageFolders = packageFolders;

        var dependencies = Path.ChangeExtension(gameAssembly, ".deps.json");
        if (File.Exists(dependencies))
            Index(dependencies);
    }

    protected override Assembly? Load(AssemblyName name)
    {
        var beside = Path.Combine(_gameFolder, name.Name + ".dll");
        if (File.Exists(beside))
            return LoadFromAssemblyPath(beside);

        return _managed.TryGetValue(name.Name!, out var path) ? LoadFromAssemblyPath(path) : null;
    }

    protected override IntPtr LoadUnmanagedDll(string name)
    {
        foreach (var file in new[] { name, name + NativeExtension, "lib" + name + NativeExtension })
        {
            if (_native.TryGetValue(file, out var path))
                return LoadUnmanagedDllFromPath(path);

            foreach (var folder in NativeFolders(_gameFolder).Concat(NativeFolders(HostFolder)))
            {
                var candidate = Path.Combine(folder, file);
                if (File.Exists(candidate))
                    return LoadUnmanagedDllFromPath(candidate);
            }
        }

        return IntPtr.Zero;
    }

    private static string HostFolder => Path.GetDirectoryName(typeof(Program).Assembly.Location)!;

    private static string NativeExtension =>
        OperatingSystem.IsWindows() ? ".dll" : OperatingSystem.IsMacOS() ? ".dylib" : ".so";

    // Most specific first, the order the .NET host would pick them in.
    private static string[] RuntimeIdentifiers { get; } = BuildRuntimeIdentifiers();

    private static string[] BuildRuntimeIdentifiers()
    {
        var system = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        var architecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        return new[] { RuntimeInformation.RuntimeIdentifier, $"{system}-{architecture}", system }
            .Distinct().ToArray();
    }

    private static IEnumerable<string> NativeFolders(string root) =>
        RuntimeIdentifiers.Select(rid => Path.Combine(root, "runtimes", rid, "native")).Append(root);

    private void Index(string dependencies)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(dependencies));
        if (!document.RootElement.TryGetProperty("targets", out var targets))
            return;

        var nativeRank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var library in targets.EnumerateObject().SelectMany(target => target.Value.EnumerateObject()))
        {
            var packagePath = library.Name.ToLowerInvariant();

            if (library.Value.TryGetProperty("runtime", out var managed))
            {
                foreach (var asset in managed.EnumerateObject())
                {
                    if (FindInPackages(packagePath, asset.Name) is { } path)
                        _managed.TryAdd(Path.GetFileNameWithoutExtension(asset.Name), path);
                }
            }

            if (OperatingSystem.IsLinux())
                AddLinuxLibraries(packagePath);

            if (!library.Value.TryGetProperty("runtimeTargets", out var specific))
                continue;

            foreach (var asset in specific.EnumerateObject())
            {
                var rank = Array.IndexOf(RuntimeIdentifiers, asset.Value.GetProperty("rid").GetString());
                if (rank < 0 || asset.Value.GetProperty("assetType").GetString() != "native")
                    continue;

                var file = Path.GetFileName(asset.Name);
                if (nativeRank.TryGetValue(file, out var best) && best <= rank)
                    continue;

                if (FindInPackages(packagePath, asset.Name) is { } path)
                {
                    _native[file] = path;
                    nativeRank[file] = rank;
                }
            }
        }
    }

    // SkiaSharp has its library for Linux in a package of its own, which a game names in the projects
    // that run and not in the one with its scenes. It has to be of the same version. The one beside
    // this program is only right for games made with the same engine.
    private void AddLinuxLibraries(string packagePath)
    {
        var (name, version) = (packagePath.Split('/')[0], packagePath.Split('/')[^1]);
        foreach (var folder in _packageFolders)
        {
            foreach (var native in RuntimeIdentifiers.Select(rid => Path.Combine(folder, name + ".nativeassets.linux", version, "runtimes", rid, "native")).Where(Directory.Exists))
            {
                foreach (var file in Directory.EnumerateFiles(native, "*.so"))
                    _native.TryAdd(Path.GetFileName(file), file);
            }
        }
    }

    private string? FindInPackages(string packagePath, string asset) =>
        _packageFolders
            .Select(folder => Path.GetFullPath(Path.Combine(folder, packagePath, asset)))
            .FirstOrDefault(File.Exists);
}
