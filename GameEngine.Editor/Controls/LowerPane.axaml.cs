using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using GameEngine.Editor.Magic;
using GameEngine.Editor.Theme;
using GameEngine.Editor.ViewModels;

namespace GameEngine.Editor.Controls
{
    // What an assistant is doing to the game, and what the last build complained about. It lies
    // along the bottom, where it takes no width from the code, the graph or the level.
    public partial class LowerPane : UserControl
    {
        private const double FoldedHeight = 36;
        private const double SmallestOpen = 110;

        private double _openHeight = 168;
        private GridLength _heightBefore;
        private AssetEditorViewModel? _editor;

        public LowerPane()
        {
            InitializeComponent();
            DataContextChanged += (_, _) =>
            {
                if (_editor != null)
                    _editor.PropertyChanged -= OnEditorChanged;
                _editor = DataContext as AssetEditorViewModel;
                if (_editor != null)
                    _editor.PropertyChanged += OnEditorChanged;
            };
            SizeChanged += (_, _) => Arrange();
        }

        public bool IsFolded => Bounds.Height < SmallestOpen / 2;

        private RowDefinition? Row => (this.GetVisualParent() as Grid)?.RowDefinitions[Grid.GetRow(this)];

        private void Arrange()
        {
            Pages.IsVisible = !IsFolded;
            FoldIcon.Kind = IsFolded ? IconKind.Up : IconKind.Down;
            ToolTip.SetTip(FoldButton, IsFolded ? "Open this pane" : "Fold this pane away");
            if (Bounds.Height >= SmallestOpen)
                _openHeight = Bounds.Height;
        }

        public void SetFolded(bool folded)
        {
            if (Row is { } row && folded != IsFolded)
                row.Height = new GridLength(folded ? FoldedHeight : _openHeight);
        }

        private void Fold(object? sender, RoutedEventArgs e) => SetFolded(!IsFolded);

        private void OnEditorChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(AssetEditorViewModel.ShowsProblems) && _editor!.ShowsProblems)
                SetFolded(false);
        }

        /// <summary>Takes the pane off the screen while there is no game that it could be about.</summary>
        public void SetAway(bool away)
        {
            if (Row is not { } row || away == !IsEnabled)
                return;

            IsEnabled = !away;
            if (away)
                _heightBefore = row.Height;
            row.MinHeight = away ? 0 : FoldedHeight;
            row.Height = away ? new GridLength(0) : _heightBefore;
        }

        private void PickAssistant(object? sender, RoutedEventArgs e) => Pick(problems: false);

        private void PickProblems(object? sender, RoutedEventArgs e) => Pick(problems: true);

        private void Pick(bool problems)
        {
            if (_editor != null)
                _editor.ShowsProblems = problems;
            SetFolded(false);
        }

        private void ShowChosen(object? sender, RoutedEventArgs e)
        {
            if (sender is ListBox { SelectedItem: ActivityItem { HasFiles: true } item })
                _editor?.Live.ShowCommand.Execute(item).Subscribe(Nothing.Instance);
        }

        private void ShowChosenByKey(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
                ShowChosen(sender, e);
        }

        private void OpenProblem(object? sender, RoutedEventArgs e)
        {
            if (sender is ListBox { SelectedItem: CompileDiagnostic problem })
                _editor?.OpenProblem(problem);
        }

        private void OpenProblemByKey(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
                OpenProblem(sender, e);
        }
    }
}
