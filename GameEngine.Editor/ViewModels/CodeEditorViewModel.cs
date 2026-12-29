using GameEngine.Editor.Operations.Workspace;
using ReactiveUI;
using System;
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
            }
        }

        private bool _isBusy;
        public bool IsBusy
        {
            get => _isBusy;
            private set => this.RaiseAndSetIfChanged(ref _isBusy, value);
        }

        private bool _initialized;
        private string? _loadedRevision;
        private DateTime _loadedWriteTime;

        public sealed record LineRange(int First, int Count);

        private LineRange? _changedLines;
        private DateTime _changedAt;

        /// <summary>Lines someone else just changed, highlighted until they expire.</summary>
        public LineRange? ChangedLines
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
            if (!File.Exists(FilePath) || File.GetLastWriteTimeUtc(FilePath) == _loadedWriteTime)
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

        public void ExpireHighlight(DateTime before)
        {
            if (ChangedLines != null && _changedAt < before)
                ChangedLines = null;
        }

        private string Read()
        {
            _loadedWriteTime = File.GetLastWriteTimeUtc(FilePath);
            var bytes = File.ReadAllBytes(FilePath);
            _loadedRevision = ChangeJournal.RevisionOf(bytes);
            return new StreamReader(new MemoryStream(bytes)).ReadToEnd();
        }

        // Everything between the first and the last line that differ. One edit is one block
        // that way, which is all a glance at the screen needs.
        internal static LineRange? Difference(string before, string after)
        {
            var old = before.Split('\n');
            var now = after.Split('\n');
            var first = 0;
            while (first < old.Length && first < now.Length && old[first] == now[first])
                first++;

            var tail = 0;
            while (tail < old.Length - first && tail < now.Length - first && old[^(tail + 1)] == now[^(tail + 1)])
                tail++;

            return first == now.Length && now.Length == old.Length ? null : new LineRange(first + 1, Math.Max(1, now.Length - tail - first));
        }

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

        public async Task InitializeAsync()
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

        private async Task SaveAsync()
        {
            try
            {
                if (string.IsNullOrWhiteSpace(FilePath)) return;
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
                // Optionally expose a StatusMessage property.
                Console.WriteLine("Save failed: " + ex);
            }
            finally
            {
                IsBusy = false;
            }
        }
    }
}
