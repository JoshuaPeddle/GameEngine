using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Services;
using ReactiveUI;
using ReactiveUI.Binding;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System;
using System.IO;
using Unit = ReactiveUI.Primitives.RxVoid;
using System.Threading.Tasks;

namespace GameEngine.Editor.ViewModels
{
    public sealed record RecentGame(string Path)
    {
        public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);

        public string Where => Exists ? System.IO.Path.GetDirectoryName(Path) ?? string.Empty : "Not there any more";

        public bool Exists { get; } = File.Exists(Path);
    }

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

        public ObservableCollection<RecentGame> RecentGames { get; } = [];

        private string? _waitingProject;

        /// <summary>A game that was asked for while this one has unsaved work, until the author says what becomes of it.</summary>
        public string? WaitingProject
        {
            get => _waitingProject;
            private set
            {
                this.RaiseAndSetIfChanged(ref _waitingProject, value);
                this.RaisePropertyChanged(nameof(WaitingText));
            }
        }

        public string WaitingText => $"Open {Path.GetFileNameWithoutExtension(WaitingProject)}? {_parentViewModel?.UnsavedSummary}.";

        /// <summary>The finished little games on the first screen.</summary>
        public IReadOnlyList<SampleGame> Samples => SampleGames.All;

        // A sample that waits for a decision about unsaved work is played once it is open.
        private bool _playsWhenOpened;

        private bool _isPreparing;
        public bool IsPreparing
        {
            get => _isPreparing;
            private set => this.RaiseAndSetIfChanged(ref _isPreparing, value);
        }

        /// <summary>Opens the reader's own copy of a sample and runs it.</summary>
        public async Task OpenSampleAsync(SampleGame sample)
        {
            if (IsPreparing)
                return;

            IsPreparing = true;
            NewProjectStatus = string.Empty;
            _parentViewModel.LevelEditor.Status.Message = $"Preparing {sample.Title}. The first time takes a moment.";
            try
            {
                var samples = SampleGames.FolderFor(EditorSettings.Current.Folder);
                var isThere = File.Exists(ProjectCreator.ProjectPathFor(samples, sample.Key));
                var packages = isThere ? null : await EngineForGames.FindAsync(text => _parentViewModel.LevelEditor.Status.Message = text);
                var made = await SampleGames.PrepareAsync(sample, samples, packages);
                NewProjectStatus = made.Success ? string.Empty : made.Message;
                if (made.ProjectPath is not { } projectFile)
                    return;

                await OpenAsync(projectFile);
                _playsWhenOpened = WaitingProject != null;
                if (_playsWhenOpened)
                    _parentViewModel.LevelEditor.Status.Message = $"{sample.Title} opens once you have decided about your unsaved work.";
                else
                    await _parentViewModel.Game.PlayAsync();
            }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or OperationException)
            {
                NewProjectStatus = $"{sample.Title} could not be prepared: {problem.Message}";
            }
            finally
            {
                IsPreparing = false;
            }
        }

        public ReactiveCommand<Unit, Unit> SaveAndOpenCommand { get; }

        public ReactiveCommand<Unit, Unit> DropAndOpenCommand { get; }

        public ReactiveCommand<Unit, Unit> StayCommand { get; }

        public ProjectEditorViewModel(IFilePickerService filePickerService,
                                      AssetEditorViewModel parentViewModel,
                                      IRecentProjectsService? recentProjectsService = null)
        {
            _filePickerService = filePickerService;
            _parentViewModel = parentViewModel;
            _recentProjectsService = recentProjectsService ?? new RecentProjectsService();

            OpenProjectCommand = ReactiveCommand.CreateFromTask(OpenProject);
            SaveProjectCommand = ReactiveCommand.CreateFromTask(SaveProject);
            SaveAndOpenCommand = ReactiveCommand.CreateFromTask(SaveAndOpenAsync);
            DropAndOpenCommand = ReactiveCommand.CreateFromTask(DropAndOpenAsync);
            StayCommand = ReactiveCommand.Create(() => { WaitingProject = null; });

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
            RecentGames.Clear();
            foreach (var p in _recentProjectsService.Load())
            {
                RecentProjects.Add(p);
                RecentGames.Add(new RecentGame(p));
            }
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
                this.RaisePropertyChanged(nameof(ShownName));
                this.RaisePropertyChanged(nameof(HasProject));
                this.RaisePropertyChanged(nameof(ProjectFolder));
            }
        }

        private string _projectFolderPath = string.Empty;

        public string? ProjectName => Path.GetFileName(ProjectFolderPath)?.Replace(".csproj", "");

        public bool HasProject => ProjectFolderPath.Length > 0;

        public string? ProjectFolder => Path.GetDirectoryName(ProjectFolderPath);

        /// <summary>The game's name, or the editor's own while no game is open.</summary>
        public string ShownName => HasProject ? ProjectName! : Product.Name;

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
            if (_filePickerService == null || IsPreparing) return;

            var folder = await _filePickerService.PromptForFolderPath();
            if (folder == null) return;

            IsPreparing = true;
            try
            {
                NewProjectStatus = $"Creating {NewProjectName}...";
                var packages = await EngineForGames.FindAsync(text => NewProjectStatus = text);
                NewProjectStatus = $"Creating {NewProjectName}...";
                var result = await ProjectCreator.CreateAsync(folder, NewProjectName, packages);
                NewProjectStatus = result.Message;
                if (result.Success && result.ProjectPath != null)
                    await OpenAsync(result.ProjectPath);
            }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or OperationException)
            {
                NewProjectStatus = $"{NewProjectName} could not be made: {problem.Message}";
            }
            finally
            {
                IsPreparing = false;
            }
        }

        public async Task OpenProject()
        {
            if (_filePickerService == null) return;
            var filePath = await _filePickerService.PromptForProjectPath();
            if (filePath != null)
                await OpenAsync(filePath);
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

            await OpenAsync(SelectedRecentProject);
        }

        /// <summary>Opens a game, unless that would drop unsaved work in this one.</summary>
        public async Task OpenAsync(string projectFile)
        {
            _playsWhenOpened = false;
            _parentViewModel.LookForUnsavedWork();
            if (_parentViewModel.HasUnsavedWork)
            {
                WaitingProject = projectFile;
                _parentViewModel.SelectedTab = (int)EditorTab.Project;
                return;
            }

            await LoadProjectInternal(projectFile);
            AddRecent(projectFile);
            _parentViewModel.SelectedTab = (int)EditorTab.Level;
        }

        private async Task SaveAndOpenAsync()
        {
            // What could not be saved keeps this game open, and its place says why.
            if (await _parentViewModel.SaveAllAsync())
                await DropAndOpenAsync();
            else
                WaitingProject = null;
        }

        private async Task DropAndOpenAsync()
        {
            if (WaitingProject is not { } projectFile)
                return;

            WaitingProject = null;
            await LoadProjectInternal(projectFile);
            AddRecent(projectFile);
            _parentViewModel.SelectedTab = (int)EditorTab.Level;
            if (_playsWhenOpened)
                await _parentViewModel.Game.PlayAsync();
        }

        private async Task LoadProjectInternal(string filePath)
        {
            var projectFolder = Path.GetDirectoryName(filePath);
            if (projectFolder == null) return;
            // Before the new path is known, so that nothing of the old game is shown under its name.
            _parentViewModel.LevelEditor.CloseLevel();
            ProjectFolderPath = filePath;
            await _parentViewModel.ReloadAssetsAsync(projectFolder);
            _parentViewModel.Live.Open(filePath);
            _parentViewModel.Code.ShowStart();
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
