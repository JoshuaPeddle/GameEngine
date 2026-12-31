using Avalonia.Controls;
using Avalonia.Input;
using GameEngine.Core;
using System;

namespace GameEngine.Runner.Avalonia;

/// <summary>
/// Keys for a game in a browser, where the page gets the keyboard and not the control. The
/// arguments are those of the page's <c>KeyboardEvent</c>.
/// </summary>
public static class BrowserKeyboard
{
    /// <summary>Returns true when the browser must not also act on the key.</summary>
    public static bool Down(string? key, string? code, bool shift, bool ctrl, bool meta)
    {
        if (GameView.CurrentView is not { } view || KeyOf(key, code) is not { } pressed)
            return false;

        // A button or a dialog on top of the game uses these itself.
        bool isForControls = pressed is GeKeys.Enter or GeKeys.Escape or GeKeys.Tab or GeKeys.Backspace;
        if (isForControls && TopLevel.GetTopLevel(view)?.FocusManager?.GetFocusedElement() is { } focused && focused != view)
            return false;

        // Letters and digits are left to the browser as well, or nobody could type in a text box.
        return view.PressKey(pressed, SourceOf(code, pressed), Modifiers(shift, ctrl, meta)) && (isForControls || ctrl);
    }

    public static void Up(string? key, string? code, bool shift, bool ctrl, bool meta)
    {
        if (KeyOf(key, code) is { } released)
            GameView.CurrentView?.ReleaseKey(SourceOf(code, released), Modifiers(shift, ctrl, meta));
    }

    /// <summary>For when the page loses the keyboard and will not hear of a release.</summary>
    public static void ReleaseAll() => GameView.CurrentView?.ReleaseHeldKeys();

    internal static GeKeys? KeyOf(string? key, string? code)
    {
        switch (key)
        {
            case " ": return GeKeys.Space;
            case "ArrowUp": return GeKeys.Up;
            case "ArrowDown": return GeKeys.Down;
            case "ArrowLeft": return GeKeys.Left;
            case "ArrowRight": return GeKeys.Right;
            case "Enter": return GeKeys.Enter;
            case "Escape": return GeKeys.Escape;
            case "Shift": return GeKeys.Shift;
            case "Control": return GeKeys.Ctrl;
            case "Tab": return GeKeys.Tab;
            case "Backspace": return GeKeys.Backspace;
        }

        if (key is { Length: 1 } && char.IsAsciiLetter(key[0])) return Enum.Parse<GeKeys>(key, ignoreCase: true);
        if (key is { Length: 1 } && char.IsAsciiDigit(key[0])) return GeKeys.D0 + (key[0] - '0');

        // Shift turns 1 into !, and other alphabets have no A: there the place on the keyboard counts.
        if (code is { Length: 6 } && code.StartsWith("Digit", StringComparison.Ordinal) && char.IsAsciiDigit(code[5])) return GeKeys.D0 + (code[5] - '0');
        if (code is { Length: 4 } && code.StartsWith("Key", StringComparison.Ordinal) && char.IsAsciiLetterUpper(code[3])) return Enum.Parse<GeKeys>(code[3..]);
        return null;
    }

    // The same number that Avalonia's own event for this key gets, so that hearing of it twice does no harm.
    private static long SourceOf(string? code, GeKeys key)
    {
        string name = code?.StartsWith("Key", StringComparison.Ordinal) == true ? code[3..] : code ?? "";
        return name.Length > 0 && char.IsAsciiLetter(name[0]) && Enum.TryParse<PhysicalKey>(name, ignoreCase: true, out var physical)
            ? HostKeys.Source(physical, Key.None) : -1 - (long)key;
    }

    private static KeyModifiers Modifiers(bool shift, bool ctrl, bool meta) =>
        (shift ? KeyModifiers.Shift : 0) | (ctrl ? KeyModifiers.Control : 0) | (meta ? KeyModifiers.Meta : 0);
}
