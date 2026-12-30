using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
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

        public void RefreshFiles()
        {
            // A file with unsaved edits stays in the list even when someone deletes it, or there
            // would be no way back to them. Saving it makes the file again.
            var found = _find().ToList();
            found.AddRange(Files.Where(file => !found.Contains(file) && _open.TryGetValue(file.Path, out var document) && document.IsDirty));
            if (found.SequenceEqual(Files))
                return;

            foreach (var gone in Files.Except(found).ToList())
                Files.Remove(gone);
            for (var index = 0; index < found.Count; index++)
            {
                if (index >= Files.Count || Files[index] != found[index])
                    Files.Insert(index, found[index]);
            }
        }

        public bool Show(string path)
        {
            RefreshFiles();
            var real = ConfinedFolder.RealPath(path);
            if (Files.FirstOrDefault(file => file.Path == real) is not { } file)
                return false;

            SelectedFile = file;
            return true;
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
        }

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
