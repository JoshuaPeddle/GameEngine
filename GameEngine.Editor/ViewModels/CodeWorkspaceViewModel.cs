using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GameEngine.Editor.Magic;
using GameEngine.Editor.Operations.Workspace;
using ReactiveUI;

namespace GameEngine.Editor.ViewModels
{
    public sealed record CodeFile(string Path, string Name)
    {
        public override string ToString() => Name;
    }

    // The game's source files and the ones that are open. A file stays open when another is
    // looked at, so moving between files never costs unsaved edits.
    public class CodeWorkspaceViewModel : ViewModelBase
    {
        private readonly Dictionary<string, CodeEditorViewModel> _open = new();
        private Func<IEnumerable<CodeFile>> _find = () => [];

        public ObservableCollection<CodeFile> Files { get; } = new();

        /// <summary>The same files as folders and what is in them.</summary>
        public FileTree Tree { get; }

        public CodeWorkspaceViewModel()
        {
            Tree = new FileTree(this);
        }

        /// <summary>When any of the files was last written, to tell whether a build is older than the code.</summary>
        public DateTime NewestChange =>
            Files.Select(file => File.GetLastWriteTimeUtc(file.Path)).DefaultIfEmpty().Max();

        private CodeFile? _selectedFile;
        public CodeFile? SelectedFile
        {
            get => _selectedFile;
            set
            {
                this.RaiseAndSetIfChanged(ref _selectedFile, value);
                if (value != null)
                    Document = DocumentFor(value.Path);
            }
        }

        private CodeEditorViewModel? _document;
        public CodeEditorViewModel? Document
        {
            get => _document;
            private set => this.RaiseAndSetIfChanged(ref _document, value);
        }

        /// <summary>Keeps everyone else from writing the project's files while one is saved.</summary>
        public Func<IDisposable>? LockFiles { get; set; }

        /// <summary>Raised after a file was written, with its path.</summary>
        public event Action<string>? Saved;

        public void Open(Func<IEnumerable<CodeFile>> find)
        {
            _open.Clear();
            Document = null;
            SelectedFile = null;
            _find = find;
            RefreshFiles();
        }

        public void RefreshFiles() => Take(_find().ToList());

        // Below this, looking takes less time than handing the work to another thread and back.
        private const int ManyFiles = 500;

        private bool _isLooking;

        /// <summary>Looks for files that came or went. In a large game the window does not wait for it.</summary>
        public async Task LookForFilesAsync()
        {
            if (Files.Count < ManyFiles)
            {
                RefreshFiles();
                return;
            }

            if (_isLooking)
                return;

            _isLooking = true;
            var find = _find;
            try
            {
                var found = await Task.Run(() => find().ToList());
                // Another game may have been opened in the meantime.
                if (find == _find)
                    Take(found);
            }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
            {
                // A folder went away while it was being read. The next look finds it as it is then.
            }
            finally
            {
                _isLooking = false;
            }
        }

        private void Take(List<CodeFile> found)
        {
            // A file with unsaved edits stays in the list even when someone deletes it, or there
            // would be no way back to them. Saving it makes the file again.
            var there = found.ToHashSet();
            found.AddRange(Files.Where(file => !there.Contains(file) && _open.TryGetValue(file.Path, out var document) && document.IsDirty));
            if (found.SequenceEqual(Files))
                return;

            foreach (var gone in Files.Except(found).ToList())
                Files.Remove(gone);
            for (var index = 0; index < found.Count; index++)
            {
                if (index >= Files.Count || Files[index] != found[index])
                    Files.Insert(index, found[index]);
            }

            Tree.Refresh();
        }

        public bool Show(string path)
        {
            var real = ConfinedFolder.RealPath(path);
            var file = Files.FirstOrDefault(file => file.Path == real);
            if (file == null || !File.Exists(real))
            {
                RefreshFiles();
                file = Files.FirstOrDefault(file => file.Path == real);
            }

            if (file == null)
                return false;

            SelectedFile = file;
            return true;
        }

        private IReadOnlyList<CompileDiagnostic> _problems = [];

        /// <summary>What the last build found, to be marked where it is.</summary>
        public IReadOnlyList<CompileDiagnostic> Problems
        {
            get => _problems;
            set => this.RaiseAndSetIfChanged(ref _problems, value);
        }

        /// <summary>Asks whoever shows the code to go to a line of the open file.</summary>
        public event Action<CodeEditorViewModel, int>? LineRequested;

        public bool GoTo(string path, int line)
        {
            if (!Show(path) || Document is not { } document)
                return false;

            LineRequested?.Invoke(document, line);
            return true;
        }

        /// <summary>Opens the code a game starts with, so that there is something to read from the first moment.</summary>
        public void ShowStart()
        {
            if (Document == null)
                SelectedFile = Files.FirstOrDefault(file => System.IO.Path.GetFileName(file.Path) == "MainScene.cs") ?? Files.FirstOrDefault();
        }

        public bool IsOpen(string path) => _open.ContainsKey(ConfinedFolder.RealPath(path));

        public void CheckDisk()
        {
            foreach (var document in _open.Values)
                document.CheckDisk();
        }

        public void ExpireHighlights(DateTime before)
        {
            foreach (var document in _open.Values)
                document.ExpireHighlight(before);
            MarkTree();
        }

        /// <summary>The files with edits that are not saved.</summary>
        public IReadOnlyList<CodeEditorViewModel> Unsaved => [.. _open.Values.Where(document => document.IsDirty)];

        private void MarkTree() => Tree.Mark(file => _open.TryGetValue(file.Path, out var document)
            ? (document.IsDirty, document.ChangedLines.Count > 0)
            : (false, false));

        private CodeEditorViewModel DocumentFor(string path)
        {
            if (_open.TryGetValue(path, out var open))
                return open;

            var document = new CodeEditorViewModel(path) { LockFiles = LockFiles };
            document.Saved += saved => Saved?.Invoke(saved);
            _ = document.InitializeAsync();
            return _open[path] = document;
        }
    }
}
