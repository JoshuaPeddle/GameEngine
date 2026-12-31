using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using GameEngine.Editor.ViewModels;
using System;
using System.Linq;

namespace GameEngine.Editor.Controls
{
    public partial class LevelEditor : UserControl
    {
        private const double SmallestList = 130;

        private bool _isOnScreen;
        private GridLength _listWidth;
        private GridLength _detailsWidth;
        private double? _lastRightWidth; // remembers width before collapse
        private const double CollapseThreshold = 40; // px threshold after drag

        public LevelEditor()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
            LevelFiles.SelectionChanged += (_, _) => (DataContext as LevelEditorViewModel)?.OpenChosenLevel();
            AttachedToVisualTree += (_, _) =>
            {
                _isOnScreen = true;
                // The data this view works on may reach it a moment later than the screen does.
                Dispatcher.UIThread.Post(OpenProject);
            };
            DetachedFromVisualTree += (_, _) => _isOnScreen = false;
        }

        private void OnDataContextChanged(object? sender, EventArgs e)
        {
            if (DataContext is LevelEditorViewModel vm)
            {
                vm.Level.HighlightsChanged += () => ShowLatestChange(vm);
                vm.PropertyChanged += (_, change) =>
                {
                    if (change.PropertyName == nameof(LevelEditorViewModel.Showing))
                        ArrangeFor(vm.IsShowingGame);
                };
                vm.Inspector.PropertyChanged += (_, _) => ShowRunningEntity(vm);
                if (vm.AssetEditorViewModel?.ProjectEditor is { } project)
                    project.PropertyChanged += (_, change) =>
                    {
                        if (change.PropertyName == nameof(ProjectEditorViewModel.ProjectFolderPath))
                            Dispatcher.UIThread.Post(OpenProject);
                    };
            }
        }

        // The game is built once somebody looks at this view, and again for another game.
        private async void OpenProject()
        {
            if (DataContext is not LevelEditorViewModel vm || !_isOnScreen)
                return;

            if (vm.Level.LevelFileOptions.Count == 0)
                vm.RefreshLevelFileOptions();
            vm.OpenChosenLevel();
            await vm.EnsureScenesLoadedAsync();
        }

        // A running game gets the room of the list of entities, which is about the level.
        private void ArrangeFor(bool game)
        {
            var list = WorkspaceGrid.ColumnDefinitions[0];
            if (game == !LeftPanel.IsVisible)
                return;

            LeftPanel.IsVisible = LeftSplitter.IsVisible = !game;
            if (game)
                _listWidth = list.Width;
            list.MinWidth = game ? 0 : SmallestList;
            list.Width = game ? new GridLength(0) : _listWidth;
            if (DataContext is LevelEditorViewModel vm)
                ShowRunningEntity(vm);
        }

        // The column on the right is about one thing in the game, so it waits until there is one.
        private void ShowRunningEntity(LevelEditorViewModel vm)
        {
            var wanted = !vm.IsShowingGame || vm.Inspector.HasEntitySelection;
            if (wanted == RightPanel.IsVisible)
                return;

            RightPanel.IsVisible = ViewportSplitter.IsVisible = wanted;
            var column = WorkspaceGrid.ColumnDefinitions[4];
            if (!wanted)
                _detailsWidth = column.Width;
            column.Width = wanted ? _detailsWidth : new GridLength(0);
        }

        private void HideAgentPicture(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
            (DataContext as LevelEditorViewModel)?.AssetEditorViewModel?.Live.HideAgentPicture();

        // Following someone means looking at what they are doing, not only at the right level.
        private void ShowLatestChange(LevelEditorViewModel vm)
        {
            if (vm.AssetEditorViewModel?.Live.Follow != true)
                return;

            var latest = vm.Level.LevelEntities.LastOrDefault(entity => entity.RecentlyChanged);
            if (latest == null)
                return;

            vm.Level.SelectedLevelEntity = latest;
            Dispatcher.UIThread.Post(() => EntityList.ScrollIntoView(latest));
        }

        private void ViewportSplitter_DragCompleted(object? sender, VectorEventArgs e)
        {
            // If user dragged so the right column became very small -> collapse
            var rightCol = WorkspaceGrid.ColumnDefinitions[4];
            if (rightCol.Width.Value <= CollapseThreshold && rightCol.Width.IsAbsolute)
                CollapseRightPanel();
        }

        private void ViewportSplitter_DoubleTapped(object? sender, Avalonia.Input.TappedEventArgs e)
        {
            var rightCol = WorkspaceGrid.ColumnDefinitions[4];
            if (IsCollapsed(rightCol))
                RestoreRightPanel();
            else
                CollapseRightPanel();
        }

        private bool IsCollapsed(ColumnDefinition col)
            => col.Width.IsAbsolute && col.Width.Value <= 1;

        private void CollapseRightPanel()
        {
            var rightCol = WorkspaceGrid.ColumnDefinitions[4];
            // Remember previous width if not already collapsed
            if (!IsCollapsed(rightCol))
                _lastRightWidth = rightCol.Width.IsAbsolute ? rightCol.Width.Value : 300;

            rightCol.Width = new GridLength(0, GridUnitType.Pixel);
        }

        private void RestoreRightPanel()
        {
            var rightCol = WorkspaceGrid.ColumnDefinitions[4];
            var restoreWidth = _lastRightWidth is > 60 ? _lastRightWidth.Value : 300;
            rightCol.Width = new GridLength(restoreWidth, GridUnitType.Pixel);
        }
    }
}
