using Avalonia.Controls;
using Avalonia.Threading;
using GameEngine.Editor.Services;
using GameEngine.Editor.ViewModels;

namespace GameEngine.Editor;

public partial class AssetEditorWindow : Window
{
    private readonly DispatcherTimer _live;

    public AssetEditorWindow()
    {
        InitializeComponent();
        var editor = new AssetEditorViewModel(new FilePickerService(this));
        DataContext = editor;

        _live = new DispatcherTimer(LiveProjectViewModel.Interval, DispatcherPriority.Background, (_, _) => editor.Live.Tick());
        Opened += (_, _) => _live.Start();
        Closed += (_, _) => _live.Stop();
    }
}
