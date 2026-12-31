using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using AvaloniaEdit.Editing;
using GameEngine.Editor.Controls;
using GameEngine.Editor.Services;
using GameEngine.Editor.Theme;
using GameEngine.Editor.ViewModels;

namespace GameEngine.Editor;

public partial class AssetEditorWindow : Window
{
    private const string WidthSetting = "window.width";
    private const string HeightSetting = "window.height";
    private const string MaximizedSetting = "window.maximized";
    private const string CodeShareSetting = "code.share";

    private static readonly TimeSpan AfterOpening = TimeSpan.FromMilliseconds(400);

    private readonly DispatcherTimer _live;
    private readonly AssetEditorViewModel _editor;

    public AssetEditorWindow()
    {
        InitializeComponent();
        _editor = new AssetEditorViewModel(new FilePickerService(this));
        DataContext = _editor;
        CodeView.Made += made =>
        {
            if (made is CodeAndGraph code && EditorSettings.Current.Get(CodeShareSetting) is { } share)
                code.CodeShare = share;
        };
        RestoreSize();
        NameWindow();
        _editor.ProjectEditor.PropertyChanged += (_, _) => NameWindow();
        _editor.Game.PropertyChanged += (_, change) =>
        {
            // The answer is one key away for whoever pressed Play on the keyboard.
            if (change.PropertyName == nameof(GameStateViewModel.AsksBeforePlaying) && _editor.Game.AsksBeforePlaying)
                Dispatcher.UIThread.Post(() => StartButton.Focus(NavigationMethod.Tab));
        };
        _editor.Live.IsPersonBusy = IsPersonBusy;
        _editor.Live.Moving += LeaveField;
        AddHandler(KeyDownEvent, NoteInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(TextInputEvent, NoteInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, NoteInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        LowerSplitter.DragCompleted += (_, _) => Lower.OnDragged();
        ShowLowerPane();
        _editor.ProjectEditor.PropertyChanged += (_, _) => ShowLowerPane();

        _live = new DispatcherTimer(LiveProjectViewModel.Interval, DispatcherPriority.Background, (_, _) => _editor.Live.Tick());
        Opened += (_, _) =>
        {
            _live.Start();
            // The code view takes longest to make. The window is already there to be looked at.
            DispatcherTimer.RunOnce(CodeView.Make, AfterOpening);
        };
        Closed += (_, _) =>
        {
            _live.Stop();
            KeepSize();
            EditorSettings.Current.Save();
        };
    }

    /// <summary>After this long without a key, and with nothing unsaved in the place, following an assistant goes on.</summary>
    public TimeSpan TypingPause { get; set; } = TimeSpan.FromSeconds(10);

    private long _lastInput;

    private void NoteInput(object? sender, RoutedEventArgs e) => _lastInput = Environment.TickCount64;

    private bool IsPersonBusy() => FocusManager?.GetFocusedElement() switch
    {
        // Somebody who stops to think goes on in the same place, so what is not saved keeps them there.
        TextBox or TextArea when IsHereUnsaved() => true,
        TextBox or TextArea => Environment.TickCount64 - _lastInput < TypingPause.TotalMilliseconds,
        // Leaving the view would end the game.
        EngineView => _editor.LevelEditor.IsShowingGame && _editor.LevelEditor.IsEngineRunning,
        _ => false
    };

    private bool IsHereUnsaved() => (EditorTab)_editor.SelectedTab switch
    {
        EditorTab.Code => _editor.Code.Document?.IsDirty == true,
        EditorTab.Level => _editor.LevelEditor.Level.HasUnsavedChanges,
        _ => _editor.HasUnsavedAssets
    };

    // Whoever goes on typing after a pause finds nothing typed, and not something typed elsewhere.
    private void LeaveField()
    {
        if (FocusManager?.GetFocusedElement() is TextBox or TextArea)
            Views.ContainerFromIndex(_editor.SelectedTab)?.Focus();
    }

    private void ShowLowerPane()
    {
        LowerSplitter.IsVisible = _editor.ProjectEditor.HasProject;
        Lower.SetAway(!_editor.ProjectEditor.HasProject);
    }

    private void NameWindow() => Title = _editor.ProjectEditor.HasProject
        ? $"{_editor.ProjectEditor.ProjectName} - {Product.Name}"
        : Product.Name;

    private void RestoreSize()
    {
        if (EditorSettings.Current.Get(WidthSetting) is { } width && EditorSettings.Current.Get(HeightSetting) is { } height)
            (Width, Height) = (Math.Max(MinWidth, width), Math.Max(MinHeight, height));
        if (EditorSettings.Current.Get(MaximizedSetting) == 1)
            WindowState = WindowState.Maximized;
    }

    private void KeepSize()
    {
        if (CodeView.Child is CodeAndGraph code)
            EditorSettings.Current.Set(CodeShareSetting, code.CodeShare);
        EditorSettings.Current.Set(MaximizedSetting, WindowState == WindowState.Maximized ? 1 : 0);
        if (WindowState != WindowState.Normal)
            return;

        EditorSettings.Current.Set(WidthSetting, Bounds.Width);
        EditorSettings.Current.Set(HeightSetting, Bounds.Height);
    }

    // Closing by hand waits for a decision about unsaved work. Whoever closes the window from
    // code has made one.
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel && !e.IsProgrammatic)
            e.Cancel = !MayClose();
    }

    /// <summary>Whether nothing would be lost by closing. If something would, the person is asked.</summary>
    public bool MayClose()
    {
        _editor.LookForUnsavedWork();
        if (!_editor.HasUnsavedWork)
            return true;

        _editor.AsksBeforeClosing = true;
        Dispatcher.UIThread.Post(() => SaveAndCloseButton.Focus());
        return false;
    }

    private async void SaveAndClose(object? sender, RoutedEventArgs e)
    {
        if (await _editor.SaveAllAsync())
            Close();
        else
            _editor.AsksBeforeClosing = false;
    }

    private void CloseAnyway(object? sender, RoutedEventArgs e) => Close();

    private void Stay(object? sender, RoutedEventArgs e) => _editor.AsksBeforeClosing = false;

    // Whatever has the keyboard comes first: the code editor keeps its own undo, for example.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var command = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        if (e.Handled || (e.KeyModifiers & ~KeyModifiers.Shift) != command)
            return;

        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var level = _editor.LevelEditor.Level;
        var isLevel = _editor.SelectedTab == (int)EditorTab.Level;
        e.Handled = true;
        switch (e.Key)
        {
            case Key.S when _editor.SelectedTab == (int)EditorTab.Code && !shift:
                _editor.Code.Document?.Save();
                break;
            case Key.S when isLevel && !shift:
                level.SaveLevelFileCommand.Execute().Subscribe(Nothing.Instance);
                break;
            case Key.S when !shift:
                _editor.ProjectEditor.SaveProjectCommand.Execute().Subscribe(Nothing.Instance);
                break;
            case Key.Z when isLevel:
                (shift ? level.RedoCommand : level.UndoCommand).Execute().Subscribe(Nothing.Instance);
                break;
            case Key.Enter when _editor.Game.CanPlay:
                _editor.Game.PlayCommand.Execute().Subscribe(Nothing.Instance);
                break;
            case Key.B when _editor.Game.CanPlay:
                _editor.Game.BuildCommand.Execute().Subscribe(Nothing.Instance);
                break;
            case >= Key.D1 and <= Key.D6 when !shift:
                _editor.SelectedTab = e.Key - Key.D1;
                break;
            default:
                e.Handled = false;
                break;
        }
    }
}
