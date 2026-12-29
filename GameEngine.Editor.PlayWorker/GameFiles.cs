using GameEngine.Core;

namespace GameEngine.Editor.PlayWorker;

// What the running game may open: its own folder. The engine's FileAssetSource can do this
// itself, but the engine here is the game's, and an older one cannot.
internal sealed class GameFiles(string folder) : IAssetSource
{
    private readonly string _root = RealPath.Of(folder);

    public Stream Open(string path)
    {
        var beside = Path.Combine(folder, path);
        var file = Path.IsPathRooted(path) || File.Exists(beside) ? beside : Path.Combine(folder, FileAssetSource.DefaultContentRoot, path);

        return RealPath.IsInside(_root, RealPath.Of(file))
            ? File.OpenRead(file)
            : throw new UnauthorizedAccessException($"'{path}' is outside the game's folder, so it is not opened.");
    }
}
