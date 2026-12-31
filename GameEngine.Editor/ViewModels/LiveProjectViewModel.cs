using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reactive.Disposables;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Operations.Workspace;
using GameEngine.Editor.Services;
using ReactiveUI;
using ReactiveUI.Binding;
using Unit = ReactiveUI.Primitives.RxVoid;

namespace GameEngine.Editor.ViewModels
{
    // Keeps the open panels in step with a project that an agent, or anyone else, is changing
    // at the same time. It only ever looks: at the project's files, and at the log of what was
    // done to it. Nothing connects to the editor, so it can be opened or closed at any moment
    // without whoever is working noticing.
    public class LiveProjectViewModel : ViewModelBase
    {
        private const int ShownEvents = 50;

        public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(300);
        public static readonly TimeSpan HighlightTime = TimeSpan.FromSeconds(6);

        private readonly AssetEditorViewModel _editor;

        private ConfinedFolder? _files;
        private GameProject? _game;
        private ActivityLog? _activity;
        private ChangeJournal? _journal;
        private ProjectState? _state;
        private string? _activityFile;
        private long _activityLength;
        private DateTimeOffset _lastEvent;
        private int _ticks;

        public LiveProjectViewModel(AssetEditorViewModel editor)
        {
            _editor = editor;
            _follow = EditorSettings.Current.Get(FollowSetting) == 1;
            UndoLatestCommand = ReactiveCommand.CreateFromTask(UndoLatestAsync, this.WhenAnyValue(v => v.NextUndo, (string? next) => next != null));
            ShowCommand = ReactiveCommand.Create<ActivityItem>(ShowWhere);
        }

        private const string FollowSetting = "assistant.follow";
        private const int CheckUndoEvery = 10;

        /// <summary>Takes back the newest change that was made through the operations, whoever asked for it.</summary>
        public ReactiveCommand<Unit, Unit> UndoLatestCommand { get; }

        /// <summary>Raised when an assistant has done something while the game is open here.</summary>
        public event Action? StepTaken;

        /// <summary>
        /// Whether somebody is typing here, or playing. Then nothing moves by itself, or the next letters
        /// would land in another file than the one they were meant for.
        /// </summary>
        public Func<bool>? IsPersonBusy { get; set; }

        /// <summary>Raised before following goes to another place, so that the keyboard does not go along.</summary>
        public event Action? Moving;

        private ActivityItem? _waiting;

        /// <summary>What following has not shown yet, because somebody is typing.</summary>
        public ActivityItem? Waiting
        {
            get => _waiting;
            private set
            {
                this.RaiseAndSetIfChanged(ref _waiting, value);
                this.RaisePropertyChanged(nameof(WaitingText));
            }
        }

        public string WaitingText => Waiting switch
        {
            null => string.Empty,
            { HasFiles: true } item => $"{Path.GetFileName(item.Files[^1])} changed",
            _ => "The assistant is playing"
        };

        /// <summary>Goes to what a step changed.</summary>
        public ReactiveCommand<ActivityItem, Unit> ShowCommand { get; }

        private string? _nextUndo;

        /// <summary>What <see cref="UndoLatestCommand"/> would take back, or null when there is nothing.</summary>
        public string? NextUndo
        {
            get => _nextUndo;
            private set => this.RaiseAndSetIfChanged(ref _nextUndo, value);
        }

        private string? _undoProblem;

        /// <summary>Why the last undo did not happen, if it did not.</summary>
        public string? UndoProblem
        {
            get => _undoProblem;
            private set => this.RaiseAndSetIfChanged(ref _undoProblem, value);
        }

        private ActivityItem? _latestItem;

        /// <summary>The newest step, whoever took it.</summary>
        public ActivityItem? LatestItem
        {
            get => _latestItem;
            private set => this.RaiseAndSetIfChanged(ref _latestItem, value);
        }

        private bool _hasAssistant;

        /// <summary>An assistant has worked on this game, now or at some time before.</summary>
        public bool HasAssistant
        {
            get => _hasAssistant;
            private set => this.RaiseAndSetIfChanged(ref _hasAssistant, value);
        }

        private string _latestAgo = string.Empty;
        public string LatestAgo
        {
            get => _latestAgo;
            private set => this.RaiseAndSetIfChanged(ref _latestAgo, value);
        }

