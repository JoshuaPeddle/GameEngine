using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using GameEngine.Editor.Magic;
using GameEngine.Editor.Services;
using ReactiveUI;
using ReactiveUI.Binding;
using Unit = ReactiveUI.Primitives.RxVoid;

namespace GameEngine.Editor.ViewModels
{
    public class SceneCatalogViewModel : ViewModelBase
    {
        private readonly Func<string?> _projectPath;
        private readonly EditorStatus _status;
        private readonly Action _clearEntitySelection;

        private SceneSelectionService? _sceneService;
        private SceneCompilationResult? _lastCompileResult;
        private string? _loadedProject;
        private bool _filling;

        public SceneCatalogViewModel(
            Func<string?> projectPath,
            EditorStatus status,
            Action clearEntitySelection)
        {
            _projectPath = projectPath;
            _status = status;
            _clearEntitySelection = clearEntitySelection;

            ReloadScenesCommand = ReactiveCommand.CreateFromTask(async () =>
            {
                await LoadScenesAsync(forceReload: true);
            }, this.WhenAnyValue(v => v.IsBusy).Select(busy => !busy));

            EditSceneCommand = ReactiveCommand.Create(() =>
            {
                if (_sceneService == null) return;
                if (SelectedScene == null) return;

                var scenes = _sceneService.GetScenes();
                var scene = scenes.FirstOrDefault(s => s.Name == SelectedScene);
                if (scene == null || string.IsNullOrWhiteSpace(scene.FilePath)) return;
                if (!System.IO.File.Exists(scene.FilePath)) return;

                EditRequested?.Invoke(scene.FilePath);
            });
        }

        private readonly ObservableCollection<string> _scenes = new();
        public ObservableCollection<string> Scenes => _scenes;

        private readonly ObservableCollection<CompileDiagnostic> _diagnostics = new();
        public ObservableCollection<CompileDiagnostic> Diagnostics => _diagnostics;

        private bool _hasDiagnostics;
        public bool HasDiagnostics
        {
            get => _hasDiagnostics;
            private set => this.RaiseAndSetIfChanged(ref _hasDiagnostics, value);
        }

        private string? _selectedScene;
        public string? SelectedScene
        {
            get => _selectedScene;
            set
            {
                this.RaiseAndSetIfChanged(ref _selectedScene, value);
                if (!_filling && SelectedType is { } type)
                    SceneSelected?.Invoke(type);
            }
        }

        /// <summary>The chosen scene as it was last built, or null when there is none to run.</summary>
        public Type? SelectedType => _lastCompileResult?.SceneTypes.FirstOrDefault(type => type.Name == SelectedScene);

        private DateTime _builtAt;

        /// <summary>When the scenes here were built, which tells whether the code has moved on since.</summary>
        public DateTime BuiltAt
        {
            get => _builtAt;
            private set
            {
                this.RaiseAndSetIfChanged(ref _builtAt, value);
                this.RaisePropertyChanged(nameof(IsBuilt));
            }
        }

        /// <summary>The scenes of the open project have been built, whether or not that worked.</summary>
        public bool IsBuilt => BuiltAt != default && _loadedProject == _projectPath();

        public bool HasErrors => _diagnostics.Any(problem => problem.IsError);

        private string? _loadProblem;

        /// <summary>Why the project could not be read at all, when that is so.</summary>
        public string? LoadProblem
        {
            get => _loadProblem;
            private set => this.RaiseAndSetIfChanged(ref _loadProblem, value);
        }

        private bool _isBusy;
        public bool IsBusy
        {
            get => _isBusy;
            private set => this.RaiseAndSetIfChanged(ref _isBusy, value);
        }

        public ReactiveCommand<Unit, Unit> ReloadScenesCommand { get; }
        public ReactiveCommand<Unit, Unit> EditSceneCommand { get; }

        public event Action<string>? EditRequested;
        public event Action<IReadOnlyList<CompileDiagnostic>>? DiagnosticsFound;
        public event Action<Type>? SceneSelected;
        public event Action? ScenesReloading;

