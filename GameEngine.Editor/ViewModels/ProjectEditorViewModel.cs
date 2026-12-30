using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Services;
using ReactiveUI;
using ReactiveUI.Binding;
using System.Collections.ObjectModel;
using System;
using System.IO;
using Unit = ReactiveUI.Primitives.RxVoid;
using System.Threading.Tasks;

namespace GameEngine.Editor.ViewModels
{
    public class ProjectEditorViewModel : ViewModelBase
    {
        public ReactiveCommand<Unit, Unit> OpenProjectCommand { get; }
        public ReactiveCommand<Unit, Unit> SaveProjectCommand { get; }
        public ReactiveCommand<Unit, Unit> OpenSelectedRecentProjectCommand { get; }
        public ReactiveCommand<Unit, Unit> NewProjectCommand { get; }

        private readonly IFilePickerService _filePickerService;
        private readonly AssetEditorViewModel _parentViewModel;
        private readonly IRecentProjectsService _recentProjectsService;

        public ObservableCollection<string> RecentProjects { get; } = [];

        public ProjectEditorViewModel(IFilePickerService filePickerService,
                                      AssetEditorViewModel parentViewModel,
                                      IRecentProjectsService? recentProjectsService = null)
        {
            _filePickerService = filePickerService;
            _parentViewModel = parentViewModel;
            _recentProjectsService = recentProjectsService ?? new RecentProjectsService();

            OpenProjectCommand = ReactiveCommand.CreateFromTask(OpenProject);
            SaveProjectCommand = ReactiveCommand.CreateFromTask(SaveProject);

            var canOpenRecent = this.WhenAnyValue(vm => vm.SelectedRecentProject,
                                                  p => !string.IsNullOrWhiteSpace(p));
            OpenSelectedRecentProjectCommand = ReactiveCommand.CreateFromTask(OpenSelectedRecentProject, canOpenRecent);

            var canCreate = this.WhenAnyValue(vm => vm.NewProjectName,
                                              name => ProjectCreator.Validate(name) == null);
            NewProjectCommand = ReactiveCommand.CreateFromTask(NewProject, canCreate);

            LoadRecentProjects();
        }

        public ProjectEditorViewModel() : this(null!, null!)
        {
            ProjectFolderPath = "path/to/project.csproj";
        }

        private void LoadRecentProjects()
        {
            RecentProjects.Clear();
            foreach (var p in _recentProjectsService.Load())
                RecentProjects.Add(p);
        }

        private void AddRecent(string path)
        {
            _recentProjectsService.Add(path);
            LoadRecentProjects();
        }

        public string ProjectFolderPath
        {
            get => _projectFolderPath;
            set
            {
                this.RaiseAndSetIfChanged(ref _projectFolderPath, value);
                this.RaisePropertyChanged(nameof(ProjectName));
            }
        }

        private string _projectFolderPath = string.Empty;

        public string? ProjectName => Path.GetFileName(ProjectFolderPath)?.Replace(".csproj", "");

        private string? _selectedRecentProject;
        public string? SelectedRecentProject
        {
            get => _selectedRecentProject;
            set => this.RaiseAndSetIfChanged(ref _selectedRecentProject, value);
        }

        private string _newProjectName = "MyGame";
        public string NewProjectName
        {
            get => _newProjectName;
            set => this.RaiseAndSetIfChanged(ref _newProjectName, value);
        }

        private string _newProjectStatus = string.Empty;
        public string NewProjectStatus
        {
            get => _newProjectStatus;
            private set => this.RaiseAndSetIfChanged(ref _newProjectStatus, value);
        }

        // Creates a game from the dotnet new template and opens it, so the editor's starting
        // point is a project the user owns rather than one they had to find.
        public async Task NewProject()
        {
            if (_filePickerService == null) return;

            var folder = await _filePickerService.PromptForFolderPath();
            if (folder == null) return;

            NewProjectStatus = $"Creating {NewProjectName}...";
            var result = await ProjectCreator.CreateAsync(folder, NewProjectName, EnginePackages.Find(null));
            NewProjectStatus = result.Message;

            if (!result.Success || result.ProjectPath == null) return;

            await LoadProjectInternal(result.ProjectPath);
            AddRecent(result.ProjectPath);
        }

        public async Task OpenProject()
        {
            if (_filePickerService == null) return;
            var filePath = await _filePickerService.PromptForProjectPath();
            if (filePath != null)
            {
                await LoadProjectInternal(filePath);
                AddRecent(filePath);
            }
        }

        private async Task OpenSelectedRecentProject()
        {
            if (string.IsNullOrWhiteSpace(SelectedRecentProject))
                return;

            if (!File.Exists(SelectedRecentProject))
            {
                // Remove stale entry
                RecentProjects.Remove(SelectedRecentProject);
                return;
            }

            await LoadProjectInternal(SelectedRecentProject);
            AddRecent(SelectedRecentProject);
        }

        private async Task LoadProjectInternal(string filePath)
        {
            ProjectFolderPath = filePath;
            var projectFolder = Path.GetDirectoryName(ProjectFolderPath);
            if (projectFolder == null) return;
            await _parentViewModel.ReloadAssetsAsync(projectFolder);
            _parentViewModel.Live.Open(filePath);
        }

        public async Task SaveProject()
        {
            if (Path.GetDirectoryName(ProjectFolderPath) is not { Length: > 0 } projectFolder)
                return;

            // Checked here as well as while watching, because the file may have changed since.
            await _parentViewModel.CheckAssetsAsync();
            if (_parentViewModel.AssetsChangedOutside || _parentViewModel.AssetsChangedOnDisk())
            {
                NewProjectStatus = _parentViewModel.AssetsProblem
                    ?? "Not saved: the assets were changed outside the editor. Take that version, or keep yours and save again.";
                return;
            }

            try
            {
                using (_parentViewModel.Live.LockFiles())
                {
                    if (_parentViewModel.AssetsChangedOnDisk())
                        throw new OperationException("the assets were changed outside the editor just now.");

                    await AssetFileWriter.WriteAssetFilesAsync(projectFolder, new AssetCollection(
                        [.. _parentViewModel.SharedTextures], [.. _parentViewModel.SharedAnimations], [.. _parentViewModel.SharedSounds]));
                }

                // Writing releases the pictures that were on show, so they are read again.
                await _parentViewModel.ReloadAssetsAsync(projectFolder);
                NewProjectStatus = "Project saved.";
            }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or OperationException)
            {
                NewProjectStatus = $"Not saved: {problem.Message}";
            }
        }
    }
}
