using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit.Rendering;
using GameEngine.Editor.Graph.Controls;
using GameEngine.Editor.Graph.Model;
using GameEngine.Editor.Graph.Runtime;
using GameEngine.Editor.Magic;
using GameEngine.Editor.Operations.Workspace;
using GameEngine.Editor.ViewModels;

namespace GameEngine.Editor.Controls
{
    // The code editor with a graph of what the code does beside it. The graph follows the file
    // being edited, by the person or by an agent, and the two lead to each other. It works only
    // while it can be seen, and only looks: nothing in the code editor waits for it.
    public sealed class CodeAndGraph : UserControl
    {
        private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(350);
        private static readonly TimeSpan DiskCheck = TimeSpan.FromSeconds(1);

        private readonly CodePanel _code = new();
        // Below this there is no room for both, and the button turns from one to the other.
        private const double RoomForBoth = 1000;

        private readonly Grid _grid = new() { ColumnDefinitions = new ColumnDefinitions("*,4,*"), RowDefinitions = new RowDefinitions("*,Auto") };
        private readonly GridSplitter _splitter = new() { ResizeDirection = GridResizeDirection.Columns };
        private readonly ToggleButton _toggle = new() { Content = "Graph", IsChecked = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 3, 8, 3) };
        private readonly DispatcherTimer _clock;
        private readonly Dictionary<string, CodeEditorViewModel> _opened = new();
        private readonly Dictionary<string, string> _texts = new();

        private AssetEditorViewModel? _editor;
        private LiveLogicSource? _source;
        private string? _projectFile;
        private CancellationTokenSource? _reading;
        // The file the graph was last turned to, and the one a reading under way is turning it to.
        private CodeEditorViewModel? _followed;
        private CodeEditorViewModel? _turningTo;
        // The game before the last change, for when the editor turns to another scene because of it.
        private LogicProject? _before;
        private DateTime _changedAt;
        private DateTime _typedAt;
        private DateTime _checkedAt;
        private bool _textChanged;
        private bool _caretMoved;

        public CodeAndGraph()
        {
            AutomationProperties.SetName(Graph, "Logic graph");
            AutomationProperties.SetName(_toggle, "Show logic graph");
            Graph.SourcePicked += span => _ = GoToAsync(span);
            _toggle.IsCheckedChanged += (_, _) =>
            {
                if (Bounds.Width >= RoomForBoth)
                    _wanted = _toggle.IsChecked == true;
                Arrange();
            };
            SizeChanged += (_, change) =>
            {
                // Code comes first where only one fits, and with room again it is as it was before.
                var (had, has) = (change.PreviousSize.Width >= RoomForBoth, change.NewSize.Width >= RoomForBoth);
                if (had != has || change.PreviousSize.Width == 0)
                    _toggle.IsChecked = has && _wanted;
                Arrange();
            };
            _code.Editor.TextArea.TextView.BackgroundRenderers.Add(_pointed);
            _code.Editor.TextArea.Caret.PositionChanged += (_, _) =>
            {
                // Text that comes or goes takes the caret along. That is not somebody going somewhere,
                // and must not pull the graph away from what they are looking at.
                _caretMoved |= !_isEditing;
                PointAt(0);
            };
            _code.Editor.DocumentChanged += (_, _) => WatchEdits();
            WatchEdits();

            ToolTip.SetTip(_splitter, "Drag to give the code or the graph more room");
            AutomationProperties.SetName(_splitter, "Border between code and graph");
            Grid.SetColumn(_splitter, 1);
            Grid.SetColumn(Graph, 2);
            // One line below both, with where the caret is on the left.
            _code.CaretStatus.VerticalAlignment = VerticalAlignment.Center;
            _code.CaretStatus.Margin = new Thickness(12, 0);
            _code.CaretStatus.HorizontalAlignment = HorizontalAlignment.Left;
            var foot = new Panel { Children = { _code.CaretStatus, _toggle } };
            Grid.SetRow(foot, 1);
            Grid.SetColumnSpan(foot, 3);
            _grid.Children.AddRange([_code, _splitter, Graph, foot]);
            Content = _grid;

            _clock = new DispatcherTimer(LiveProjectViewModel.Interval, DispatcherPriority.Background, (_, _) => Tick());
            _clock.Stop();
            AttachedToVisualTree += (_, _) => _clock.Start();
            DetachedFromVisualTree += (_, _) => { _clock.Stop(); _reading?.Cancel(); };
            DataContextChanged += (_, _) => Watch(DataContext as AssetEditorViewModel);
        }

