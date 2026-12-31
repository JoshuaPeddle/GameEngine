using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using GameEngine.Core;
using GameEngine.Core.Components;
using GameEngine.Core.Utils;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Workspace;
using ReactiveUI;
using ReactiveUI.Binding;
using Unit = ReactiveUI.Primitives.RxVoid;

namespace GameEngine.Editor.ViewModels
{
    public class LevelDocumentViewModel : ViewModelBase
    {
        // Generated from the vocabulary the loader enforces, so the editor cannot offer a type
        // the engine does not know or omit one it does.
        public static readonly string[] ComponentTypes = ComponentSchemas.KnownTypes.ToArray();

        private readonly Func<string?> _projectPath;
        private readonly EditorStatus _status;

        private LevelFile? _levelFile;
        private string? _loadedRevision;
        private DateTime _loadedWriteTime;

        public EditHistory History { get; } = new();

        /// <summary>Raised whenever the authored document changes, however it changed.</summary>
        public event Action? DocumentChanged;

        public LevelDocumentViewModel(Func<string?> projectPath, EditorStatus status)
        {
            _projectPath = projectPath;
            _status = status;

            LoadLevelFileCommand = ReactiveCommand.CreateFromTask(LoadLevelFileAsync);
            SaveLevelFileCommand = ReactiveCommand.Create((Action)SaveLevelFile);
            AddEntityCommand = ReactiveCommand.Create((Action)AddEntity);

            var canModifyEntity = this.WhenAnyValue(vm => vm.SelectedLevelEntity).Select(e => e != null);
            var canModifyComponent = this.WhenAnyValue(vm => vm.SelectedLevelComponent).Select(c => c != null);

            RemoveEntityCommand = ReactiveCommand.Create((Action)RemoveEntity, canModifyEntity);
            AddComponentCommand = ReactiveCommand.Create((Action)AddComponent, canModifyEntity);
            RemoveComponentCommand = ReactiveCommand.Create((Action)RemoveComponent, canModifyComponent);

            TakeTheirsCommand = ReactiveCommand.Create(() => { ReloadFromDisk(); });
            KeepMineCommand = ReactiveCommand.Create(KeepMine);

            UndoCommand = ReactiveCommand.Create((Action)Undo);
            RedoCommand = ReactiveCommand.Create((Action)Redo);

            History.Changed += OnHistoryChanged;
            History.Edited += () => DocumentChanged?.Invoke();
            LevelEntities.CollectionChanged += (_, args) =>
            {
                foreach (var added in args.NewItems?.Cast<LevelEntityViewModel>() ?? [])
                    Watch(added);
            };
        }

        private void OnHistoryChanged()
        {
            this.RaisePropertyChanged(nameof(CanUndo));
            this.RaisePropertyChanged(nameof(CanRedo));
            this.RaisePropertyChanged(nameof(HasUnsavedChanges));
            this.RaisePropertyChanged(nameof(UnsavedChangesSummary));
        }

        public bool CanUndo => History.CanUndo;

        public bool CanRedo => History.CanRedo;

        public bool HasUnsavedChanges => !History.IsClean;

        public string UnsavedChangesSummary => HasUnsavedChanges
            ? $"Unsaved changes ({Math.Abs(History.Depth)})"
            : "No unsaved changes";

        public ReactiveCommand<Unit, Unit> UndoCommand { get; }

        /// <summary>Drops the unsaved edits here and shows the level as it is on disk.</summary>
        public ReactiveCommand<Unit, Unit> TakeTheirsCommand { get; }

        /// <summary>Lets the next save replace what someone else wrote.</summary>
        public ReactiveCommand<Unit, Unit> KeepMineCommand { get; }

        public ReactiveCommand<Unit, Unit> RedoCommand { get; }

        private void Undo() => History.Undo();

        private void Redo() => History.Redo();