        private void ShowDiagnostics(IReadOnlyList<CompileDiagnostic> diagnostics)
        {
            _diagnostics.Clear();
            foreach (var diagnostic in diagnostics.OrderByDescending(d => d.IsError))
                _diagnostics.Add(diagnostic);

            HasDiagnostics = _diagnostics.Count > 0;
            DiagnosticsFound?.Invoke(diagnostics);
            this.RaisePropertyChanged(nameof(HasErrors));
        }

        private string NoScenesMessage()
        {
            var failures = _sceneService?.WorkspaceFailures ?? [];
            return failures.Count == 0
                ? "No scenes found."
                : $"No scenes found. The project did not load cleanly: {failures[0]}";
        }

        private string WarningSuffix()
        {
            var warnings = _diagnostics.Count(d => !d.IsError);
            return warnings == 0 ? string.Empty : $", {warnings} warning{(warnings == 1 ? "" : "s")}";
        }

        public async Task EnsureScenesLoadedAsync()
        {
            if (_loadedProject != null && _loadedProject == _projectPath()) return;
            await LoadScenesAsync(forceReload: false);
        }

        public async Task LoadScenesAsync(bool forceReload)
        {
            if (IsBusy) return;
            var projectPath = _projectPath();
            if (projectPath == null) return;

            var chosen = SelectedScene;
            if (_loadedProject != projectPath)
            {
                forceReload = _loadedProject != null;
                chosen = null;
            }

            var startedAt = DateTime.UtcNow;
            try
            {
                IsBusy = true;
                LoadProblem = null;
                _loadedProject = projectPath;
                _status.Message = "Building the game's scenes...";
                if (PackageRestore.IsNeeded(projectPath))
                {
                    _status.Message = "Fetching the packages this game needs. This happens once.";
                    await PackageRestore.RunAsync(projectPath);
                    _status.Message = "Building the game's scenes...";
                }

                if (_sceneService == null || forceReload)
                {
                    if (_sceneService != null)
                    {
                        // Runtime scene Types and the preview engine both keep the collectible
                        // load context alive. Release them before asking the compiler to unload.
                        _lastCompileResult = null;
                        _clearEntitySelection();
                        ScenesReloading?.Invoke();
                        await _sceneService.DisposeAsync();
                    }

                    _sceneService = new SceneSelectionService(projectPath);
                    await _sceneService.InitializeAsync();
                }
                else
                {
                    await _sceneService.RefreshAsync();
                }

                var compile = await _sceneService.CompileAllAsync();
                _lastCompileResult = compile;

                ShowDiagnostics(_sceneService.LastDiagnostics);

                // Only building is not a wish to run anything, so choosing here is silent.
                _filling = true;
                _scenes.Clear();
                foreach (var t in compile.SceneTypes.OrderBy(t => t.Name))
                    _scenes.Add(t.Name);

                _status.Message = _scenes.Count == 0
                    ? NoScenesMessage()
                    : $"Built {_scenes.Count} {(_scenes.Count == 1 ? "scene" : "scenes")}{WarningSuffix()}.";

                SelectedScene = chosen != null && _scenes.Contains(chosen) ? chosen
                    : _scenes.FirstOrDefault(name => name == "MainScene") ?? _scenes.FirstOrDefault();
                BuiltAt = startedAt;
            }
            catch (SceneCompilationException compileFailure)
            {
                ShowDiagnostics(compileFailure.Diagnostics);
                BuiltAt = startedAt;

                var errors = _diagnostics.Count(d => d.IsError);
                _status.Message = errors == 1 ? "1 compile error." : $"{errors} compile errors.";
            }
            catch (Exception ex)
            {
                ShowDiagnostics([]);
                LoadProblem = $"The game could not be built: {ex.Message}";
                _status.Message = LoadProblem;
            }
            finally
            {
                _filling = false;
                IsBusy = false;
            }
        }
    }
}
