using AvaloniaEdit.Utils;
using GameEngine.Editor.Models;
using GameEngine.Editor.Services;
using GameEngine.Editor.Operations.Workspace;
using ReactiveUI;
using System.Collections.ObjectModel;
using System.Threading.Tasks;

namespace GameEngine.Editor.ViewModels
{
    public enum EditorTab
    {
        Project,
        Textures,
        Animations,
        Level,
        Code,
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
            var recent = new RecentProjectsService();
            ProjectEditor = new ProjectEditorViewModel(filePickerService, this, recent);
            TextureEditor = new TextureEditorViewModel(filePickerService, this);
            AnimationEditor = new AnimationEditorViewModel(this);
            LevelEditor = new LevelEditorViewModel(this);
            Live = new LiveProjectViewModel(this);
        }

        public AssetEditorViewModel()
        {
            var recent = new RecentProjectsService();
            ProjectEditor = new ProjectEditorViewModel();
            TextureEditor = new TextureEditorViewModel();
            AnimationEditor = new AnimationEditorViewModel();
            LevelEditor = new LevelEditorViewModel(this);
            Live = new LiveProjectViewModel(this);
        }

        private string? _assetsRevision;
        private string? _assetsFolder;

        public LiveProjectViewModel Live { get; }

        public CodeWorkspaceViewModel Code { get; } = new();

        private int _selectedTab;

        /// <summary>Which of the editor's tabs is in front, in the order of <see cref="EditorTab"/>.</summary>
        public int SelectedTab
        {
            get => _selectedTab;
            set => this.RaiseAndSetIfChanged(ref _selectedTab, value);
        }

        public async Task ReloadAssetsAsync(string projectFolder)
        {
            RememberAssets(projectFolder);
            LoadAssetCollection(await AssetFileLoader.LoadAssetCollectionAsync(projectFolder));
        }

        public void RememberAssets(string? projectFolder)
        {
            _assetsFolder = projectFolder;
            _assetsRevision = ManifestRevision();
        }

        public bool AssetsChangedOnDisk() => _assetsFolder != null && ManifestRevision() != _assetsRevision;

        private string? ManifestRevision() =>
            _assetsFolder != null && AssetFileLoader.ManifestPath(_assetsFolder) is { } path ? ChangeJournal.RevisionOf(path) : null;

        public void LoadAssetCollection(AssetCollection assetColleciton)
        {
            SharedTextures.Clear();
            SharedTextures.AddRange(assetColleciton.Textures);
            SharedAnimations.Clear();
            SharedAnimations.AddRange(assetColleciton.Animations);
            SharedSounds.Clear();
            SharedSounds.AddRange(assetColleciton.Sounds);
        }

        public ObservableCollection<Texture> SharedTextures { get; } = [];
        public ObservableCollection<Animation> SharedAnimations { get; } = [];
        public ObservableCollection<Sound> SharedSounds { get; } = [];
    }
}