        // Every component in the document reports its own edits here, so a value typed into the
        // inspector is as undoable as adding an entity.
        private void Watch(LevelEntityViewModel entity)
        {
            entity.Renamed -= OnEntityRenamed;
            entity.Renamed += OnEntityRenamed;
            foreach (var component in entity.Components)
                Watch(component);

            entity.Components.CollectionChanged += (_, args) =>
            {
                foreach (var added in args.NewItems?.Cast<LevelComponentViewModel>() ?? [])
                    Watch(added);
            };
        }

        // Typed straight into the list, so it is as unsaved, and as undoable, as any other edit.
        private void OnEntityRenamed(LevelEntityViewModel entity, string before)
        {
            if (!History.IsReplaying)
                History.Do(new RenameEntityEdit(entity, before, entity.Tag));
        }

        private void Watch(LevelComponentViewModel component)
        {
            component.Edited -= OnComponentEdited;
            component.Edited += OnComponentEdited;
        }

        private void OnComponentEdited(LevelComponentViewModel component, ComponentState before)
        {
            if (History.IsReplaying)
                return;

            History.Do(new EditComponentEdit(component, before, component.State));
        }

        private string? _levelFilePath;
        public string? LevelFilePath
        {
            get => _levelFilePath;
            private set => this.RaiseAndSetIfChanged(ref _levelFilePath, value);
        }

        private readonly ObservableCollection<string> _levelFileOptions = new();
        public ObservableCollection<string> LevelFileOptions => _levelFileOptions;

        private string? _selectedLevelFile;
        public string? SelectedLevelFile
        {
            get => _selectedLevelFile;
            set => this.RaiseAndSetIfChanged(ref _selectedLevelFile, value);
        }

        public ObservableCollection<LevelEntityViewModel> LevelEntities { get; } = new();

        private LevelEntityViewModel? _selectedLevelEntity;
        public LevelEntityViewModel? SelectedLevelEntity
        {
            get => _selectedLevelEntity;
            set => this.RaiseAndSetIfChanged(ref _selectedLevelEntity, value);
        }

        private LevelComponentViewModel? _selectedLevelComponent;
        public LevelComponentViewModel? SelectedLevelComponent
        {
            get => _selectedLevelComponent;
            set => this.RaiseAndSetIfChanged(ref _selectedLevelComponent, value);
        }

        public ReactiveCommand<Unit, Unit> LoadLevelFileCommand { get; }
        public ReactiveCommand<Unit, Unit> SaveLevelFileCommand { get; }
        public ReactiveCommand<Unit, Unit> AddEntityCommand { get; }
        public ReactiveCommand<Unit, Unit> RemoveEntityCommand { get; }
        public ReactiveCommand<Unit, Unit> AddComponentCommand { get; }
        public ReactiveCommand<Unit, Unit> RemoveComponentCommand { get; }

        /// <summary>
        /// Brings the list of level files up to date. Files that stay are not touched, because a list
        /// that is emptied and filled again takes the choice of whoever shows it away.
        /// </summary>
        public void RefreshLevelFileOptions()
        {
            var folder = _projectPath() is { } project ? Path.Combine(Path.GetDirectoryName(project) ?? string.Empty, "levels") : null;
            var found = folder != null && Directory.Exists(folder)
                ? Directory.GetFiles(folder, "*.json").OrderBy(Path.GetFileName).ToList()
                : [];

            foreach (var gone in _levelFileOptions.Except(found).ToList())
                _levelFileOptions.Remove(gone);
            for (var index = 0; index < found.Count; index++)
            {
                if (index >= _levelFileOptions.Count || _levelFileOptions[index] != found[index])
                    _levelFileOptions.Insert(index, found[index]);
            }

            if (SelectedLevelFile == null || !found.Contains(SelectedLevelFile))
                SelectedLevelFile = found.FirstOrDefault();
        }

