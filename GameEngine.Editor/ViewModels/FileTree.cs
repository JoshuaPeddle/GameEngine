using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Collections;
using ReactiveUI;
using ReactiveUI.Binding;

namespace GameEngine.Editor.ViewModels
{
    /// <summary>A folder, or a file when <see cref="File"/> is set.</summary>
    public sealed class FileNode(string name, CodeFile? file, FileNode? parent, Action? toggled = null) : ReactiveObject
    {
        public string Name { get; } = name;

        public CodeFile? File { get; } = file;

        public FileNode? Parent { get; } = parent;

        public bool IsFolder => File == null;

        /// <summary>How far to the right it stands: one step for each folder around it.</summary>
        public double Indent { get; } = parent == null ? 0 : parent.Indent + 12;

        public ObservableCollection<FileNode> Children { get; } = new();

        private bool _isExpanded;
        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (_isExpanded == value)
                    return;

                this.RaiseAndSetIfChanged(ref _isExpanded, value);
                toggled?.Invoke();
            }
        }

        private bool _isUnsaved;
        public bool IsUnsaved
        {
            get => _isUnsaved;
            internal set => this.RaiseAndSetIfChanged(ref _isUnsaved, value);
        }

        private bool _isChanged;

        /// <summary>Somebody just changed this file, or one in this folder.</summary>
        public bool IsChanged
        {
            get => _isChanged;
            internal set => this.RaiseAndSetIfChanged(ref _isChanged, value);
        }

        public override string ToString() => Name;
    }

    /// <summary>
    /// The list of source files as a tree. It follows the list: folders stay open or closed, and
    /// what is selected stays selected, when files come and go.
    /// </summary>
    public sealed class FileTree : ReactiveObject
    {
        private readonly CodeWorkspaceViewModel _code;
        private List<CodeFile> _shown = [];

        public FileTree(CodeWorkspaceViewModel code)
        {
            _code = code;
            code.WhenAnyValue(workspace => workspace.SelectedFile).Subscribe(new Follower(this));
        }

        public ObservableCollection<FileNode> Roots { get; } = new();

        /// <summary>What can be seen, from top to bottom: everything that is in no shut folder.</summary>
        public AvaloniaList<FileNode> Rows { get; } = new();

        private FileNode? _selected;
        public FileNode? Selected
        {
            get => _selected;
            set
            {
                // The list lets go of a row that goes away. What becomes of it is decided in ShowRows.
                if (_isChangingRows)
                    return;

                this.RaiseAndSetIfChanged(ref _selected, value);
                if (value?.File is { } file && file != _code.SelectedFile)
                    _code.SelectedFile = file;
            }
        }

        public void Refresh()
        {
            if (_shown.SequenceEqual(_code.Files))
                return;

            var isFirst = _shown.Count == 0;
            _shown = [.. _code.Files];
            var wanted = new Folder();
            foreach (var file in _shown)
            {
                var parts = file.Name.Split('/', '\\');
                var folder = wanted;
                foreach (var part in parts[..^1])
                    folder = folder.Folders.TryGetValue(part, out var known) ? known : folder.Folders[part] = new Folder();
                folder.Files.Add((parts[^1], file));
            }

            Match(Roots, wanted, null);
            ShowRows();
            if (_code.SelectedFile is { } selected)
            {
                // A folder can be chosen while a file is open, and stays so.
                if (Selected == null)
                    Reveal(selected);
            }
            else if (isFirst && _shown.Count > 0)
                Open(Find(_shown[0]));
        }

        private bool _isChangingRows;

        // Only what differs is exchanged, so that the rest keeps its place on screen.
        private void ShowRows()
        {
            var wanted = new List<FileNode>();
            Collect(Roots, wanted);

            var start = 0;
            while (start < Rows.Count && start < wanted.Count && Rows[start] == wanted[start])
                start++;
            var end = 0;
            while (end < Rows.Count - start && end < wanted.Count - start && Rows[^(end + 1)] == wanted[^(end + 1)])
                end++;

            var selected = _selected;
            _isChangingRows = true;
            try
            {
                Rows.RemoveRange(start, Rows.Count - start - end);
                Rows.InsertRange(start, wanted.GetRange(start, wanted.Count - start - end));
            }
            finally
            {
                _isChangingRows = false;
            }

            // In a folder that was shut: the folder is chosen in its place. The open file stays open.
            var shown = wanted.ToHashSet();
            while (selected != null && !shown.Contains(selected))
                selected = selected.Parent;
            _selected = selected;
            this.RaisePropertyChanged(nameof(Selected));
        }

        private static void Collect(IEnumerable<FileNode> nodes, List<FileNode> rows)
        {
            foreach (var node in nodes)
            {
                rows.Add(node);
                if (node.IsExpanded)
                    Collect(node.Children, rows);
            }
        }

        /// <summary>Marks what has unsaved edits, and what somebody just changed.</summary>
        public void Mark(Func<CodeFile, (bool Unsaved, bool Changed)> look)
        {
            Mark(Roots, look);
        }

        private static (bool Unsaved, bool Changed) Mark(IEnumerable<FileNode> nodes, Func<CodeFile, (bool Unsaved, bool Changed)> look)
        {
            var any = (Unsaved: false, Changed: false);
            foreach (var node in nodes)
            {
                var (unsaved, changed) = node.File is { } file ? look(file) : Mark(node.Children, look);
                (node.IsUnsaved, node.IsChanged) = (unsaved, changed);
                any = (any.Unsaved || unsaved, any.Changed || changed);
            }

            return any;
        }

        public FileNode? Find(CodeFile file) => All(Roots).FirstOrDefault(node => node.File == file);

        public static IEnumerable<FileNode> All(IEnumerable<FileNode> nodes) =>
            nodes.SelectMany(node => All(node.Children).Prepend(node));

        private void Reveal(CodeFile file)
        {
            if (Find(file) is not { } node)
                return;

            Open(node);
            Selected = node;
        }

        private static void Open(FileNode? node)
        {
            for (var parent = node?.Parent; parent != null; parent = parent.Parent)
                parent.IsExpanded = true;
        }

        private sealed class Folder
        {
            public SortedDictionary<string, Folder> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);

            public List<(string Name, CodeFile File)> Files { get; } = [];
        }

        // A folder that holds nothing but one other folder is shown together with it.
        private void Match(ObservableCollection<FileNode> nodes, Folder folder, FileNode? parent)
        {
            var wanted = new List<(string Name, CodeFile? File, Folder? Inside)>();
            foreach (var (name, inside) in folder.Folders)
            {
                var (label, content) = (name, inside);
                while (content.Files.Count == 0 && content.Folders.Count == 1)
                    (label, content) = ($"{label}/{content.Folders.First().Key}", content.Folders.First().Value);
                wanted.Add((label, null, content));
            }

            wanted.AddRange(folder.Files.OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase).Select(file => (file.Name, (CodeFile?)file.File, (Folder?)null)));

            var kept = wanted.Select(want => (want.Name, want.File)).ToHashSet();
            for (var index = nodes.Count - 1; index >= 0; index--)
            {
                if (!kept.Contains((nodes[index].Name, nodes[index].File)))
                    nodes.RemoveAt(index);
            }

            for (var index = 0; index < wanted.Count; index++)
            {
                var want = wanted[index];
                if (index >= nodes.Count || nodes[index].Name != want.Name || nodes[index].File != want.File)
                    nodes.Insert(index, new FileNode(want.Name, want.File, parent, ShowRows));
                if (want.Inside != null)
                    Match(nodes[index].Children, want.Inside, nodes[index]);
            }
        }

        private sealed class Follower(FileTree tree) : IObserver<CodeFile?>
        {
            public void OnNext(CodeFile? file)
            {
                if (file == null)
                    tree.Selected = null;
                else
                    tree.Reveal(file);
            }

            public void OnCompleted() { }

            public void OnError(Exception error) { }
        }
    }
}
