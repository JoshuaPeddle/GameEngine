using GameEngine.Editor.Magic;
using GameEngine.Editor.Models;
using GameEngine.Editor.Services;
using GameEngine.Editor.Operations.Workspace;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Unit = ReactiveUI.Primitives.RxVoid;

namespace GameEngine.Editor.ViewModels
{
    public enum EditorTab
    {
        Project,
        Level,
        Code,
        Textures,
        Animations,
        Images
    }

    public class AssetEditorViewModel : ViewModelBase
    {
        public ProjectEditorViewModel ProjectEditor { get; }
        public TextureEditorViewModel TextureEditor { get; }
        public AnimationEditorViewModel AnimationEditor { get; }
        public LevelEditorViewModel LevelEditor { get; }

        public AssetEditorViewModel(IFilePickerService filePickerService)
        {
            TakeTheirAssetsCommand = ReactiveCommand.CreateFromTask(() => TryReloadAssetsAsync(evenIfUnsaved: true));
            KeepMyAssetsCommand = ReactiveCommand.CreateFromTask(KeepMyAssetsAsync);
            WatchForUnsavedAssets();

            var recent = new RecentProjectsService();
            ProjectEditor = new ProjectEditorViewModel(filePickerService, this, recent);
            TextureEditor = new TextureEditorViewModel(filePickerService, this);
            AnimationEditor = new AnimationEditorViewModel(this);
            LevelEditor = new LevelEditorViewModel(this);
            Live = new LiveProjectViewModel(this);
            Game = new GameStateViewModel(this);
            LevelEditor.SceneCatalog.DiagnosticsFound += found => Code.Problems = found;
            Game.PropertyChanged += (_, _) => this.RaisePropertyChanged(nameof(NoProblemsText));
        }

        public AssetEditorViewModel()
        {
            TakeTheirAssetsCommand = ReactiveCommand.CreateFromTask(() => TryReloadAssetsAsync(evenIfUnsaved: true));
            KeepMyAssetsCommand = ReactiveCommand.CreateFromTask(KeepMyAssetsAsync);
            WatchForUnsavedAssets();

            var recent = new RecentProjectsService();
            ProjectEditor = new ProjectEditorViewModel();
            TextureEditor = new TextureEditorViewModel();
            AnimationEditor = new AnimationEditorViewModel();
            LevelEditor = new LevelEditorViewModel(this);
            Live = new LiveProjectViewModel(this);
            Game = new GameStateViewModel(this);
            LevelEditor.SceneCatalog.DiagnosticsFound += found => Code.Problems = found;
            Game.PropertyChanged += (_, _) => this.RaisePropertyChanged(nameof(NoProblemsText));
        }

        private string? _assetsRevision;
        private string? _assetsFolder;

        public LiveProjectViewModel Live { get; }

        public GameStateViewModel Game { get; }

        public CodeWorkspaceViewModel Code { get; } = new();

        private int _selectedTab;

        /// <summary>Which of the editor's tabs is in front, in the order of <see cref="EditorTab"/>.</summary>
        public int SelectedTab
        {
            get => _selectedTab;
            set => this.RaiseAndSetIfChanged(ref _selectedTab, value);
        }

        private bool _showsProblems;

        /// <summary>The pane below shows what the last build found, and not what an assistant did.</summary>
        public bool ShowsProblems
        {
            get => _showsProblems;
            set => this.RaiseAndSetIfChanged(ref _showsProblems, value);
        }

        public void ShowProblems()
        {
            ShowsProblems = false;
            ShowsProblems = true;
        }

        public string NoProblemsText => LevelEditor.SceneCatalog.LoadProblem
            ?? LevelEditor.Fault
            ?? (LevelEditor.SceneCatalog.IsBuilt ? "The last build found no problems." : "Press Build to check the game's code.");

        /// <summary>Goes to the line a problem is on.</summary>
        public void OpenProblem(CompileDiagnostic problem)
        {
            if (problem.FilePath.Length > 0 && Code.GoTo(problem.FilePath, problem.Line))
                SelectedTab = (int)EditorTab.Code;
        }

        private string _unsavedSummary = string.Empty;

        /// <summary>What would be lost if the editor closed now, or nothing.</summary>
        public string UnsavedSummary
        {
            get => _unsavedSummary;
            private set
            {
                this.RaiseAndSetIfChanged(ref _unsavedSummary, value);
                this.RaisePropertyChanged(nameof(HasUnsavedWork));
            }
        }

        public bool HasUnsavedWork => UnsavedNames().Any();

        private bool _asksBeforeClosing;