        private async Task LoadLevelFileAsync()
        {
            if (_projectPath() == null) return;
            try
            {
                var selectedAtClick = SelectedLevelFile;
                RefreshLevelFileOptions();
                var levelFile = (!string.IsNullOrWhiteSpace(selectedAtClick) && File.Exists(selectedAtClick))
                    ? selectedAtClick
                    : SelectedLevelFile;
                if (string.IsNullOrWhiteSpace(levelFile) || !File.Exists(levelFile))
                {
                    _status.Message = "Select a level file to load.";
                    return;
                }

                var lf = ReadFromDisk(levelFile);
                _levelFile = lf;
                LevelFilePath = levelFile;

                LevelEntities.Clear();
                foreach (var entity in lf.Entities)
                    LevelEntities.Add(ToViewModel(entity));
                SelectedLevelEntity = LevelEntities.FirstOrDefault();
                History.Clear();
                _status.Message = "Level loaded.";
            }
            catch (Exception ex)
            {
                _status.Message = $"Failed to load level: {ex.Message}";
            }
            await Task.CompletedTask;
        }

        /// <summary>Writes an empty level under the next free name. Returns its path, or null when that did not work.</summary>
        public string? Create(string folder)
        {
            var number = 1;
            while (File.Exists(Path.Combine(folder, $"level{number}.json")))
                number++;

            var path = Path.Combine(folder, $"level{number}.json");
            try
            {
                using var held = LockFiles?.Invoke();
                Directory.CreateDirectory(folder);
                new LevelFile { Metadata = new LevelMetadata { Name = $"Level {number}" } }.SaveToFile(path);
            }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or OperationException)
            {
                _status.Message = $"The level was not made: {problem.Message}";
                return null;
            }

            RefreshLevelFileOptions();
            Saved?.Invoke(path);
            return path;
        }

        /// <summary>Forgets the level that is open, with whatever was not saved in it.</summary>
        public void Close()
        {
            _levelFile = null;
            _loadedRevision = null;
            LevelFilePath = null;
            SelectedLevelFile = null;
            _levelFileOptions.Clear();
            SelectedLevelEntity = null;
            LevelEntities.Clear();
            ChangedOnDisk = false;
            History.Clear();
        }

        private static LevelEntityViewModel ToViewModel(EntityData entity)
        {
            var viewModel = new LevelEntityViewModel { Tag = entity.Tag };
            foreach (var component in entity.Components)
                viewModel.Components.Add(new LevelComponentViewModel { Type = component.Type, RawJson = component.Data.GetRawText() });
            return viewModel;
        }

        private LevelFile ReadFromDisk(string path)
        {
            var writeTime = File.GetLastWriteTimeUtc(path);
            var bytes = File.ReadAllBytes(path);
            var level = LevelFile.LoadFromJson(Encoding.UTF8.GetString(bytes));
            _loadedRevision = ChangeJournal.RevisionOf(bytes);
            _loadedWriteTime = writeTime;
            ChangedOnDisk = false;
            return level;
        }

        private bool _changedOnDisk;

        /// <summary>Someone else saved this level while there were unsaved edits here.</summary>
        public bool ChangedOnDisk
        {
            get => _changedOnDisk;
            private set => this.RaiseAndSetIfChanged(ref _changedOnDisk, value);
        }

        /// <summary>
        /// Looks whether the open level was changed by someone else, and shows the change in
        /// place. Unsaved edits are never replaced: the author is told and decides.
        /// </summary>
        public bool CheckDisk()
        {
            if (LevelFilePath == null || !File.Exists(LevelFilePath))
                return false;

            var writeTime = File.GetLastWriteTimeUtc(LevelFilePath);
            if (writeTime == _loadedWriteTime || DiskRevision() == _loadedRevision)
                return false;

            if (!HasUnsavedChanges)
                return ReloadFromDisk();

            _loadedWriteTime = writeTime;
            ChangedOnDisk = true;
            _status.Message = "This level was changed outside the editor while you have unsaved edits.";
            return false;
        }

        private string? DiskRevision() => LevelFilePath == null ? null : ChangeJournal.RevisionOf(LevelFilePath);

