using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using GameEngine.Editor.Services;
using GameEngine.Editor.Theme;
using GameEngine.Editor.ViewModels;

namespace GameEngine.Editor.Controls;

public partial class ProjectEditor : UserControl
{
    // Narrower than this, the two cards lie below each other.
    private const double RoomForTwoCards = 700;

    private AssetEditorViewModel? _editor;

    public ProjectEditor()
    {
        InitializeComponent();
        SizeChanged += (_, _) => ArrangeCards();
        AttachedToVisualTree += (_, _) => Watch(TopLevel.GetTopLevel(this)?.DataContext as AssetEditorViewModel);
        DetachedFromVisualTree += (_, _) => Watch(null);
    }

    private void ArrangeCards()
    {
        var isWide = Bounds.Width >= RoomForTwoCards;
        Cards.ColumnDefinitions[1].Width = isWide ? new GridLength(3, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(Cards.Children[1], isWide ? 1 : 0);
        Grid.SetRow(Cards.Children[1], isWide ? 0 : 1);
    }

    private void Watch(AssetEditorViewModel? editor)
    {
        if (_editor != null)
        {
            _editor.ProjectEditor.PropertyChanged -= OnChanged;
            _editor.LevelEditor.SceneCatalog.PropertyChanged -= OnChanged;
            foreach (var list in Lists(_editor))
                list.CollectionChanged -= OnListChanged;
        }

        _editor = editor;
        if (editor == null)
            return;

        editor.ProjectEditor.PropertyChanged += OnChanged;
        editor.LevelEditor.SceneCatalog.PropertyChanged += OnChanged;
        foreach (var list in Lists(editor))
            list.CollectionChanged += OnListChanged;
        Count();
    }

    private static INotifyCollectionChanged[] Lists(AssetEditorViewModel editor) =>
        [editor.LevelEditor.Level.LevelFileOptions, editor.Code.Files, editor.SharedTextures, editor.SharedAnimations, editor.SharedSounds];

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Count();

    private void OnListChanged(object? sender, NotifyCollectionChangedEventArgs e) => Count();

    private void Count()
    {
        if (_editor is not { } editor)
            return;

        (string Name, int Count, EditorTab? Tab)[] parts =
        [
            ("Levels", editor.LevelEditor.Level.LevelFileOptions.Count, EditorTab.Level),
            ("Code files", editor.Code.Files.Count, EditorTab.Code),
            ("Textures", editor.SharedTextures.Count, EditorTab.Textures),
            ("Animations", editor.SharedAnimations.Count, EditorTab.Animations),
            ("Sounds", editor.SharedSounds.Count, null)
        ];
        if (Tiles.Children.Count == 0)
        {
            foreach (var part in parts)
                Tiles.Children.Add(MakeTile(part.Name, part.Tab));
        }

        for (var index = 0; index < parts.Length; index++)
        {
            var tile = Tiles.Children[index];
            ((tile as ContentControl)!.Content as StackPanel)!.Children[0].SetValue(TextBlock.TextProperty, parts[index].Count.ToString());
            AutomationProperties.SetName(tile, $"{parts[index].Name}: {parts[index].Count}");
        }
    }

    private Control MakeTile(string name, EditorTab? tab)
    {
        var tile = new Button
        {
            Classes = { "Tile" },
            Content = new StackPanel
            {
                Spacing = 2,
                Children = { new TextBlock { Classes = { "Title" }, FontSize = 20 }, new TextBlock { Classes = { "Quiet" }, Text = name } }
            }
        };
        if (tab is { } target)
            tile.Click += (_, _) => _editor!.SelectedTab = (int)target;
        else
            (tile.IsHitTestVisible, tile.Focusable) = (false, false);
        return tile;
    }

    private async void OpenSample(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ProjectEditorViewModel project && (sender as Control)?.DataContext is SampleGame sample)
        {
            // Said on the card itself: that is where one looks after pressing it.
            var label = (sender as Control)!.GetVisualDescendants().OfType<TextBlock>().Last();
            var text = label.Text;
            label.Text = "Preparing...";
            await project.OpenSampleAsync(sample);
            label.Text = text;
        }
    }

    private void OpenRecent(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ProjectEditorViewModel project || (sender as Control)?.DataContext is not RecentGame game)
            return;

        project.SelectedRecentProject = game.Path;
        project.OpenSelectedRecentProjectCommand.Execute().Subscribe(Nothing.Instance);
    }
}
