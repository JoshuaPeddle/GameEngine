namespace GameEngine.Core
{
    public sealed class FileAssetSource : IAssetSource
    {
        public const string DefaultContentRoot = "assets";

        private readonly string baseDirectory;
        private readonly string contentRoot;

        public FileAssetSource(string? baseDirectory = null, string contentRoot = DefaultContentRoot)
        {
            this.baseDirectory = baseDirectory ?? AppContext.BaseDirectory;
            this.contentRoot = contentRoot;
        }

        public string BaseDirectory => baseDirectory;

        /// <summary>
        /// Refuses a path that leads out of <see cref="BaseDirectory"/>, whether it is absolute,
        /// climbs with ".." or goes through a link. For hosts that open games they did not write.
        /// Off by default: a game's own code may open files wherever it likes.
        /// </summary>
        public bool ConfinedToBase { get; init; }

        public Stream Open(string path)
        {
            ArgumentException.ThrowIfNullOrEmpty(path);
            return ScriptStats.Read(path, OpenFile);
        }

        private Stream OpenFile(string path)
        {
            var file = Locate(path);

            if (ConfinedToBase && !RealPath.IsInside(RealPath.Of(baseDirectory), RealPath.Of(file)))
                throw new UnauthorizedAccessException($"'{path}' is outside the game's folder, so it is not opened.");

            return File.OpenRead(file);
        }

        private string Locate(string path)
        {
            if (Path.IsPathRooted(path))
                return path;

            var beside = Path.Combine(baseDirectory, path);
            return File.Exists(beside) ? beside : Path.Combine(baseDirectory, contentRoot, path);
        }
    }
}