        private bool ReloadFromDisk()
        {
            if (LevelFilePath == null)
                return false;

            LevelFile level;
            try
            {
                level = ReadFromDisk(LevelFilePath);
            }
            catch (Exception ex)
            {
                _status.Message = $"The level changed on disk but cannot be read: {ex.Message}";
                return false;
            }

            _levelFile = level;
            var before = LevelEntities.ToArray();
            var after = Match(before, level.Entities);
            var changed = after.Except(before).ToArray();
            var selected = SelectedLevelEntity == null ? -1 : LevelEntities.IndexOf(SelectedLevelEntity);

            if (changed.Length > 0 || after.Length != before.Length)
                History.Do(new ReplaceEntitiesEdit(LevelEntities, before, after));
            History.MarkClean();

            foreach (var entity in changed)
                entity.MarkChanged(DateTime.UtcNow);

            if (SelectedLevelEntity == null || !LevelEntities.Contains(SelectedLevelEntity))
                SelectedLevelEntity = selected >= 0 && selected < LevelEntities.Count ? LevelEntities[selected] : LevelEntities.FirstOrDefault();

            var removed = before.Except(after).Count() - changed.Length;
            _status.Message = changed.Length > 0 ? $"Updated {changed.Length} {(changed.Length == 1 ? "entity" : "entities")} changed outside the editor."
                : removed > 0 ? $"Removed {removed} {(removed == 1 ? "entity" : "entities")}, as changed outside the editor."
                : "The level was changed outside the editor.";
            HighlightsChanged?.Invoke();
            return true;
        }

        /// <summary>Raised when an entity starts or stops being highlighted.</summary>
        public event Action? HighlightsChanged;

        public IReadOnlyList<Guid> HighlightedIds =>
            LevelEntities.Where(entity => entity.RecentlyChanged).Select(entity => entity.DocumentId).ToList();

        public void ExpireHighlights(DateTime before)
        {
            var expired = false;
            foreach (var entity in LevelEntities)
                expired |= entity.ExpireChange(before);

            if (expired)
                HighlightsChanged?.Invoke();
        }

        // Entities that are the same as before keep their view model, and with it their
        // identity, selection and place in the undo history. What is left over is the change.
        private static LevelEntityViewModel[] Match(LevelEntityViewModel[] before, IReadOnlyList<EntityData> wanted)
        {
            var available = before.GroupBy(ContentOf).ToDictionary(group => group.Key, group => new Queue<LevelEntityViewModel>(group));
            return wanted.Select(entity => available.TryGetValue(ContentOf(entity), out var same) && same.Count > 0 ? same.Dequeue() : ToViewModel(entity)).ToArray();
        }

        private static string ContentOf(LevelEntityViewModel entity) =>
            entity.Tag + "\n" + string.Join("\n", entity.Components.Select(ContentOf));

        private static string ContentOf(EntityData entity) =>
            entity.Tag + "\n" + string.Join("\n", entity.Components.Select(component => JsonSerializer.Serialize(component.Data)));

        private static string ContentOf(LevelComponentViewModel component)
        {
            if (component.LastCompared is not { } known || known.RawJson != component.RawJson)
                component.LastCompared = known = (component.RawJson, Compact(component.RawJson));
            return known.Content;
        }

        private static string Compact(string json)
        {
            try
            {
                using var document = JsonDocument.Parse(json);
                return JsonSerializer.Serialize(document.RootElement);
            }
            catch (JsonException)
            {
                return json;
            }
        }

        /// <summary>Highlights what differs from an earlier version, for a level that was not open to see it change.</summary>
        public void HighlightChangesSince(byte[]? earlier)
        {
            List<string> known = [];
            try
            {
                if (earlier != null)
                    known = [.. LevelFile.LoadFromJson(Encoding.UTF8.GetString(earlier)).Entities.Select(ContentOf)];
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException)
            {
                return;
            }

            foreach (var entity in LevelEntities.Where(entity => !known.Remove(ContentOf(entity))))
                entity.MarkChanged(DateTime.UtcNow);
            HighlightsChanged?.Invoke();
        }

