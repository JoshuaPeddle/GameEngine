using GameEngine.Editor.Operations.Workspace;
using ReactiveUI;
using ReactiveUI.Binding;
using System;
using System.Collections.Generic;
using System.IO;
using Unit = ReactiveUI.Primitives.RxVoid;
using System.Reactive.Linq;
using System.Threading.Tasks;

namespace GameEngine.Editor.ViewModels
{
    public class CodeEditorViewModel : ViewModelBase
    {
        private string _filePath;
        public string FilePath
        {
            get => _filePath;
            private set => this.RaiseAndSetIfChanged(ref _filePath, value);
        }

        public string WindowTitle
        {
            get
            {
                var name = string.IsNullOrWhiteSpace(FilePath) ? "(untitled)" : Path.GetFileName(FilePath);
                return ($"{(IsDirty ? "*" : string.Empty)}{name} - Code Editor");
            }
        }

        /// <summary>The file's name, with a mark while it has edits that are not saved.</summary>
        public string Title => $"{Path.GetFileName(FilePath)}{(IsDirty ? " (not saved)" : string.Empty)}";

        private string _sourceCode = "// Loading...";
        public string SourceCode
        {
            get => _sourceCode;
            set
            {
                if (!string.Equals(value, _sourceCode, StringComparison.Ordinal))
                {
                    this.RaiseAndSetIfChanged(ref _sourceCode, value);
                    if (_initialized)
                    {
                        IsDirty = true;
                    }
                }
            }
        }

        private bool _isDirty;
        public bool IsDirty
        {
            get => _isDirty;
            internal set
            {
                this.RaiseAndSetIfChanged(ref _isDirty, value);
                this.RaisePropertyChanged(nameof(WindowTitle));
                this.RaisePropertyChanged(nameof(Title));
            }
        }

        private bool _isBusy;
        public bool IsBusy
        {
            get => _isBusy;
            private set => this.RaiseAndSetIfChanged(ref _isBusy, value);
        }

        private bool _initialized;

        /// <summary>The file has been read. Until then there is only a word to wait by.</summary>
        public bool IsRead => _initialized;

        private string? _loadedRevision;
        private DateTime _loadedWriteTime;

        public sealed record LineRange(int First, int Count);

        private IReadOnlyList<LineRange> _changedLines = [];
        private DateTime _changedAt;

        /// <summary>Lines someone else just changed, highlighted until they expire.</summary>
        public IReadOnlyList<LineRange> ChangedLines
        {
            get => _changedLines;
            private set => this.RaiseAndSetIfChanged(ref _changedLines, value);
        }

        private bool _changedOnDisk;

        /// <summary>The file was changed by someone else while there are unsaved edits here.</summary>
        public bool ChangedOnDisk
        {
            get => _changedOnDisk;
            private set => this.RaiseAndSetIfChanged(ref _changedOnDisk, value);
        }

        /// <summary>Shows a change someone else made to the file. Unsaved edits are never replaced.</summary>
        public void CheckDisk()
        {
            // Before it has been read there is nothing here that could be older than the file.
            if (!_initialized || !File.Exists(FilePath) || File.GetLastWriteTimeUtc(FilePath) == _loadedWriteTime)
                return;

            _loadedWriteTime = File.GetLastWriteTimeUtc(FilePath);
            if (ChangeJournal.RevisionOf(FilePath) == _loadedRevision)
                return;

            if (IsDirty)
                ChangedOnDisk = true;
            else
                TakeTheirs();
        }

        public void TakeTheirs()
        {
            var before = SourceCode;
            var after = Read();
            _sourceCode = after;
            this.RaisePropertyChanged(nameof(SourceCode));
            IsDirty = false;
            ChangedOnDisk = false;
            ChangedLines = Difference(before, after);
            _changedAt = DateTime.UtcNow;
        }

        public void KeepMine()
        {
            _loadedRevision = ChangeJournal.RevisionOf(FilePath);
            ChangedOnDisk = false;
        }

        /// <summary>Highlights what differs from an earlier version, for a file that was not open to see it change.</summary>
        public void HighlightChangesSince(string earlier)
        {
            ChangedLines = Difference(earlier, SourceCode);
            _changedAt = DateTime.UtcNow;
        }

        public void ExpireHighlight(DateTime before)
        {
            if (ChangedLines.Count > 0 && _changedAt < before)
                ChangedLines = [];
        }

        private string Read()
        {
            _loadedWriteTime = File.GetLastWriteTimeUtc(FilePath);
            var bytes = File.ReadAllBytes(FilePath);
            _loadedRevision = ChangeJournal.RevisionOf(bytes);
            return new StreamReader(new MemoryStream(bytes)).ReadToEnd();
        }

        private const int LargestComparison = 4_000_000;