        /// <summary>The code's part of the width while both are shown, from 0 to 1.</summary>
        public double CodeShare
        {
            get
            {
                // The proportions the splitter set, not the widths on screen: those are already
                // squeezed by the time a smaller window is noticed.
                var (code, graph) = (_grid.ColumnDefinitions[0].Width.Value, _grid.ColumnDefinitions[2].Width.Value);
                return _bothShown && code + graph > 0 ? code / (code + graph) : _codeShare;
            }
            set
            {
                _codeShare = Math.Clamp(value, 0.05, 0.95);
                _bothShown = false;
                Arrange();
            }
        }

        // The list of files is on the code's side.
        private double _codeShare = 0.57;
        private bool _bothShown;
        // Whether the graph is shown where there is room for it.
        private bool _wanted = true;
        private bool _isEditing;
        private AvaloniaEdit.Document.TextDocument? _watched;

        private void WatchEdits()
        {
            if (_watched != null)
                _watched.Changing -= OnEditing;
            _watched = _code.Editor.Document;
            if (_watched != null)
                _watched.Changing += OnEditing;
        }

        private void OnEditing(object? sender, AvaloniaEdit.Document.DocumentChangeEventArgs e)
        {
            if (_isEditing)
                return;

            _isEditing = true;
            Dispatcher.UIThread.Post(() => _isEditing = false, DispatcherPriority.Input);
        }

        public LogicPanel Graph { get; } = new() { IsCompact = true, ShowsSource = false };

        /// <summary>How a project is opened for reading. Replaced in tests, which have none to restore.</summary>
        public Func<string, CancellationToken, Task<LogicProject>>? OpenProject { get; set; }

        /// <summary>Awaited before each reading, so that a test can be as slow as a slow machine.</summary>
        public Func<CancellationToken, Task>? BeforeReading { get; set; }

        /// <summary>The graph is up to date with the code as it is now.</summary>
        public bool IsSettled => _reading == null && !_textChanged && _source != null && _projectFile == _editor?.ProjectEditor.ProjectFolderPath;

        private void Watch(AssetEditorViewModel? editor)
        {
            if (_editor != null)
                _editor.Code.PropertyChanged -= OnWorkspaceChanged;

            _editor = editor;
            _code.DataContext = editor?.Code;
            if (editor != null)
                editor.Code.PropertyChanged += OnWorkspaceChanged;
            Remember(editor?.Code.Document);
        }

