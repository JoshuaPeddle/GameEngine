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
        private double? _lastRightWidth; // remembers width before collapse
        private const double CollapseThreshold = 40; // px threshold after drag

        public LevelEditor()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
        }

        private async void OnDataContextChanged(object? sender, EventArgs e)
        {
            if (DataContext is LevelEditorViewModel vm)
            {
                vm.Level.HighlightsChanged += () => ShowLatestChange(vm);
                await vm.EnsureScenesLoadedAsync();
                vm.RefreshLevelFileOptions();
            }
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
                _lastRightWidth = rightCol.Width.IsAbsolute ? rightCol.Width.Value : 360;

            rightCol.Width = new GridLength(0, GridUnitType.Pixel);
        }

        private void RestoreRightPanel()
        {
            var rightCol = WorkspaceGrid.ColumnDefinitions[4];
            var restoreWidth = _lastRightWidth is > 60 ? _lastRightWidth.Value : 360;
            rightCol.Width = new GridLength(restoreWidth, GridUnitType.Pixel);
        }
    }
}