        /// <summary>The window was asked to close while there is unsaved work, and waits for a decision.</summary>
        public bool AsksBeforeClosing
        {
            get => _asksBeforeClosing;
            set => this.RaiseAndSetIfChanged(ref _asksBeforeClosing, value);
        }

        /// <summary>
        /// Saves everything that can be. What somebody else changed meanwhile is not replaced, so
        /// there may be unsaved work left afterwards; then the place it belongs to says why.
        /// </summary>
        public async Task<bool> SaveAllAsync()
        {
            if (LevelEditor.Level.HasUnsavedChanges)
                LevelEditor.Level.SaveLevelFileCommand.Execute().Subscribe(Theme.Nothing.Instance);
            foreach (var document in Code.Unsaved)
                await document.SaveAsync();
            if (HasUnsavedAssets)
                await ProjectEditor.SaveProject();
            LookForUnsavedWork();
            return !HasUnsavedWork;
        }

        private IEnumerable<string> UnsavedNames()
        {
            if (LevelEditor.Level.HasUnsavedChanges)
                yield return Path.GetFileName(LevelEditor.Level.LevelFilePath) ?? "a level";
            foreach (var document in Code.Unsaved)
                yield return Path.GetFileName(document.FilePath);
            if (HasUnsavedAssets)
                yield return "the list of textures and animations";
        }

        public void LookForUnsavedWork()
        {
            var names = UnsavedNames().ToList();
            UnsavedSummary = names.Count switch
            {
                0 => string.Empty,
                <= 2 => $"Not saved: {string.Join(" and ", names)}",
                _ => $"Not saved: {names[0]} and {names.Count - 1} more"
            };
        }

        /// <summary>The folder that holds this game and others, as far as can be told. The samples are the editor's own.</summary>
        public string? GamesFolder => ProjectEditor.ProjectFolderPath is { Length: > 0 } project && File.Exists(project)
            && !project.StartsWith(SampleGames.FolderFor(EditorSettings.Current.Folder), StringComparison.Ordinal)
            ? Path.GetDirectoryName(Operations.Projects.GameProject.RootOf(project))
            : null;

        private bool _loadingAssets;
        private AssetCollection _savedAssets = new([], [], []);

        /// <summary>There are textures, animations or sounds here that have not been saved.</summary>
        public bool HasUnsavedAssets { get; private set; }

        private bool _assetsChangedOutside;

        /// <summary>Someone else changed the assets while there are unsaved ones here.</summary>
        public bool AssetsChangedOutside
        {
            get => _assetsChangedOutside;
            private set => this.RaiseAndSetIfChanged(ref _assetsChangedOutside, value);
        }

        private string? _assetsProblem;

        /// <summary>Why the assets on disk cannot be shown, while they cannot.</summary>
        public string? AssetsProblem
        {
            get => _assetsProblem;
            private set => this.RaiseAndSetIfChanged(ref _assetsProblem, value);
        }

        /// <summary>Drops the unsaved assets here and shows the ones on disk.</summary>
        public ReactiveCommand<Unit, Unit> TakeTheirAssetsCommand { get; }

        /// <summary>Keeps the unsaved assets here, beside whatever was added meanwhile.</summary>
        public ReactiveCommand<Unit, Unit> KeepMyAssetsCommand { get; }

        private void WatchForUnsavedAssets()
        {
            void Changed(object? sender, NotifyCollectionChangedEventArgs e) => HasUnsavedAssets |= !_loadingAssets;
            SharedTextures.CollectionChanged += Changed;
            SharedAnimations.CollectionChanged += Changed;
            SharedSounds.CollectionChanged += Changed;
        }

        public Task ReloadAssetsAsync(string projectFolder) => ReloadAssetsAsync(projectFolder, evenIfUnsaved: true);

        private async Task ReloadAssetsAsync(string projectFolder, bool evenIfUnsaved)
        {
            _assetsFolder = projectFolder;
            var revision = ManifestRevision();
            var assets = await AssetFileLoader.LoadAssetCollectionAsync(projectFolder);

            // Something may have been added here while the pictures were being read.
            if (HasUnsavedAssets && !evenIfUnsaved)
            {
                AssetsChangedOutside = true;
                return;
            }

            // Only now that they could be read: what is remembered here is what saving may replace.
            _assetsRevision = revision;
            LoadAssetCollection(assets);
        }