        private void KeepMine()
        {
            _loadedRevision = DiskRevision();
            ChangedOnDisk = false;
            _status.Message = "Your version is kept. Save the level to replace the one on disk.";
        }

        /// <summary>Opens a level by path, unless that would drop unsaved edits.</summary>
        public bool TryOpen(string path)
        {
            if (LevelFilePath == path)
                return true;
            if (HasUnsavedChanges || !File.Exists(path))
                return false;

            SelectedLevelFile = path;
            LoadLevelFileCommand.Execute().Subscribe();
            return LevelFilePath == path;
        }

        /// <summary>Keeps everyone else from writing the project's files while a level is saved.</summary>
        public Func<IDisposable>? LockFiles { get; set; }

        /// <summary>Raised after the level was written, with its path.</summary>
        public event Action<string>? Saved;

        // The document on disk and the document in memory are both replaced only once a
        // complete, validated candidate has been written, so a rejected save costs the author
        // neither their file nor their unsaved edits.
        private void SaveLevelFile()
        {
            if (_levelFile == null || LevelFilePath == null) return;

            IDisposable? held = null;
            try
            {
                held = LockFiles?.Invoke();
                SaveLevelFileWhileLocked();
            }
            catch (OperationException problem)
            {
                _status.Message = $"Level not saved: {problem.Message}";
            }
            finally
            {
                held?.Dispose();
            }
        }

        private void SaveLevelFileWhileLocked()
        {
            if (_levelFile == null || LevelFilePath == null) return;

            // Checked here as well as while watching, because the file may have changed since.
            if (File.Exists(LevelFilePath) && DiskRevision() != _loadedRevision)
            {
                ChangedOnDisk = true;
                _status.Message = "Level not saved: it was changed outside the editor. Take that version, or keep yours and save again.";
                return;
            }

            LevelFile candidate;
            try
            {
                candidate = BuildCandidateDocument(_levelFile);
                candidate.Validate();
            }
            catch (Exception ex)
            {
                _status.Message = $"Level not saved: {ex.Message}";
                return;
            }

            try
            {
                candidate.SaveToFile(LevelFilePath);
            }
            catch (Exception ex)
            {
                _status.Message = $"Failed to save level: {ex.Message}";
                return;
            }

            _levelFile = candidate;
            _loadedRevision = DiskRevision();
            _loadedWriteTime = File.GetLastWriteTimeUtc(LevelFilePath);
            History.MarkClean();
            _status.Message = "Level saved.";
            Saved?.Invoke(LevelFilePath);
        }

        /// <summary>
        /// The authored document as the engine would read it, with the document identity of
        /// each entry alongside. Both the preview and the file are built from this, which is
        /// what keeps what an author sees and what they save the same thing.
        /// </summary>
        public (LevelFile Level, IReadOnlyList<Guid> DocumentIds) Project()
        {
            var candidate = BuildCandidateDocument(_levelFile ?? new LevelFile());
            var identities = LevelEntities.Select(entity => entity.DocumentId).ToList();
            return (candidate, identities);
        }

        public LevelEntityViewModel? FindByDocumentId(Guid documentId) =>
            LevelEntities.FirstOrDefault(entity => entity.DocumentId == documentId);

        public bool SelectByDocumentId(Guid documentId)
        {
            var entity = FindByDocumentId(documentId);
            if (entity == null)
                return false;

            SelectedLevelEntity = entity;
            SelectedLevelComponent = entity.Components.FirstOrDefault();
            return true;
        }

        private LevelFile BuildCandidateDocument(LevelFile current)
        {
            var candidate = new LevelFile
            {
                Schema = current.Schema,
                Metadata = current.Metadata
            };

            for (var entityIndex = 0; entityIndex < LevelEntities.Count; entityIndex++)
            {
                var evm = LevelEntities[entityIndex];
                var entityData = new EntityData { Tag = evm.Tag };

                for (var componentIndex = 0; componentIndex < evm.Components.Count; componentIndex++)
                {
                    entityData.Components.Add(
                        ReadComponent(evm.Components[componentIndex], evm.Tag, entityIndex, componentIndex));
                }

                candidate.Entities.Add(entityData);
            }

            return candidate;
        }

