using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.TextMate;
using GameEngine.Editor.Operations.Workspace;
using GameEngine.Editor.ViewModels;
using TextMateSharp.Grammars;

namespace GameEngine.Editor.Controls
{
    public partial class CodePanel : UserControl
    {
        private readonly ChangedLinesRenderer _changedLines = new();
        private CodeWorkspaceViewModel? _workspace;
        private CodeEditorViewModel? _document;
        private bool _showing;
        private readonly ColourCheck _colours;

        public CodePanel()
        {
            InitializeComponent();

            var registry = new RegistryOptions(ThemeName.DarkPlus);
            Editor.InstallTextMate(registry).SetGrammar(registry.GetScopeByLanguageId(registry.GetLanguageByExtension(".cs").Id));
            _colours = new ColourCheck(Editor.TextArea.TextView);
            Editor.TextArea.TextView.BackgroundRenderers.Add(_changedLines);
            Problems = new ProblemMarks(Editor);
            AutomationProperties.SetName(CaretStatus, "Caret position");
            Editor.TextArea.Caret.PositionChanged += (_, _) =>
                CaretStatus.Text = $"Ln {Editor.TextArea.Caret.Line}, Col {Editor.TextArea.Caret.Column}";
            Editor.TextChanged += (_, _) =>
            {
                if (!_showing && _document != null)
                    _document.SourceCode = Editor.Text;
            };
            SaveAsButton.Click += async (_, _) => await SaveAsAsync();
            DataContextChanged += (_, _) => Watch(DataContext as CodeWorkspaceViewModel);
        }

        public ProblemMarks Problems { get; }

        private void ShowProblems() => Problems.Show(_document is not { IsBusy: false } || _workspace == null ? []
            : _workspace.Problems.Where(problem => problem.FilePath.Length > 0 && ConfinedFolder.RealPath(problem.FilePath) == ConfinedFolder.RealPath(_document.FilePath)));

        /// <summary>Where the caret is, for the line below the code. Whoever holds this panel places it.</summary>
        public TextBlock CaretStatus { get; } = new() { Name = "CaretStatus", Text = "Ln 1, Col 1", Classes = { "Small", "Quiet" } };

        private void Watch(CodeWorkspaceViewModel? workspace)
        {
            if (_workspace != null)
            {
                _workspace.PropertyChanged -= OnWorkspaceChanged;
                _workspace.LineRequested -= GoToLine;
            }

            _workspace = workspace;
            if (workspace != null)
            {
                workspace.PropertyChanged += OnWorkspaceChanged;
                workspace.LineRequested += GoToLine;
            }

            ShowDocument(workspace?.Document);
        }

        private void OnWorkspaceChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(CodeWorkspaceViewModel.Document))
                ShowDocument(_workspace?.Document);
            else if (e.PropertyName == nameof(CodeWorkspaceViewModel.Problems))
                ShowProblems();
        }

        private void ShowDocument(CodeEditorViewModel? document)
        {
            if (_document != null)
                _document.PropertyChanged -= OnDocumentChanged;

            _document = document;
            if (document != null)
                document.PropertyChanged += OnDocumentChanged;
            ShowText();
            ShowChangedLines();
            ShowProblems();
        }

        private void OnDocumentChanged(object? sender, PropertyChangedEventArgs e) => Dispatcher.UIThread.Post(() =>
        {
            if (e.PropertyName == nameof(CodeEditorViewModel.SourceCode))
                ShowText();
            else if (e.PropertyName == nameof(CodeEditorViewModel.ChangedLines))
                ShowChangedLines();
        });

        private void ShowText()
        {
            var text = _document?.SourceCode ?? string.Empty;
            if (Editor.Text == text)
                return;

            _showing = true;
            _colours.Expect();
            var caret = Editor.CaretOffset;
            Editor.Text = text;
            Editor.CaretOffset = Math.Min(caret, text.Length);
            _showing = false;
            ShowProblems();
        }

        private void ShowChangedLines()
        {
            _changedLines.Lines = _document?.ChangedLines ?? [];
            Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
            if (_changedLines.Lines.Count > 0)
            {
                var first = Math.Min(_changedLines.Lines[0].First, Editor.LineCount);
                Dispatcher.UIThread.Post(() => Editor.ScrollToLine(first), DispatcherPriority.Background);
            }
        }

        // The text of a file that was only just opened arrives a moment later.
        private async void GoToLine(CodeEditorViewModel document, int line)
        {
            await document.InitializeAsync();
            Dispatcher.UIThread.Post(() =>
            {
                if (_document != document || line < 1 || line > Editor.LineCount)
                    return;

                Editor.CaretOffset = Editor.Document.GetLineByNumber(line).Offset;
                Editor.ScrollToLine(line);
                Editor.TextArea.Focus();
            }, DispatcherPriority.Background);
        }

        private void TakeTheirs(object? sender, RoutedEventArgs e) => _document?.TakeTheirs();

        private void KeepMine(object? sender, RoutedEventArgs e) => _document?.KeepMine();

        private async Task SaveAsAsync()
        {
            if (_document == null || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
                return;

            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = Path.GetFileName(_document.FilePath),
                ShowOverwritePrompt = true
            });

            if (file?.TryGetLocalPath() is { Length: > 0 } path)
                await _document.SaveToAsync(path);
        }

        private sealed class ChangedLinesRenderer : IBackgroundRenderer
        {
            private static readonly IBrush Fill = new SolidColorBrush(Color.FromArgb(0x55, 0xC9, 0x8A, 0x2B));

            public IReadOnlyList<CodeEditorViewModel.LineRange> Lines { get; set; } = [];

            public KnownLayer Layer => KnownLayer.Background;

            public void Draw(TextView textView, DrawingContext drawingContext)
            {
                if (Lines.Count == 0 || !textView.VisualLinesValid)
                    return;

                foreach (var line in textView.VisualLines)
                {
                    var number = line.FirstDocumentLine.LineNumber;
                    if (!Lines.Any(range => number >= range.First && number < range.First + range.Count))
                        continue;

                    drawingContext.FillRectangle(Fill,
                        new Rect(0, line.VisualTop - textView.VerticalOffset, textView.Bounds.Width, line.Height));
                }
            }
        }
    }
}
