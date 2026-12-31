using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GameEngine.Core;
using GameEngine.Core.Components;
using GameEngine.Core.Utils;
using GameEngine.Editor.Magic;
using GameEngine.Editor.Services;
using ReactiveUI;
using Unit = ReactiveUI.Primitives.RxVoid;

namespace GameEngine.Editor.ViewModels
{
    /// <summary>What the canvas shows: the level as it is written, or the game itself.</summary>
    public enum LevelViewContent
    {
        Nothing,
        Level,
        Game
    }

    public class LevelEditorViewModel : ViewModelBase
    {
        public AssetEditorViewModel AssetEditorViewModel { get; }

        public LevelEditorViewModel(AssetEditorViewModel assetEditorViewModel)
        {
            AssetEditorViewModel = assetEditorViewModel;

            Status = new EditorStatus();
            Inspector = new EntityInspectorViewModel();
            Level = new LevelDocumentViewModel(() => ProjectPath, Status);
            SceneCatalog = new SceneCatalogViewModel(() => ProjectPath, Status, () => Inspector.Select(null));

            // Another scene is chosen while the game is on show: that one is wanted instead.
            SceneCatalog.SceneSelected += _ =>
            {
                if (Showing == LevelViewContent.Game)
                    PlayScene();
            };
            SceneCatalog.ScenesReloading += () =>
            {
                if (Showing == LevelViewContent.Game)
                    Showing = LevelViewContent.Nothing;
                ScenesReloading?.Invoke();
            };

            EntitySelectedCommand = ReactiveCommand.Create<EntitySnapshot>(SelectEntity);
            PreviewLevelCommand = ReactiveCommand.Create((Action)ShowLevel);

            SaveAndSwitchCommand = ReactiveCommand.Create(() => Switch(save: true));
            DropAndSwitchCommand = ReactiveCommand.Create(() => Switch(save: false));
            StayCommand = ReactiveCommand.Create(() => { WaitingLevel = null; });
            StopGameCommand = ReactiveCommand.Create(StopGame);
            NewLevelCommand = ReactiveCommand.Create(MakeLevel);
            assetEditorViewModel.SharedAnimations.CollectionChanged += (_, _) => ListAnimations();
            SceneCatalog.PropertyChanged += (_, _) => TellWhatIsShown();
            Level.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(LevelDocumentViewModel.LevelFilePath))
                    TellWhatIsShown();
            };

            // While the preview is paused it tracks the document; once it is running, the
            // simulation owns the entities and the document stops pushing at it. Either way the
            // document is the source of truth — nothing the simulation does is written back.
            Level.DocumentChanged += () =>
            {
                if (!IsEngineRunning && IsShowingLevel)
                    PreviewLevel();
            };