        private bool _isFresh;

        /// <summary>
        /// A step was finished in the last moments. When not, the assistant may still be at work:
        /// thinking, reading and building leave no trace until they are done.
        /// </summary>
        public bool IsFresh
        {
            get => _isFresh;
            private set => this.RaiseAndSetIfChanged(ref _isFresh, value);
        }

        private void TellTime()
        {
            var past = DateTimeOffset.UtcNow - (LatestItem?.At ?? DateTimeOffset.MinValue);
            LatestAgo = LatestItem == null ? string.Empty : ActivityItem.Ago(past);
            IsFresh = past < HighlightTime;
        }

        private void LookAtUndo()
        {
            try
            {
                NextUndo = _journal?.Next().Undo?.Description;
            }
            catch (IOException)
            {
                // Being written right now. The next look finds it.
            }
        }

        private async Task UndoLatestAsync()
        {
            if (_journal == null || _activity == null)
                return;

            try
            {
                UndoProblem = null;
                var (entry, _) = await _journal.UndoAsync(default);
                _activity.Record(ActivityItem.UndoneHere, true, $"Undid in the editor: {entry.Description}", [.. entry.Files.Select(file => file.Path)]);
                Tick();
            }
            catch (Exception problem) when (problem is OperationException or IOException or UnauthorizedAccessException)
            {
                UndoProblem = problem is OperationException ? "Not undone: a file of this step was changed since by something else, so nothing was touched." : $"Not undone: {problem.Message}";
            }

            LookAtUndo();
        }

        public ObservableCollection<ActivityItem> Activity { get; } = new();

        private bool _follow;

        /// <summary>Bring whatever was just changed to the front. Off, changes are shown where they are.</summary>
        public bool Follow
        {
            get => _follow;
            set
            {
                this.RaiseAndSetIfChanged(ref _follow, value);
                EditorSettings.Current.Set(FollowSetting, value ? 1 : 0);
            }
        }

        private const string NothingYet = "No assistant has worked on this game yet.";
        private string _latest = NothingYet;
        public string Latest
        {
            get => _latest;
            private set => this.RaiseAndSetIfChanged(ref _latest, value);
        }

        private Bitmap? _agentPicture;

        /// <summary>
        /// The game as the agent last saw it. Its scenes are never run in here for being watched:
        /// a scene can hang or end its process, and this one holds the person's unsaved work.
        /// </summary>
        public Bitmap? AgentPicture
        {
            get => _agentPicture;
            private set => this.RaiseAndSetIfChanged(ref _agentPicture, value);
        }

        public void HideAgentPicture() => AgentPicture = null;

        /// <summary>
        /// Takes the lock that agents write files under, so that looking at a file and replacing it
        /// are one step for both. Throws when it stays taken.
        /// </summary>
        public IDisposable LockFiles()
        {
            if (_state == null)
                return Disposable.Empty;

            try
            {
                return Task.Run(() => _state.LockAsync("files", TimeSpan.FromSeconds(1), default)).GetAwaiter().GetResult();
            }
            catch (OperationException)
            {
                throw new OperationException("an agent is writing files in this project right now. Try again in a moment.");
            }
        }

        public void Open(string projectFile, string? stateFolder = null)
        {
            Activity.Clear();
            HideAgentPicture();
            Latest = NothingYet;
            LatestItem = null;
            HasAssistant = false;
            UndoProblem = null;
            _lastEvent = default;
            _files = new ConfinedFolder(GameProject.RootOf(projectFile));
            var state = new ProjectState(stateFolder ?? ProjectState.DefaultFolder(), _files.Root);
            _activity = new ActivityLog(state, "editor");
            _activityFile = state.Activity;
            _state = state;
            _journal = new ChangeJournal(_files, state);

            try
            {
                _game = GameProject.Find(_files);
            }
            catch (OperationException)
            {
                // The editor also opens projects that are not laid out like a game.
                _game = null;
            }

            _editor.LevelEditor.PreviewSize = () => _game?.DesignSize();
            _editor.LevelEditor.Level.Saved -= RecordSave;
            _editor.LevelEditor.Level.Saved += RecordSave;
            _editor.LevelEditor.SceneCatalog.EditRequested -= ShowCode;
            _editor.LevelEditor.SceneCatalog.EditRequested += ShowCode;
            _editor.LevelEditor.Level.LockFiles = LockFiles;
            _editor.Code.LockFiles = LockFiles;
            _editor.Code.Saved -= RecordSave;
            _editor.Code.Saved += RecordSave;
            _editor.Code.Open(SourceFiles(_files, _game));
            _editor.LevelEditor.RefreshLevelFileOptions();

            foreach (var past in _activity.Recent(ShownEvents))
                Show(past, isNew: false);
            _activityLength = LengthOf(_activityFile);
            LookAtUndo();
            TellTime();
        }

