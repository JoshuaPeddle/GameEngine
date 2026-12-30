using Avalonia.Controls;
using System;
using System.IO;

namespace GameEngine.Runner.Avalonia.Views
{
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();
            if (App.WindowTitle is { } title)
                Title = title;

            var icon = Path.Combine(AppContext.BaseDirectory, "icon.png");
            if (File.Exists(icon))
                Icon = new WindowIcon(icon);
        }
    }
}