using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using GameEngine.Editor.ViewModels;

namespace GameEngine.Editor.Controls
{
    /// <summary>
    /// Shows the rows of a <see cref="FileTree"/>. It is a list, because a list makes only the rows that
    /// are on screen, with the keys of a tree: right opens a folder or goes into it, left shuts it or
    /// goes to the folder around.
    /// </summary>
    public sealed class FileList : ListBox
    {
        protected override Type StyleKeyOverride => typeof(ListBox);

        protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) => new FileRow();

        protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey) => NeedsContainer<FileRow>(item, out recycleKey);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyModifiers == KeyModifiers.None && SelectedItem is FileNode node && (e.Key == Key.Left && GoOut(node) || e.Key == Key.Right && GoIn(node)))
                e.Handled = true;

            base.OnKeyDown(e);
        }

        private bool GoOut(FileNode node)
        {
            if (node is { IsFolder: true, IsExpanded: true })
                node.IsExpanded = false;
            else if (node.Parent is { } parent)
                Choose(parent);
            else
                return false;

            return true;
        }

        private bool GoIn(FileNode node)
        {
            if (!node.IsFolder)
                return false;

            if (!node.IsExpanded)
                node.IsExpanded = true;
            else if (node.Children.Count > 0)
                Choose(node.Children[0]);
            return true;
        }

        // The keyboard goes along, or the next arrow key would start from the row that was left.
        private void Choose(FileNode node)
        {
            SelectedItem = node;
            ScrollIntoView(node);
            UpdateLayout();
            ContainerFromItem(node)?.Focus(NavigationMethod.Directional);
        }
    }

    /// <summary>A file or a folder. A screen reader hears a tree with folders that are open or shut.</summary>
    public sealed class FileRow : ListBoxItem
    {
        public FileRow()
        {
            DoubleTapped += (_, e) =>
            {
                // The arrow has already answered both clicks.
                if (DataContext is FileNode { IsFolder: true } folder && (e.Source as Visual)?.FindAncestorOfType<ToggleButton>(includeSelf: true) == null)
                    folder.IsExpanded = !folder.IsExpanded;
            };
        }

        protected override Type StyleKeyOverride => typeof(ListBoxItem);

        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        private sealed class Peer(FileRow row) : ListItemAutomationPeer(row), IExpandCollapseProvider
        {
            private FileNode? Node => row.DataContext as FileNode;

            public ExpandCollapseState ExpandCollapseState => Node switch
            {
                { IsFolder: true, IsExpanded: true } => ExpandCollapseState.Expanded,
                { IsFolder: true } => ExpandCollapseState.Collapsed,
                _ => ExpandCollapseState.LeafNode
            };

            public bool ShowsMenu => false;

            public void Expand() => Set(true);

            public void Collapse() => Set(false);

            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.TreeItem;

            protected override string? GetNameCore() => Node?.Name;

            private void Set(bool open)
            {
                if (Node is not { IsFolder: true } folder || folder.IsExpanded == open)
                    return;

                var before = ExpandCollapseState;
                folder.IsExpanded = open;
                RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty, before, ExpandCollapseState);
            }
        }
    }
}
