using Avalonia.Input;
using GameEngine.Core;
using System;
using System.Collections.Generic;
using System.Linq;

namespace GameEngine.Runner.Avalonia;

// The keyboard of whatever shows a game: which keys are the game's, and which it still holds.
// The editor's two views of a running game compile this file too, so all of them agree.
internal sealed class HostKeys
{
    private static readonly Dictionary<Key, GeKeys> Map = Enum.GetValues<GeKeys>()
        .SelectMany(key => HostKeysFor(key).Select(host => (host, key))).ToDictionary(pair => pair.host, pair => pair.key);

    // By the key on the keyboard, because two of them can be the same key for the game.
    private readonly Dictionary<long, GeKeys> _held = [];

    private static Key[] HostKeysFor(GeKeys key) => key switch
    {
        GeKeys.Shift => [Key.LeftShift, Key.RightShift],
        GeKeys.Ctrl => [Key.LeftCtrl, Key.RightCtrl],
        GeKeys.Backspace => [Key.Back],
        >= GeKeys.D0 and <= GeKeys.D9 => [Key.D0 + (key - GeKeys.D0), Key.NumPad0 + (key - GeKeys.D0)],
        _ => [Enum.Parse<Key>(key.ToString())]
    };

    /// <summary>Returns false when the key is not the game's, and the window may use it.</summary>
    public bool Press(KeyEventArgs e, Func<GeKeys, bool> isMapped, Action<GeKeys> down) =>
        Map.TryGetValue(e.Key, out var key) && !IsAndroidBack(e) && Press(key, Source(e.PhysicalKey, e.Key), e.KeyModifiers, isMapped, down);

    public bool Press(GeKeys key, long source, KeyModifiers modifiers, Func<GeKeys, bool> isMapped, Action<GeKeys> down)
    {
        // With Cmd it is a shortcut, and with Ctrl too unless the game plays with Ctrl.
        if (modifiers.HasFlag(KeyModifiers.Meta) || modifiers.HasFlag(KeyModifiers.Control) && !isMapped(GeKeys.Ctrl) || !isMapped(key))
            return false;

        _held[source] = key;
        down(key);
        return true;
    }

    public bool Release(KeyEventArgs e, Action<GeKeys> up) => Release(Source(e.PhysicalKey, e.Key), e.KeyModifiers, up);

    public bool Release(long source, KeyModifiers modifiers, Action<GeKeys> up)
    {
        // Of two Shift keys macOS reports only the last release, and under the name of that one.
        // The modifiers say that neither is down any more.
        var gone = _held.Where(held => held.Key == source
            || held.Value == GeKeys.Shift && !modifiers.HasFlag(KeyModifiers.Shift)
            || held.Value == GeKeys.Ctrl && !modifiers.HasFlag(KeyModifiers.Control)).ToArray();

        foreach (var held in gone)
            _held.Remove(held.Key);
        foreach (var key in gone.Select(held => held.Value).Distinct().Where(key => !_held.ContainsValue(key)))
            up(key);
        return gone.Length > 0;
    }

    public void ReleaseAll(Action<GeKeys> up)
    {
        var keys = _held.Values.Distinct().ToArray();
        _held.Clear();
        foreach (var key in keys)
            up(key);
    }

    public static long Source(PhysicalKey physical, Key host) => physical != PhysicalKey.None ? (long)physical : 1000 + (long)host;

    // Android's Back button arrives as Escape. Taking it would leave the player no way out.
    private static bool IsAndroidBack(KeyEventArgs e) => OperatingSystem.IsAndroid() && e is { Key: Key.Escape, PhysicalKey: not PhysicalKey.Escape };
}
