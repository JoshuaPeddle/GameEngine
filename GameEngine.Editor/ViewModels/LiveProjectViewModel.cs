using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Operations.Workspace;
using ReactiveUI;

namespace GameEngine.Editor.ViewModels
{
    public sealed record ActivityItem(DateTimeOffset At, string Text, bool Succeeded, bool IsNew)
    {
        public string Time => At.ToLocalTime().ToString("HH:mm:ss");
    }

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
        private string? _activityFile;
        private long _activityLength;
        private DateTimeOffset _lastEvent;
        private int _ticks;

        public LiveProjectViewModel(AssetEditorViewModel editor)
        {
            _editor = editor;
        }

        public ObservableCollection<ActivityItem> Activity { get; } = new();

        private bool _follow;

        /// <summary>Bring whatever was just changed to the front. Off, changes are shown where they are.</summary>
        public bool Follow
        {
            get => _follow;
            set => this.RaiseAndSetIfChanged(ref _follow, value);
        }

        private string _latest = "Nothing has been done to this project from outside the editor yet.";
        public string Latest
        {
            get => _latest;
            private set => this.RaiseAndSetIfChanged(ref _latest, value);
        }

        public void Open(string projectFile, string? stateFolder = null)
        {
            Activity.Clear();
            _files = new ConfinedFolder(GameProject.RootOf(projectFile));
            var state = new ProjectState(stateFolder ?? ProjectState.DefaultFolder(), _files.Root);
            _activity = new ActivityLog(state, "editor");
            _activityFile = state.Activity;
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
            _editor.Code.Saved -= RecordSave;
            _editor.Code.Saved += RecordSave;
            _editor.Code.Open(SourceFiles);
            _editor.LevelEditor.RefreshLevelFileOptions();

            foreach (var past in _activity.Recent(ShownEvents))
                Show(past, isNew: false);
            _activityLength = LengthOf(_activityFile);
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
                _editor.Code.RefreshFiles();
                RefreshLevels();
                if (_editor.AssetsChangedOnDisk())
                    _ = _editor.ReloadAssetsAsync(Path.GetDirectoryName(_editor.ProjectEditor.ProjectFolderPath)!);
            }

            var expired = DateTime.UtcNow - HighlightTime;
            _editor.LevelEditor.Level.ExpireHighlights(expired);
            _editor.Code.ExpireHighlights(expired);

            if (Follow)
            {
                foreach (var done in newEvents.Where(done => done.Succeeded))
                    FollowTo(done);
            }
        }

        private IEnumerable<CodeFile> SourceFiles() =>
            _files == null
                ? []
                : _files.Files()
                    .Where(file => file.EndsWith(".cs", StringComparison.Ordinal))
                    .Select(file => new CodeFile(file, _files.Relative(file)))
                    .OrderBy(file => _game != null && file.Path.StartsWith(_game.Folder + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? 0 : 1)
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
            Activity.Insert(0, new ActivityItem(done.At, done.Summary, done.Succeeded, isNew));
            if (Activity.Count > ShownEvents)
                Activity.RemoveAt(Activity.Count - 1);
        }

        private void FollowTo(ActivityEvent done)
        {
            if (done.Operation == "play_start")
            {
                _editor.SelectedTab = (int)EditorTab.Level;
                _ = _editor.LevelEditor.SceneCatalog.ReloadAsync(_game?.Scenes()
                    .FirstOrDefault(scene => done.Summary.Contains($"Playing {scene.Name}:", StringComparison.Ordinal))?.Name);
                return;
            }

            if (done.Files.LastOrDefault() is not { } file || _files == null || _game == null)
                return;

            var full = Path.Combine(_files.Root, file.Replace('/', Path.DirectorySeparatorChar));
            if (full.StartsWith(_game.LevelsFolder, StringComparison.Ordinal))
            {
                // The editor knows its files by the path it was given, which may lead here through a link.
                var opened = Path.Combine(
                    Path.GetDirectoryName(_editor.ProjectEditor.ProjectFolderPath)!, Path.GetRelativePath(_game.Folder, full));
                var level = _editor.LevelEditor.Level;
                var alreadyOpen = level.LevelFilePath == opened;
                if (!level.TryOpen(opened))
                    return;

                _editor.SelectedTab = (int)EditorTab.Level;
                if (!_editor.LevelEditor.IsPreviewingLevel)
                    _editor.LevelEditor.PreviewLevel();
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
                _editor.SelectedTab = (int)EditorTab.Textures;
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
            _activity.Record("editor_save", true, $"Saved {relative} in the editor.", [relative]);
        }
    }
}
