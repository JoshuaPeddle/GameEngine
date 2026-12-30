using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GameEngine.Editor.Theme;
using GameEngine.Editor.ViewModels;

namespace GameEngine.Editor.Controls
{
    // The one line to run in a terminal so that an assistant can work on the games in a folder.
    public partial class ConnectLine : UserControl
    {
        public ConnectLine()
        {
            InitializeComponent();
            Client.SelectionChanged += (_, _) => Write();
            AttachedToVisualTree += (_, _) => Write();
        }

        private void Write()
        {
            var folder = (TopLevel.GetTopLevel(this)?.DataContext as AssetEditorViewModel)?.GamesFolder
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Games");
            Command.Text = Client.SelectedIndex == 0 ? Product.ConnectClaude(folder) : Product.ConnectOther(folder);
        }

        private async void Copy(object? sender, RoutedEventArgs e)
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
                return;

            await clipboard.SetTextAsync(Command.Text ?? string.Empty);
            (CopyIcon.Kind, CopyText.Text) = (IconKind.Check, "Copied");
            DispatcherTimer.RunOnce(() => (CopyIcon.Kind, CopyText.Text) = (IconKind.Copy, "Copy"), TimeSpan.FromSeconds(2));
        }
    }
}