            // Someone else's change is worth seeing even while the preview runs.
            Level.HighlightsChanged += () =>
            {
                if (IsEngineRunning && IsShowingLevel && Level.HighlightedIds.Count > 0)
                    PreviewLevel();
            };
        }

        public LevelEditorViewModel()
        {
            AssetEditorViewModel = null!;

            Status = new EditorStatus();
            Inspector = new EntityInspectorViewModel();
            Level = new LevelDocumentViewModel(() => ProjectPath, Status);
            SceneCatalog = new SceneCatalogViewModel(() => ProjectPath, Status, () => Inspector.Select(null));
            EntitySelectedCommand = ReactiveCommand.Create<EntitySnapshot>(entity => Inspector.Select(entity));
            PreviewLevelCommand = ReactiveCommand.Create((Action)PreviewLevel);
            SaveAndSwitchCommand = DropAndSwitchCommand = StayCommand = StopGameCommand = NewLevelCommand = ReactiveCommand.Create(() => { });

            SceneCatalog.Scenes.Add("No Project Loaded");

            var levelBuilder = new LevelBuilder();
            levelBuilder.AddEntity("entity1", AddEntity =>
            {
                AddEntity.AddTransform(0, 0);
                AddEntity.AddAnimation("Ball");
                AddEntity.AddBoundingBox(32, 32);
            });

            var level = levelBuilder.Build();
            foreach (var e in level.Entities)
            {
                var evm = new LevelEntityViewModel { Tag = e.Tag };
                foreach (var c in e.Components)
                {
                    evm.Components.Add(new LevelComponentViewModel
                    {
                        RawJson = c.Data.GetRawText(),
                        Type = c.Type
                    });
                }
                Level.LevelEntities.Add(evm);
            }
            Level.SelectedLevelEntity = Level.LevelEntities.FirstOrDefault();

            var designAssetSource = new DelegateAssetSource(
                path => AssetManifest.IsManifestPath(path)
                    ? File.Open(Path.Combine("GameEngine.Demo", path), FileMode.Open)
                    : File.Open(Path.Combine("GameEngine.Demo", "assets", path), FileMode.Open));

            try
            {
                var designEntities = new EntityManager();
                new LevelLoader(new ComponentFactory(new Assets("assets.json", designAssetSource)))
                    .LoadLevel(level, designEntities);
                designEntities.Update();
                Inspector.Select(designEntities.GetEntities().FirstOrDefault()?.Capture());
            }
            catch (IOException)
            {
                Inspector.Select(null);
            }
        }

        public EditorStatus Status { get; }
        public SceneCatalogViewModel SceneCatalog { get; }
        public EntityInspectorViewModel Inspector { get; }
        public LevelDocumentViewModel Level { get; }

        public ReactiveCommand<EntitySnapshot, Unit> EntitySelectedCommand { get; }

        public ReactiveCommand<Unit, Unit> PreviewLevelCommand { get; }

        public event Action<Type>? SceneSelected;
        public event Action? ScenesReloading;
        public event Action<LevelDocumentScene>? PreviewLevelRequested;

        /// <summary>The virtual size to preview a level at, when the game declares one.</summary>
        public Func<(int Width, int Height)?>? PreviewSize { get; set; }

        /// <summary>The document entry behind a runtime entity of the level being previewed.</summary>
        public Guid? DocumentIdOf(int runtimeId) => IsShowingLevel ? _previewScene?.DocumentIdOf(runtimeId) : null;

        private LevelViewContent _showing;
        public LevelViewContent Showing
        {
            get => _showing;
            private set
            {
                this.RaiseAndSetIfChanged(ref _showing, value);
                this.RaisePropertyChanged(nameof(IsShowingLevel));
                this.RaisePropertyChanged(nameof(IsShowingGame));
                this.RaisePropertyChanged(nameof(IsShowingNothing));
                this.RaisePropertyChanged(nameof(ShowsBoxes));
                this.RaisePropertyChanged(nameof(IsSimulating));
                TellWhatIsShown();
            }
        }

        public bool IsShowingLevel => Showing == LevelViewContent.Level;

        public bool IsShowingGame => Showing == LevelViewContent.Game;

        public bool IsShowingNothing => Showing == LevelViewContent.Nothing;

        /// <summary>What the picture is a picture of.</summary>
        public string CanvasTitle => Showing switch
        {
            LevelViewContent.Game => $"Playing {SceneCatalog.SelectedScene}",
            LevelViewContent.Level => Path.GetFileNameWithoutExtension(Level.LevelFilePath) ?? "Level",
            _ => "Picture"
        };

        public string StopText => Level.LevelFilePath == null ? "Stop" : "Back to the level";

        public string EmptyTitle => ProjectPath == null ? "No game open" : "Nothing to show yet";

        public string EmptyText => ProjectPath == null ? "Open a game or make a new one under Project."
            : Level.LevelFileOptions.Count > 0 ? "Choose a level above, or press Play to run the game."
            : "This game makes everything in its code and has no levels. Press Play to run it, or make a level with New.";

        private void TellWhatIsShown()
        {
            this.RaisePropertyChanged(nameof(CanvasTitle));
            this.RaisePropertyChanged(nameof(EmptyTitle));
            this.RaisePropertyChanged(nameof(EmptyText));
            this.RaisePropertyChanged(nameof(StopText));
        }

        private string? _waitingLevel;

        /// <summary>A level that was chosen while this one has unsaved edits, until the author says what becomes of them.</summary>
        public string? WaitingLevel
        {
            get => _waitingLevel;
            private set => this.RaiseAndSetIfChanged(ref _waitingLevel, value);
        }

        public ReactiveCommand<Unit, Unit> SaveAndSwitchCommand { get; }

        public ReactiveCommand<Unit, Unit> DropAndSwitchCommand { get; }

        public ReactiveCommand<Unit, Unit> StayCommand { get; }

        /// <summary>Opens the level that was chosen in the list, unless that would drop unsaved edits.</summary>
        public void OpenChosenLevel()
        {
            if (Level.SelectedLevelFile is not { } chosen || chosen == Level.LevelFilePath)
                return;

            if (Level.HasUnsavedChanges)
            {
                Level.SelectedLevelFile = Level.LevelFilePath;
                WaitingLevel = chosen;
                return;
            }

            OpenLevel(chosen);
        }

        /// <summary>Puts the level away when another game is opened.</summary>
        public void CloseLevel()
        {
            WaitingLevel = null;
            Showing = LevelViewContent.Nothing;
            ScenesReloading?.Invoke();
            Level.Close();
        }

        private void Switch(bool save)
        {
            if (WaitingLevel is not { } chosen)
                return;

            if (save)
            {
                Level.SaveLevelFileCommand.Execute().Subscribe(Theme.Nothing.Instance);
                if (Level.HasUnsavedChanges)
                    return;
            }

            WaitingLevel = null;
            OpenLevel(chosen);
        }

        private void OpenLevel(string path)
        {
            Level.SelectedLevelFile = path;
            Level.LoadLevelFileCommand.Execute().Subscribe(Theme.Nothing.Instance);
            // The first level of a game may be made by somebody else while the game is being played.
            if (!IsShowingGame)
                ShowLevel();
        }

        private string? _fault;

        /// <summary>What stopped the scene on show, when something did.</summary>
        public string? Fault
        {
            get => _fault;
            private set => this.RaiseAndSetIfChanged(ref _fault, value);
        }

        public void ReportFault(string fault)
        {
            Fault = fault;
            Status.Message = $"Stopped by an error: {fault}";
        }

        /// <summary>Runs the chosen scene of the game in the canvas.</summary>
        public void PlayScene()
        {
            if (SceneCatalog.SelectedType is not { } type)
                return;

            Fault = null;
            Inspector.Select(null);
            AssetEditorViewModel?.Live.HideAgentPicture();
            IsEngineRunning = true;
            Showing = LevelViewContent.Game;
            SceneSelected?.Invoke(type);
            Status.Message = $"Running {type.Name}. The keyboard goes to the game. Click something in it to see what it holds.";
        }

        /// <summary>Shows the level as it is written, standing still, so that every edit is seen at once.</summary>
        public void ShowLevel()
        {
            if (Showing != LevelViewContent.Level)
                IsEngineRunning = false;
            PreviewLevel();
        }

        /// <summary>The level's entities move as they would in the game, and go back to their places after.</summary>
        public bool IsSimulating
        {
            get => IsShowingLevel && IsEngineRunning;
            set
            {
                if (!IsShowingLevel || value == IsEngineRunning)
                    return;

                IsEngineRunning = value;
                if (!value)
                    PreviewLevel();
            }
        }

        /// <summary>The canvas came on screen, and shows what it can.</summary>
        public void OnCanvasOpened()
        {
            // Play was pressed in another view, and the canvas is only here now.
            if (Showing == LevelViewContent.Game && SceneCatalog.SelectedType is { } type)
                SceneSelected?.Invoke(type);
            else if (Showing == LevelViewContent.Level || Level.LevelFilePath != null)
                ShowLevel();
        }

        /// <summary>The canvas left the screen. A game nobody sees does not go on.</summary>
        public void OnCanvasClosed()
        {
            if (Showing != LevelViewContent.Game)
                return;

            Showing = LevelViewContent.Nothing;
            Status.Message = $"{SceneCatalog.SelectedScene} was stopped when you left it. Play starts it again.";
        }

        /// <summary>Ends the game and shows the level again, or nothing where there is none.</summary>
        public void StopGame()
        {
            Showing = LevelViewContent.Nothing;
            ScenesReloading?.Invoke();
            Status.Message = $"Stopped {SceneCatalog.SelectedScene}.";
            if (Level.LevelFilePath != null)
                ShowLevel();
        }

        public ReactiveCommand<Unit, Unit> StopGameCommand { get; }

        /// <summary>Makes an empty level beside the others and opens it.</summary>
        public ReactiveCommand<Unit, Unit> NewLevelCommand { get; }

        private void MakeLevel()
        {
            if (ProjectPath is not { } project)
                return;

            if (Level.HasUnsavedChanges)
            {
                Status.Message = "Save or undo the edits in this level before you make another.";
                return;
            }

            if (Level.Create(Path.Combine(Path.GetDirectoryName(project)!, "levels")) is { } made)
                OpenLevel(made);
        }

        public System.Collections.ObjectModel.ObservableCollection<string> AnimationNames { get; } = new();

        // What a level can draw, to choose from instead of remembering it.
        private void ListAnimations()
        {
            var names = AssetEditorViewModel.SharedAnimations.Select(animation => animation.Name).Order(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var gone in AnimationNames.Except(names).ToList())
                AnimationNames.Remove(gone);
            for (var index = 0; index < names.Count; index++)
            {
                if (index >= AnimationNames.Count || AnimationNames[index] != names[index])
                    AnimationNames.Insert(index, names[index]);
            }
        }

        private LevelDocumentScene? _previewScene;

        /// <summary>Builds a preview from the authored document and hands it to the view.</summary>
        public void PreviewLevel()
        {
            var handler = PreviewLevelRequested;
            if (handler == null)
                return;

            var projectFolder = AssetEditorViewModel?.ProjectEditor?.ProjectFolderPath;
            if (string.IsNullOrWhiteSpace(projectFolder))
            {
                Status.Message = "Open a project before previewing a level.";
                return;
            }

            var (level, documentIds) = Level.Project();

            try
            {
                level.Validate();
            }
            catch (Exception ex)
            {
                Status.Message = $"Level not previewed: {ex.Message}";
                return;
            }

            var scene = new LevelDocumentScene(
                level,
                documentIds,
                PreviewAssets(projectFolder),
                PreviewSize?.Invoke());

            Fault = null;
            _previewScene = scene;
            Showing = LevelViewContent.Level;
            handler(scene);
        }

        private (string Project, DateTime Written, int Count) _previewStamp;
        private Lazy<Assets>? _previewAssets;

        // The same pictures serve every preview until one of them is written again. An engine may
        // still draw with the ones before, so those are left to the collector.
        private Func<Assets> PreviewAssets(string projectFile)
        {
            var folder = Path.GetDirectoryName(projectFile)!;
            var files = Directory.Exists(Path.Combine(folder, "assets"))
                ? Directory.EnumerateFiles(Path.Combine(folder, "assets"), "*", SearchOption.AllDirectories) : [];
            var written = files.Append(Path.Combine(folder, "assets.json")).Select(File.GetLastWriteTimeUtc).ToList();
            var stamp = (projectFile, written.Max(), written.Count);
            if (_previewAssets == null || stamp != _previewStamp)
            {
                _previewStamp = stamp;
                _previewAssets = new Lazy<Assets>(() => new Assets("assets.json", Controls.EngineView.CreateProjectAssetSource(projectFile)));
            }

            var assets = _previewAssets;
            return () => assets.Value;
        }

        private int _framesPerSecond;

        /// <summary>How often the canvas was drawn in the last second.</summary>
        public int FramesPerSecond
        {
            get => _framesPerSecond;
            set
            {
                this.RaiseAndSetIfChanged(ref _framesPerSecond, value);
                if (ShowsFrameRate)
                    this.RaisePropertyChanged(nameof(FrameRateText));
            }
        }

        private const string FrameRateSetting = "level.frameRate";
        private bool _showsFrameRate = EditorSettings.Current.Get(FrameRateSetting) == 1;
        public bool ShowsFrameRate
        {
            get => _showsFrameRate;
            set
            {
                this.RaiseAndSetIfChanged(ref _showsFrameRate, value);
                this.RaisePropertyChanged(nameof(FrameRateText));
                EditorSettings.Current.Set(FrameRateSetting, value ? 1 : 0);
            }
        }

        public string FrameRateText => ShowsFrameRate ? $"Frame rate: {FramesPerSecond}" : "Frame rate";

        private bool _boxesInLevel = true;
        private bool _boxesInGame;

        /// <summary>
        /// Draws what things collide with. On for a level, which is made of them, and off for a game,
        /// which should look like itself.
        /// </summary>
        public bool ShowsBoxes
        {
            get => IsShowingGame ? _boxesInGame : _boxesInLevel;
            set
            {
                (_boxesInLevel, _boxesInGame) = IsShowingGame ? (_boxesInLevel, value) : (value, _boxesInGame);
                this.RaisePropertyChanged();
            }
        }

        // A pick reports a runtime id. Only the preview knows which document row produced it,
        // and a runtime-only entity produces none — the inspector then shows it read-only.
        private void SelectEntity(EntitySnapshot entity)
        {
            Inspector.Select(entity);

            var documentId = _previewScene?.DocumentIdOf(entity.Id);
            if (documentId.HasValue)
                Level.SelectByDocumentId(documentId.Value);
        }

        public bool IsPreviewingLevel => IsShowingLevel;

        private bool _isEngineRunning = true;
        public bool IsEngineRunning
        {
            get => _isEngineRunning;
            set
            {
                this.RaiseAndSetIfChanged(ref _isEngineRunning, value);
                this.RaisePropertyChanged(nameof(IsSimulating));
            }
        }

        private string? ProjectPath =>
            string.IsNullOrWhiteSpace(AssetEditorViewModel?.ProjectEditor?.ProjectFolderPath)
                ? null
                : AssetEditorViewModel.ProjectEditor.ProjectFolderPath;

        public Task EnsureScenesLoadedAsync() => SceneCatalog.EnsureScenesLoadedAsync();

        public void RefreshLevelFileOptions() => Level.RefreshLevelFileOptions();
    }
}