        // The lines of the new text that are not in the old one, by longest common subsequence.
        // Where lines were only taken out, the line that closed the gap is marked instead.
        public static IReadOnlyList<LineRange> Difference(string before, string after)
        {
            var old = before.Split('\n');
            var now = after.Split('\n');
            var first = 0;
            while (first < old.Length && first < now.Length && old[first] == now[first])
                first++;

            var tail = 0;
            while (tail < old.Length - first && tail < now.Length - first && old[^(tail + 1)] == now[^(tail + 1)])
                tail++;

            var (oldCount, nowCount) = (old.Length - first - tail, now.Length - first - tail);
            if (oldCount == 0 && nowCount == 0)
                return [];
            if (oldCount == 0 || nowCount == 0 || (long)oldCount * nowCount > LargestComparison)
                return [new LineRange(Math.Min(first + 1, now.Length), Math.Max(1, nowCount))];

            var common = new int[oldCount + 1, nowCount + 1];
            for (var i = oldCount - 1; i >= 0; i--)
            {
                for (var j = nowCount - 1; j >= 0; j--)
                    common[i, j] = old[first + i] == now[first + j] ? common[i + 1, j + 1] + 1 : Math.Max(common[i + 1, j], common[i, j + 1]);
            }

            var changed = new SortedSet<int>();
            for (int i = 0, j = 0; i < oldCount || j < nowCount;)
            {
                if (i < oldCount && j < nowCount && old[first + i] == now[first + j])
                    (i, j) = (i + 1, j + 1);
                else if (j < nowCount && (i == oldCount || common[i, j + 1] >= common[i + 1, j]))
                    changed.Add(first + ++j);
                else if (++i <= oldCount && !changed.Contains(first + j))
                    changed.Add(Math.Min(first + j + 1, now.Length));
            }

            var ranges = new List<LineRange>();
            foreach (var line in changed)
            {
                if (ranges.Count > 0 && ranges[^1].First + ranges[^1].Count == line)
                    ranges[^1] = ranges[^1] with { Count = ranges[^1].Count + 1 };
                else
                    ranges.Add(new LineRange(line, 1));
            }

            return ranges;
        }

        /// <summary>Keeps everyone else from writing the project's files while this one is saved.</summary>
        public Func<IDisposable>? LockFiles { get; set; }

        /// <summary>Why the last save did not happen, if it did not.</summary>
        public string? SaveProblem
        {
            get => _saveProblem;
            private set => this.RaiseAndSetIfChanged(ref _saveProblem, value);
        }

        private string? _saveProblem;

        /// <summary>Raised after the file was written, with its path.</summary>
        public event Action<string>? Saved;

        public ReactiveCommand<Unit, Unit> SaveCommand { get; }

        public CodeEditorViewModel(string filePath)
        {
            _filePath = filePath;
            // Can save only when dirty and not busy
            SaveCommand = ReactiveCommand.CreateFromTask(SaveAsync,
                this.WhenAnyValue(v => v.IsDirty, v => v.IsBusy, (dirty, busy) => dirty && !busy));
        }

        public CodeEditorViewModel() : this("Program.cs") { }

        private Task? _initializing;

        public Task InitializeAsync() => _initializing ??= LoadAsync();

        private async Task LoadAsync()
        {
            try
            {
                IsBusy = true;
                if (!string.IsNullOrWhiteSpace(FilePath) && File.Exists(FilePath))
                {
                    SourceCode = await Task.Run(Read);
                }
                else if (!string.IsNullOrWhiteSpace(FilePath))
                {
                    SourceCode = $"// File not found: {FilePath}";
                }
                else
                {
                    SourceCode = "// New file";
                }
                IsDirty = false;
                _initialized = true;
            }
            catch (Exception ex)
            {
                SourceCode = $"// Error loading file: {ex.Message}";
            }
            finally
            {
                IsBusy = false;
            }
        }

        public void SetFilePath(string newPath)
        {
            FilePath = newPath;
            this.RaisePropertyChanged(nameof(WindowTitle));
                this.RaisePropertyChanged(nameof(Title));
        }

        public void MarkSaved(string? newPath = null)
        {
            if (!string.IsNullOrWhiteSpace(newPath))
            {
                SetFilePath(newPath);
            }
            IsDirty = false;
        }

        public async Task SaveToAsync(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                IsBusy = true;
                await File.WriteAllTextAsync(path, SourceCode ?? string.Empty);
                SetFilePath(path);
                IsDirty = false;
            }
            catch (Exception ex)
            {
                Console.WriteLine("Save failed: " + ex);
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>Saves the file if there is anything to save.</summary>
        public void Save()
        {
            if (IsDirty && !IsBusy)
                SaveCommand.Execute().Subscribe(Theme.Nothing.Instance);
        }

        public async Task SaveAsync()
        {
            try
            {
                if (string.IsNullOrWhiteSpace(FilePath)) return;
                SaveProblem = null;
                using var held = LockFiles?.Invoke();
                if (_loadedRevision != null && File.Exists(FilePath) && ChangeJournal.RevisionOf(FilePath) != _loadedRevision)
                {
                    ChangedOnDisk = true;
                    return;
                }

                IsBusy = true;
                await File.WriteAllTextAsync(FilePath, SourceCode ?? string.Empty);
                _loadedRevision = ChangeJournal.RevisionOf(FilePath);
                _loadedWriteTime = File.GetLastWriteTimeUtc(FilePath);
                IsDirty = false;
                Saved?.Invoke(FilePath);
                // Hook: trigger scene incremental compile here if applicable.
            }
            catch (Exception ex)
            {
                SaveProblem = $"Not saved: {ex.Message}";
            }
            finally
            {
                IsBusy = false;
            }
        }
    }
}
