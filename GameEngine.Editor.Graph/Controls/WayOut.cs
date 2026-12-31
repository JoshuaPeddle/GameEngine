using Avalonia.Controls;
using Avalonia.Input;

namespace GameEngine.Editor.Graph.Controls;

// A game may take Tab and Escape, so whoever has only a keyboard needs one key that always leads
// out of it again: Shift+Escape goes back to where the focus was before.
internal sealed class WayOut(Control game)
{
    private InputElement? before;

    public void Entered(FocusChangedEventArgs e)
    {
        if (e.OldFocusedElement is InputElement from && from != game) before = from;
    }

    public bool Take(KeyEventArgs e)
    {
        if (e is not { Key: Key.Escape, KeyModifiers: KeyModifiers.Shift }) return false;
        if (before is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } || TopLevel.GetTopLevel(before) != TopLevel.GetTopLevel(game) || !before.Focus())
            TopLevel.GetTopLevel(game)?.FocusManager?.TryMoveFocus(NavigationDirection.Next);
        return true;
    }
}
