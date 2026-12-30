using Avalonia.Controls;
using Avalonia.Interactivity;
using GameEngine.Editor.ViewModels;

namespace GameEngine.Editor.Controls
{
    // What just happened, and what is not saved yet, wherever in the editor that is.
    public partial class StatusLine : UserControl
    {
        public StatusLine() => InitializeComponent();

        private async void SaveAll(object? sender, RoutedEventArgs e)
        {
            if (DataContext is AssetEditorViewModel editor)
                await editor.SaveAllAsync();
        }
    }
}