        /// <summary>
        /// Shows a change someone else made to the assets. Unsaved ones are never replaced: the
        /// person is told and decides, as with levels and code.
        /// </summary>
        public async Task CheckAssetsAsync()
        {
            if (_checkingAssets || AssetsChangedOutside || !AssetsChangedOnDisk() && !HasNewerPictures())
                return;

            if (HasUnsavedAssets)
                AssetsChangedOutside = true;
            else
                await TryReloadAssetsAsync(evenIfUnsaved: false);
        }

        // A picture can be drawn again without anything changing in the list that names it.
        private bool HasNewerPictures() => !HasUnsavedAssets && _savedAssets.Textures.Any(texture =>
            texture.Written != default && File.Exists(texture.Path) && File.GetLastWriteTimeUtc(texture.Path) != texture.Written);

        private bool _checkingAssets;

        private async Task TryReloadAssetsAsync(bool evenIfUnsaved)
        {
            _checkingAssets = true;
            try
            {
                await ReloadAssetsAsync(_assetsFolder!, evenIfUnsaved);
                AssetsProblem = null;
            }
            catch (Exception problem)
            {
                AssetsProblem = $"The assets were changed outside the editor and cannot be shown: {problem.Message}";
            }
            finally
            {
                _checkingAssets = false;
            }
        }

        private async Task KeepMyAssetsAsync()
        {
            AssetCollection theirs;
            var revision = ManifestRevision();
            try
            {
                theirs = await AssetFileLoader.LoadAssetCollectionAsync(_assetsFolder!);
            }
            catch (Exception problem)
            {
                AssetsProblem = $"The assets on disk cannot be read, so they cannot be kept beside yours: {problem.Message}";
                return;
            }

            // What was not there when these lists were last saved is new on their side. Where
            // both sides have a name, the one here is what the person asked to keep.
            AddNew(SharedTextures, theirs.Textures, _savedAssets.Textures, texture => texture.Name);
            AddNew(SharedAnimations, theirs.Animations, _savedAssets.Animations, animation => animation.Name);
            AddNew(SharedSounds, theirs.Sounds, _savedAssets.Sounds, sound => sound.Name);
            _assetsRevision = revision;
            AssetsChangedOutside = false;
            AssetsProblem = null;
        }

        private static void AddNew<T>(ObservableCollection<T> mine, List<T> theirs, List<T> saved, Func<T, string> name)
        {
            var known = mine.Concat(saved).Select(name).ToHashSet();
            foreach (var item in theirs.Where(item => !known.Contains(name(item))))
                mine.Add(item);
        }

        public bool AssetsChangedOnDisk() => _assetsFolder != null && ManifestRevision() != _assetsRevision;

        private string? ManifestRevision() =>
            _assetsFolder != null && AssetFileLoader.ManifestPath(_assetsFolder) is { } path ? ChangeJournal.RevisionOf(path) : null;

        public void LoadAssetCollection(AssetCollection assets)
        {
            _loadingAssets = true;
            try
            {
                Show(SharedTextures, assets.Textures, (a, b) => a.Name == b.Name && a.Path == b.Path && a.Written == b.Written);
                Show(SharedAnimations, assets.Animations, (a, b) =>
                    a.Name == b.Name && a.Texture.Name == b.Texture.Name && a.FrameCount == b.FrameCount && a.Delay == b.Delay
                    && a.Texture.Written == b.Texture.Written);
                Show(SharedSounds, assets.Sounds, (a, b) => a.Name == b.Name && a.Path == b.Path);
            }
            finally
            {
                _loadingAssets = false;
            }

            _savedAssets = new AssetCollection([.. SharedTextures], [.. SharedAnimations], [.. SharedSounds]);
            HasUnsavedAssets = false;
            AssetsChangedOutside = false;
        }

        // What stays the same stays the same object, or whatever is selected in a list is
        // deselected each time an agent adds something else to it.
        private static void Show<T>(ObservableCollection<T> shown, List<T> wanted, Func<T, T, bool> same)
        {
            var result = wanted.Select(item => shown.FirstOrDefault(old => same(old, item)) ?? item).ToList();
            for (var index = shown.Count - 1; index >= 0; index--)
            {
                if (!result.Contains(shown[index]))
                    shown.RemoveAt(index);
            }

            for (var index = 0; index < result.Count; index++)
            {
                if (index < shown.Count && ReferenceEquals(shown[index], result[index]))
                    continue;

                shown.Remove(result[index]);
                shown.Insert(index, result[index]);
            }
        }

        public ObservableCollection<Texture> SharedTextures { get; } = [];
        public ObservableCollection<Animation> SharedAnimations { get; } = [];
        public ObservableCollection<Sound> SharedSounds { get; } = [];
    }
}