        private static ComponentData ReadComponent(
            LevelComponentViewModel component, string entityTag, int entityIndex, int componentIndex)
        {
            // Of a thousand entities an edit changes one, and reading the others again is most of the work.
            if (component.LastRead is { } known && known.State == component.State)
                return known.Data;

            var location = LevelFile.Where(entityTag, entityIndex, componentIndex);

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(component.RawJson);
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"{location} is not valid JSON: {ex.Message}", ex);
            }

            using (document)
            {
                var root = document.RootElement;
                var type = component.Type;

                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("type", out var typeProperty))
                {
                    if (typeProperty.ValueKind != JsonValueKind.String)
                        throw new InvalidDataException($"{location} has a non-string \"type\".");

                    type = typeProperty.GetString();
                }

                if (string.IsNullOrWhiteSpace(type))
                    throw new InvalidDataException($"{location} has no component type.");

                var data = new ComponentData { Type = type, Data = root.Clone() };
                component.LastRead = (component.State, data);
                return data;
            }
        }

        private void AddEntity()
        {
            var baseTag = "entity";
            int i = 1;
            while (LevelEntities.Any(e => e.Tag == baseTag + i)) i++;
            var newEntity = new LevelEntityViewModel { Tag = baseTag + i };

            History.Do(new AddEntityEdit(LevelEntities, newEntity, LevelEntities.Count));
            SelectedLevelEntity = newEntity;
        }

        /// <summary>Places a new entity at a world position, which is what a viewport click does.</summary>
        public LevelEntityViewModel PlaceEntity(string tag, Vec2 position)
        {
            var entity = new LevelEntityViewModel { Tag = tag };
            var transform = new LevelComponentViewModel();
            transform.ApplyTypeWithDefaults("CTransform");
            transform.PosX = position.X;
            transform.PosY = position.Y;
            entity.Components.Add(transform);

            History.Do(new AddEntityEdit(LevelEntities, entity, LevelEntities.Count));
            SelectedLevelEntity = entity;
            SelectedLevelComponent = transform;
            return entity;
        }

        private void RemoveEntity()
        {
            if (SelectedLevelEntity == null) return;
            var idx = LevelEntities.IndexOf(SelectedLevelEntity);
            History.Do(new RemoveEntityEdit(LevelEntities, SelectedLevelEntity, idx));
            SelectedLevelEntity = LevelEntities.Count > 0 ? LevelEntities[Math.Clamp(idx - 1, 0, LevelEntities.Count - 1)] : null;
        }

        private void AddComponent()
        {
            if (SelectedLevelEntity == null) return;
            // What most things need next: a place, a picture, something to bump into.
            var type = new[] { "CTransform", "CAnimation", "CBoundingBox", "CMovement", "CInput" }
                .FirstOrDefault(wanted => SelectedLevelEntity.Components.All(component => component.Type != wanted)) ?? "CTransform";
            var comp = new LevelComponentViewModel();
            comp.ApplyTypeWithDefaults(type);
            History.Do(new AddComponentEdit(SelectedLevelEntity, comp, SelectedLevelEntity.Components.Count));
            SelectedLevelComponent = comp;
        }

        private void RemoveComponent()
        {
            if (SelectedLevelEntity == null || SelectedLevelComponent == null) return;
            var list = SelectedLevelEntity.Components;
            var idx = list.IndexOf(SelectedLevelComponent);
            History.Do(new RemoveComponentEdit(SelectedLevelEntity, SelectedLevelComponent, idx));
            SelectedLevelComponent = list.Count > 0 ? list[Math.Clamp(idx - 1, 0, list.Count - 1)] : null;
        }

        public void RenameSelectedEntity(string tag)
        {
            if (SelectedLevelEntity != null)
                SelectedLevelEntity.Tag = tag;
        }
    }
}