        /// <summary>Looks for changes once. The window calls this on a timer.</summary>
        public void Tick()
        {
            if (_files == null || _activity == null)
                return;

            var newEvents = ReadNewEvents();
            _editor.LevelEditor.Level.CheckDisk();
            _editor.Code.CheckDisk();

            if (_ticks++ % 5 == 0 || newEvents.Count > 0)
            {
                _ = _editor.Code.LookForFilesAsync();
                RefreshLevels();
                _ = _editor.CheckAssetsAsync();
            }

            _editor.LookForUnsavedWork();
            TellTime();
            if (newEvents.Count > 0 || _ticks % CheckUndoEvery == 0)
                LookAtUndo();

            var expired = DateTime.UtcNow - HighlightTime;
            _editor.LevelEditor.Level.ExpireHighlights(expired);
            _editor.Code.ExpireHighlights(expired);

            if (!Follow)
            {
                Waiting = null;
                return;
            }

            foreach (var done in newEvents.Where(done => done.Succeeded && done.Operation != ActivityItem.SavedHere))
                FollowOrWait(done);
            if (Waiting is { } waiting)
                FollowOrWait(waiting.Done);
        }

        // Asked on another thread too, so it holds on to the game it was made for.
        private static Func<IEnumerable<CodeFile>> SourceFiles(ConfinedFolder? files, GameProject? game) => () =>
            files == null
                ? []
                : files.Files()
                    .Where(file => file.EndsWith(".cs", StringComparison.Ordinal))
                    .Select(file => new CodeFile(file, files.Relative(file)))
                    .OrderBy(file => game != null && file.Path.StartsWith(game.Folder + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? 0 : 1)
                    .ThenBy(file => file.Name, StringComparer.Ordinal);

        private void RefreshLevels()
        {
            var level = _editor.LevelEditor.Level;
            var folder = _game?.LevelsFolder;
            if (folder != null && Directory.Exists(folder)
                && Directory.EnumerateFiles(folder, "*.json").Count() != level.LevelFileOptions.Count)
                level.RefreshLevelFileOptions();
        }

        private List<ActivityEvent> ReadNewEvents()
        {
            var length = LengthOf(_activityFile!);
            if (length == _activityLength)
                return [];

            _activityLength = length;
            var added = _activity!.Recent(ShownEvents).Where(done => done.At > _lastEvent).ToList();
            foreach (var done in added)
                Show(done, isNew: true);
            return added;
        }

        private static long LengthOf(string file) => File.Exists(file) ? new FileInfo(file).Length : 0;

        private void Show(ActivityEvent done, bool isNew)
        {
            _lastEvent = done.At;
            Latest = done.Summary;
            var item = new ActivityItem(done, isNew);
            LatestItem = item;
            if (!item.IsByPerson)
            {
                HasAssistant = true;
                if (isNew)
                    StepTaken?.Invoke();
            }

            Activity.Insert(0, item);
            if (Activity.Count > ShownEvents)
                Activity.RemoveAt(Activity.Count - 1);
        }

        private static bool IsPlay(ActivityEvent done) => done.Operation is "play_start" or "play_step";

        private void FollowOrWait(ActivityEvent done)
        {
            if (!IsPlay(done) && Target(done) == null)
                return;

            if (!IsOnShow(done))
            {
                if (IsPersonBusy?.Invoke() == true)
                {
                    if (Waiting?.Done != done)
                        Waiting = new ActivityItem(done, isNew: true);
                    return;
                }

                Moving?.Invoke();
            }

            FollowTo(done);
        }

        // Then there is nowhere to go, and showing the step moves nothing.
        private bool IsOnShow(ActivityEvent done)
        {
            if (IsPlay(done) || Target(done) is not { } target)
                return false;

            return (EditorTab)_editor.SelectedTab switch
            {
                EditorTab.Code => _editor.Code.SelectedFile?.Path == ConfinedFolder.RealPath(target.Full),
                EditorTab.Level => _editor.LevelEditor.IsShowingLevel && _editor.LevelEditor.Level.LevelFilePath == OpenedAs(target.Full),
                _ => false
            };
        }

        // The editor knows its files by the path it was given, which may lead here through a link.
        private string OpenedAs(string full) => Path.Combine(
            Path.GetDirectoryName(_editor.ProjectEditor.ProjectFolderPath)!, Path.GetRelativePath(_game!.Folder, full));

        private (string Name, string Full)? Target(ActivityEvent done)
        {
            if (_files == null || _game == null)
                return null;

            // A picture is more to look at than the list it was entered in.
            var changed = done.Files.Select(name => (Name: name, Full: Path.Combine(_files.Root, name.Replace('/', Path.DirectorySeparatorChar)))).ToList();
            var picture = changed.LastOrDefault(one => one.Full.StartsWith(_game.AssetsFolder + Path.DirectorySeparatorChar, StringComparison.Ordinal));
            return picture.Name != null ? picture : changed.Count > 0 ? changed[^1] : null;
        }

        private void FollowTo(ActivityEvent done)
        {
            Waiting = null;
            if (IsPlay(done))
            {
                ShowAgentPicture();
                return;
            }

            if (_game == null || Target(done) is not var (file, full))
                return;

            if (full.StartsWith(_game.LevelsFolder, StringComparison.Ordinal))
            {
                var opened = OpenedAs(full);
                var level = _editor.LevelEditor.Level;
                var alreadyOpen = level.LevelFilePath == opened;
                if (!level.TryOpen(opened))
                    return;

                HideAgentPicture();
                _editor.SelectedTab = (int)EditorTab.Level;
                if (!_editor.LevelEditor.IsPreviewingLevel)
                    _editor.LevelEditor.ShowLevel();
                if (!alreadyOpen)
                    level.HighlightChangesSince(_journal!.Before(file));
            }
            else if (full.EndsWith(".cs", StringComparison.Ordinal))
            {
                var alreadyOpen = _editor.Code.IsOpen(full);
                if (!_editor.Code.Show(full))
                    return;

                _editor.SelectedTab = (int)EditorTab.Code;
                if (!alreadyOpen && _journal!.Before(file) is { } before)
                    _ = HighlightOnceLoadedAsync(_editor.Code.Document!, Encoding.UTF8.GetString(before));
            }
            else if (full.StartsWith(_game.AssetsFolder, StringComparison.Ordinal))
            {
                _editor.TextureEditor.ShowPicture(full);
                _editor.SelectedTab = (int)EditorTab.Textures;
            }
        }

        private void ShowWhere(ActivityItem item) => FollowTo(item.Done);

        private void ShowAgentPicture()
        {
            if (_state == null || !File.Exists(_state.LastPicture))
                return;

            try
            {
                using var picture = new MemoryStream(File.ReadAllBytes(_state.LastPicture));
                AgentPicture = new Bitmap(picture);
                _editor.SelectedTab = (int)EditorTab.Level;
            }
            catch (Exception problem) when (problem is IOException or ArgumentException)
            {
                // The next step brings another one.
            }
        }

        private static async Task HighlightOnceLoadedAsync(CodeEditorViewModel document, string before)
        {
            await document.InitializeAsync();
            document.HighlightChangesSince(before);
        }

        private void ShowCode(string path)
        {
            if (_editor.Code.Show(path))
                _editor.SelectedTab = (int)EditorTab.Code;
        }

        // So that whoever else is working on the project can see that a person changed it.
        private void RecordSave(string path)
        {
            if (_files == null || _activity == null || !_files.Contains(path))
                return;

            var relative = _files.Relative(ConfinedFolder.RealPath(path));
            _activity.Record(ActivityItem.SavedHere, true, $"Saved {relative} in the editor.", [relative]);
        }
    }
}
