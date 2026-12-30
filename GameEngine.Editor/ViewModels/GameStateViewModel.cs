using System;
using System.ComponentModel;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using ReactiveUI;
using ReactiveUI.Binding;
using Unit = ReactiveUI.Primitives.RxVoid;

namespace GameEngine.Editor.ViewModels
{
    public enum GamePhase
    {
        NoGame,
        NotBuilt,
        Building,
        Ready,
        Running,
        Paused,
        Failed
    }

    /// <summary>
    /// How the game in the editor is doing, in one place: whether it is built, whether it runs,
    /// and what to press next.
    /// </summary>
    public sealed class GameStateViewModel : ViewModelBase
    {
        private readonly AssetEditorViewModel _editor;

        public GameStateViewModel(AssetEditorViewModel editor)
        {
            _editor = editor;
            PlayCommand = ReactiveCommand.CreateFromTask(PlayOrPauseAsync, this.WhenAnyValue(v => v.CanPlay));
            BuildCommand = ReactiveCommand.CreateFromTask(BuildAsync, this.WhenAnyValue(v => v.CanPlay));

            editor.ProjectEditor.PropertyChanged += Look;
            editor.LevelEditor.PropertyChanged += Look;
            editor.LevelEditor.SceneCatalog.PropertyChanged += Look;
            editor.LevelEditor.SceneCatalog.Scenes.CollectionChanged += (_, _) => Look(null, null);
            Look(null, null);
        }

        private LevelEditorViewModel Level => _editor.LevelEditor;

        private SceneCatalogViewModel Scenes => _editor.LevelEditor.SceneCatalog;

        private GamePhase _phase;
        public GamePhase Phase
        {
            get => _phase;
            private set
            {
                this.RaiseAndSetIfChanged(ref _phase, value);
                this.RaisePropertyChanged(nameof(IsRunning));
                this.RaisePropertyChanged(nameof(IsFailed));
                this.RaisePropertyChanged(nameof(IsBuilding));
                this.RaisePropertyChanged(nameof(HasGame));
            }
        }

        public bool IsRunning => Phase == GamePhase.Running;

        public bool IsFailed => Phase == GamePhase.Failed;

        public bool IsBuilding => Phase == GamePhase.Building;

        public bool HasGame => Phase != GamePhase.NoGame;

        private string _text = string.Empty;

        /// <summary>The state in a few words.</summary>
        public string Text
        {
            get => _text;
            private set => this.RaiseAndSetIfChanged(ref _text, value);
        }

        private bool _canPlay;
        public bool CanPlay
        {
            get => _canPlay;
            private set => this.RaiseAndSetIfChanged(ref _canPlay, value);
        }

        /// <summary>Starts the chosen scene. Saves what was edited and builds the game first when its code is newer. Pauses and resumes it after that.</summary>
        public ReactiveCommand<Unit, Unit> PlayCommand { get; }

        public ReactiveCommand<Unit, Unit> BuildCommand { get; }

        // Whoever asks for a build wants to know what is wrong with it.
        private async Task BuildAsync()
        {
            await Scenes.LoadScenesAsync(forceReload: true);
            if (Scenes.HasErrors || Scenes.LoadProblem != null)
                _editor.ShowProblems();
        }

        private async Task PlayOrPauseAsync()
        {
            if (Level.Showing == LevelViewContent.Game && Phase is GamePhase.Running or GamePhase.Paused)
            {
                Level.IsEngineRunning = !Level.IsEngineRunning;
                return;
            }

            _editor.SelectedTab = (int)EditorTab.Level;
            await PlayAsync();
        }

        public async Task PlayAsync()
        {
            // Whoever changes something and presses Play wants to see the change. Undo still takes it back.
            var isAllSaved = !_editor.HasUnsavedWork || await _editor.SaveAllAsync();

            // The view may just have begun to build the game by itself.
            while (Scenes.IsBusy)
                await Task.Delay(50);

            if (!Scenes.IsBuilt || Scenes.HasErrors || _editor.Code.NewestChange > Scenes.BuiltAt)
                await BuildAsync();

            if (Scenes.IsBuilt && !Scenes.HasErrors)
                Level.PlayScene();
            if (Level.IsShowingGame && !isAllSaved)
                Level.Status.Message = $"Running {Scenes.SelectedScene} without your latest edits. {_editor.UnsavedSummary}, because somebody else changed it too.";
        }

        private void Look(object? sender, PropertyChangedEventArgs? change)
        {
            var errors = Scenes.Diagnostics.Count(problem => problem.IsError);
            (Phase, Text) = this switch
            {
                _ when string.IsNullOrEmpty(_editor.ProjectEditor.ProjectFolderPath) => (GamePhase.NoGame, "No game open"),
                _ when Scenes.IsBusy => (GamePhase.Building, "Building"),
                _ when errors > 0 => (GamePhase.Failed, errors == 1 ? "1 error" : $"{errors} errors"),
                _ when Scenes.LoadProblem != null => (GamePhase.Failed, "Build failed"),
                _ when Level.Fault != null => (GamePhase.Failed, "Stopped by an error"),
                _ when Level.Showing == LevelViewContent.Game => Level.IsEngineRunning
                    ? (GamePhase.Running, $"Running {Scenes.SelectedScene}")
                    : (GamePhase.Paused, "Paused"),
                _ when Scenes.IsBuilt => (GamePhase.Ready, "Ready"),
                _ => (GamePhase.NotBuilt, "Not built yet")
            };
            CanPlay = Phase is not (GamePhase.NoGame or GamePhase.Building);
        }
    }
}
