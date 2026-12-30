using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using GameEngine.Editor.ViewModels;

namespace GameEngine.Editor.Controls
{
    // Which game this is, how it is doing, and the two things to do with it from anywhere.
    public partial class TopBar : UserControl
    {
        public TopBar()
        {
            InitializeComponent();
            AttachedToVisualTree += (_, _) =>
            {
                var command = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers == KeyModifiers.Meta ? "Cmd" : "Ctrl";
                ToolTip.SetTip(PlayButton, $"Run the chosen scene, or pause it. It is built first when the code is newer ({command}+Enter)");
                ToolTip.SetTip(BuildButton, $"Build the game's scenes and list any problems ({command}+B)");
            };
        }

        private void ShowProblems(object? sender, RoutedEventArgs e) => (DataContext as AssetEditorViewModel)?.ShowProblems();
    }
}
