using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GameEngine.Editor.Graph.Runtime;
using GameEngine.Editor.Operations.Workspace;

namespace GameEngine.Editor.Magic
{
    // The open game as it is right now: what is on disk, with whatever is being typed on top.
    // Opened once and then only told which files differ, so following an edit costs reading that
    // file and not the project. Everything here is for a background thread, one call at a time.
    public sealed class LiveLogicSource(string projectFile, Func<string, CancellationToken, Task<LogicProject>>? open = null)
    {
        private readonly Func<string, CancellationToken, Task<LogicProject>> _open = open ?? LogicProject.OpenAsync;
        private readonly Dictionary<string, (DateTime Written, long Length, string Text)> _onDisk = new();
        private readonly Dictionary<string, string> _names = new();
        private LogicProject? _project;
        private (DateTime Project, DateTime Packages) _projectWritten;

        /// <summary>The project has been opened, which is the slow part and happens once.</summary>
        public bool IsOpen => _project != null;

        /// <summary>The game with every change so far, or null when nothing changed since the last call.</summary>
        /// <param name="open">The text of files that are open in the editor, by their real path.</param>
        public async Task<LogicProject?> ReadAsync(IReadOnlyDictionary<string, string> open, CancellationToken cancel)
        {
            // Without its project file the game cannot be opened again, but its code can still be followed.
            var isThere = File.Exists(projectFile);
            var written = isThere ? (File.GetLastWriteTimeUtc(projectFile), PackagesWritten()) : _projectWritten;
            var isNew = _project == null || written != _projectWritten;
            if (isNew)
            {
                var opened = await _open(projectFile, cancel);
                _projectWritten = written;
                _onDisk.Clear();
                _names.Clear();
                foreach (var tree in opened.Compilation.SyntaxTrees.Where(tree => File.Exists(tree.FilePath)))
                    _names[ConfinedFolder.RealPath(tree.FilePath)] = tree.FilePath;
                _project = opened;
            }

            var now = new Dictionary<string, string?>();
            foreach (var file in SourceFiles())
            {
                cancel.ThrowIfCancellationRequested();
                var real = ConfinedFolder.RealPath(file);
                var name = _names.TryGetValue(real, out var known) ? known : _names[real] = file;
                now[name] = open.TryGetValue(real, out var typed) ? typed : OnDisk(file);
            }

            // Gone from the disk, unless it is still being edited here.
            foreach (var (real, name) in _names.Where(entry => !now.ContainsKey(entry.Value)))
                now[name] = open.TryGetValue(real, out var typed) ? typed : File.Exists(name) ? OnDisk(name) : null;

            var changed = _project!.With(now, cancel);
            _project = changed ?? _project;
            return changed ?? (isNew ? _project : null);
        }

        /// <summary>The path the game knows a file by, which may lead there through a link.</summary>
        public string NameOf(string path) => _names.TryGetValue(ConfinedFolder.RealPath(path), out var name) ? name : path;

        // A build writes this when the packages of a project have changed, or are there for the first time.
        private DateTime PackagesWritten() => File.GetLastWriteTimeUtc(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(projectFile))!, "obj", "project.assets.json"));

        private string OnDisk(string file)
        {
            var info = new FileInfo(file);
            if (_onDisk.TryGetValue(file, out var known) && known.Written == info.LastWriteTimeUtc && known.Length == info.Length)
                return known.Text;

            var text = File.ReadAllText(file);
            _onDisk[file] = (info.LastWriteTimeUtc, info.Length, text);
            return text;
        }

        // What the SDK compiles by default: every source file under the project but its output.
        private IEnumerable<string> SourceFiles()
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(projectFile))!;
            return Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories).Where(file => !IsOutput(Path.GetRelativePath(folder, file)))
                : [];

            static bool IsOutput(string relative) => relative.Split(Path.DirectorySeparatorChar)[0] is "bin" or "obj";
        }
    }
}