        private void OnWorkspaceChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(CodeWorkspaceViewModel.Document))
                Remember(_editor?.Code.Document);
        }

        // Files that were looked at earlier can still have edits that are not saved.
        private void Remember(CodeEditorViewModel? document)
        {
            if (document != null)
                _opened[ConfinedFolder.RealPath(document.FilePath)] = document;
        }

        private void Arrange()
        {
            var shown = _toggle.IsChecked == true;
            var both = shown && Bounds.Width >= RoomForBoth;
            Graph.IsVisible = shown;
            _splitter.IsVisible = both;
            // Its Stop button is out of sight with it.
            if (!shown)
                Graph.StopPlaying();
            _code.IsVisible = both || !shown;
            var (code, line, graph) = (_grid.ColumnDefinitions[0], _grid.ColumnDefinitions[1], _grid.ColumnDefinitions[2]);
            // The splitter's own widths are kept while both stay on screen.
            if (both && _bothShown)
                return;

            _codeShare = CodeShare;
            _bothShown = both;
            // The list of files takes 230 of the code's side.
            (code.MinWidth, graph.MinWidth) = both ? (620, 360) : (0, 0);
            line.Width = new GridLength(both ? 4 : 0);
            code.Width = both ? new GridLength(_codeShare, GridUnitType.Star) : shown ? new GridLength(0) : GridLength.Star;
            graph.Width = both ? new GridLength(1 - _codeShare, GridUnitType.Star) : shown ? GridLength.Star : new GridLength(0);
            if (!shown)
                _reading?.Cancel();
        }

        /// <summary>Looks for something to follow. Runs on a timer while the control is on screen.</summary>
        public void Tick()
        {
            // Out of the window, as on another tab, nothing above it says that it is hidden.
            if (TopLevel.GetTopLevel(this) == null || !Graph.IsEffectivelyVisible || _editor?.ProjectEditor.ProjectFolderPath is not { Length: > 0 } project )
                return;

            if (project != _projectFile)
            {
                if (!File.Exists(project))
                {
                    if (_source != null || Graph.Status.Length == 0)
                        Graph.Tell($"There is no project file at {project}, so there is nothing to read.");
                    return;
                }

                Start(project);
            }

            NoteTyping();
            // What is typed during a reading is read right after it, not instead of it. Starting over
            // for every key would leave the graph standing still for as long as somebody types, on
            // any machine where a reading takes longer than their pauses.
            if (_reading != null)
                return;

            var now = DateTime.UtcNow;
            if (_textChanged ? now - _typedAt >= Settle : now - _checkedAt >= DiskCheck)
                _ = ReadAsync();
            else if (!_textChanged && !Graph.IsBehind)
                FollowCaret();
        }

        private void Start(string project)
        {
            _reading?.Cancel();
            Graph.BeginReading();
            _projectFile = project;
            _opened.Clear();
            _texts.Clear();
            Remember(_editor!.Code.Document);
            _followed = _turningTo = null;
            _latest = _before = null;
            // On this thread, where the scene compiler does the same, so that they take turns.
            if (OpenProject == null)
                LogicProject.Prepare();
            _source = new LiveLogicSource(project, OpenProject);
            _textChanged = true;
            _typedAt = default;
        }

        // Compares references: every edit makes a new string, and an unchanged one costs nothing.
        private void NoteTyping()
        {
            foreach (var (path, document) in _opened)
            {
                if (document.IsBusy || !document.IsDirty && !_texts.ContainsKey(path))
                    continue;

                if (!document.IsDirty)
                    _texts.Remove(path);
                else if (_texts.TryGetValue(path, out var known) && ReferenceEquals(known, document.SourceCode))
                    continue;
                else
                    _texts[path] = document.SourceCode;

                _textChanged = true;
                _typedAt = DateTime.UtcNow;
            }

            // A game that is running is not cut short for a look at another file. The graph turns once it stops.
            if (!Graph.IsPlaying && _editor!.Code.Document is { IsBusy: false } current && current != (_reading != null ? _turningTo : _followed))
            {
                _textChanged = true;
                _typedAt = default;
            }
        }

        private async Task ReadAsync()
        {
            var cancel = _reading = new CancellationTokenSource();
            var document = _editor!.Code.Document;
            var turned = document != _followed;
            _turningTo = document;
            var texts = new Dictionary<string, string>(_texts);
            var source = _source!;
            var onScreen = Graph.Scene;
            _textChanged = false;
            _checkedAt = DateTime.UtcNow;
            try
            {
                var (project, scene) = await Task.Run(async () =>
                {
                    await _oneAtATime.WaitAsync(cancel.Token);
                    try
                    {
                        if (BeforeReading != null)
                            await BeforeReading(cancel.Token);
                        var read = await source.ReadAsync(texts, cancel.Token);
                        var whole = read ?? _latest;
                        return (read, turned && document != null && whole != null ? whole.SceneFor(source.NameOf(document.FilePath), onScreen, cancel.Token) : null);
                    }
                    finally
                    {
                        _oneAtATime.Release();
                    }
                }, cancel.Token);
                if (cancel.IsCancellationRequested)
                    return;

                if (Graph.IsPlaying)
                {
                    if (project != null)
                        await Graph.UpdateAsync(_latest = project);
                    return;
                }

                _followed = document;
                if (project != null)
                    (_before, _changedAt) = (_latest, DateTime.UtcNow);
                _latest = project ?? _latest;
                var isFresh = DateTime.UtcNow - _changedAt < Graph.ChangesShownFor;
                if (Graph.Shown == null || project != null && Graph.Scene == null)
                {
                    if (project != null)
                        await Graph.OpenAsync(project, scene);
                }
                else
                {
                    if (project != null)
                        await Graph.UpdateAsync(project);
                    if (scene != null && scene != Graph.Scene?.Name)
                        await Graph.OpenSceneAsync(scene, isFresh ? _before : null);
                }

                _caretMoved |= turned;
                if ((project != null || turned && isFresh) && _editor.Live.Follow && !_code.Editor.TextArea.IsKeyboardFocusWithin)
                    Graph.RevealChanges();
            }
            catch (OperationCanceledException)
            {
                // Another project was opened, or nobody is looking any more.
                _textChanged |= _reading == cancel;
            }
            catch (Exception problem)
            {
                Graph.Tell($"The graph cannot read this project: {problem.Message}");
                _followed = document;
            }
            finally
            {
                if (_reading == cancel)
                    _reading = null;
                cancel.Dispose();
            }
        }

        private LogicProject? _latest;
        private readonly SemaphoreSlim _oneAtATime = new(1, 1);

        private void FollowCaret()
        {
            if (!_caretMoved || _editor?.Code.Document is not { IsBusy: false } document || _source == null || Graph.Shown == null)
                return;

            _caretMoved = false;
            Graph.ShowLine(_source.NameOf(document.FilePath), _code.Editor.TextArea.Caret.Line);
        }

        private async Task GoToAsync(SourceSpan span)
        {
            var read = Graph.Shown?.Compilation.SyntaxTrees.FirstOrDefault(tree => tree.FilePath == span.FilePath)?.ToString();
            if (_editor == null || read == null || !_editor.Code.Show(span.FilePath) || _editor.Code.Document is not { } document)
                return;

            await document.InitializeAsync();
            var (found, problem) = await Task.Run(() => SourcePlace.Find(span, read, document.SourceCode));
            if (found is not { } line)
            {
                Graph.Tell(problem!);
                return;
            }

            // In a small window the code is behind the graph, and going to a line means seeing it.
            if (!_code.IsVisible)
                _toggle.IsChecked = false;

            // The code panel shows a file's text a moment after it was read.
            Dispatcher.UIThread.Post(() =>
            {
                var editor = _code.Editor;
                if (_editor.Code.Document != document || line > editor.LineCount)
                    return;

                var place = editor.Document.GetLineByNumber(line);
                var text = editor.Document.GetText(place);
                // Marked and not selected: the next key press would replace a selection.
                editor.Select(place.Offset + text.Length - text.TrimStart().Length, 0);
                editor.ScrollToLine(line);
                PointAt(line);
                _caretMoved = false;
            }, DispatcherPriority.Background);
        }

        private readonly LineMark _pointed = new();

        /// <summary>The line a step in the graph led to, until the caret moves on. 0 when there is none.</summary>
        public int PointedLine => _pointed.Line;

        private void PointAt(int line)
        {
            if (_pointed.Line == line)
                return;

            _pointed.Line = line;
            _code.Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
        }

        private sealed class LineMark : IBackgroundRenderer
        {
            private static readonly IBrush Fill = new SolidColorBrush(Color.FromArgb(0x60, 0x3A, 0x6F, 0xC4));

            public int Line { get; set; }

            public KnownLayer Layer => KnownLayer.Background;

            public void Draw(TextView textView, DrawingContext drawingContext)
            {
                if (Line == 0 || !textView.VisualLinesValid)
                    return;

                foreach (var line in textView.VisualLines.Where(line => line.FirstDocumentLine.LineNumber == Line))
                    drawingContext.FillRectangle(Fill, new Rect(0, line.VisualTop - textView.VerticalOffset, textView.Bounds.Width, line.Height));
            }
        }
    }
}
