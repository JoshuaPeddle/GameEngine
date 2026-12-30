using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using GameEngine.Editor.Magic;
using GameEngine.Editor.Services;
using GameEngine.Editor.Theme;
using GameEngine.Editor.ViewModels;

namespace GameEngine.Editor.Controls
{
    // What an assistant is doing to the game, and what the last build complained about. It lies
    // along the bottom, where it takes no width from the code, the graph or the level, and is one
    // line high until there is something to see.
    public partial class LowerPane : UserControl
    {
        private const double FoldedHeight = 36;
        private const double SmallestOpen = 110;

        private const string HeightSetting = "lower.height";
        private const string OpenSetting = "lower.open";

        private double _openHeight = EditorSettings.Current.Get(HeightSetting) ?? 168;
        private bool _isWantedOpen = EditorSettings.Current.Get(OpenSetting) == 1;
        // Folded by hand while this game is open: then an assistant's steps do not open it again.
        private bool _isWantedFolded;
        private AssetEditorViewModel? _editor;

        public LowerPane()
        {
            InitializeComponent();
            DataContextChanged += (_, _) =>
            {
                if (_editor != null)
                {
                    _editor.PropertyChanged -= OnEditorChanged;
                    _editor.Live.StepTaken -= OnStepTaken;
                }

                _editor = DataContext as AssetEditorViewModel;
                if (_editor != null)
                {
                    _editor.PropertyChanged += OnEditorChanged;
                    _editor.Live.StepTaken += OnStepTaken;
                }
            };
            SizeChanged += (_, _) => Arrange();
        }

        public bool IsFolded => Bounds.Height < (FoldedHeight + SmallestOpen) / 2;

        private RowDefinition? Row => (this.GetVisualParent() as Grid)?.RowDefinitions[Grid.GetRow(this)];

        private void Arrange()
        {
            Pages.IsVisible = !IsFolded;
            FoldIcon.Kind = IsFolded ? IconKind.Up : IconKind.Down;
            ToolTip.SetTip(FoldButton, IsFolded ? "Open this pane" : "Fold this pane away");
            if (Bounds.Height >= SmallestOpen)
            {
                _openHeight = Bounds.Height;
                EditorSettings.Current.Set(HeightSetting, _openHeight);
            }
        }

        private void OnStepTaken()
        {
            if (!_isWantedFolded)
                SetFolded(false);
        }

        // What a person chooses is kept for the next start. What opens by itself is not.
        private void SetByHand(bool folded)
        {
            _isWantedFolded = folded;
            _isWantedOpen = !folded;
            EditorSettings.Current.Set(OpenSetting, folded ? 0 : 1);
            SetFolded(folded);
        }

        public void SetFolded(bool folded)
        {
            if (Row is { } row && folded != IsFolded)
                row.Height = new GridLength(folded ? FoldedHeight : _openHeight);
        }

        /// <summary>The border above was dragged. Between one line and enough to read there is nothing useful.</summary>
        public void OnDragged()
        {
            var folded = IsFolded;
            if (Row is { } row && Bounds.Height < SmallestOpen)
                row.Height = new GridLength(folded ? FoldedHeight : SmallestOpen);
            SetByHand(folded);
        }

        private void Fold(object? sender, RoutedEventArgs e) => SetByHand(!IsFolded);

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
            _isWantedFolded = false;
            row.MinHeight = away ? 0 : FoldedHeight;
            row.Height = new GridLength(away ? 0 : _isWantedOpen ? _openHeight : FoldedHeight);
        }

        private void PickAssistant(object? sender, RoutedEventArgs e) => Pick(problems: false);

        private void PickProblems(object? sender, RoutedEventArgs e) => Pick(problems: true);

        private void Pick(bool problems)
        {
            if (_editor != null)
                _editor.ShowsProblems = problems;
            SetByHand(folded: false);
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
