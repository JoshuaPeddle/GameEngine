using GameEngine.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;

/// <summary>
/// Keeps saves in the browser's local storage. Every game on the same address shares it, and its limit of
/// about 5 MB, so each key starts with the game's own identifier.
/// </summary>
[SupportedOSPlatform("browser")]
internal sealed partial class BrowserSaves(string applicationId) : ISaveStore
{
    private const int MostSetAside = 1000;

    private readonly string _saves = applicationId + "/save/";
    private readonly string _aside = applicationId + "/unreadable/";

    public string Place => "the browser's local storage, as " + _saves;

    public IReadOnlyList<string> Names => Ask(() =>
    {
        using var storage = JSHost.GlobalThis.GetPropertyAsJSObject("localStorage")!;
        return Enumerable.Range(0, storage.GetPropertyAsInt32("length")).Select(KeyAt).OfType<string>()
            .Where(key => key.StartsWith(_saves, StringComparison.Ordinal)).Select(key => key[_saves.Length..]).Order(StringComparer.Ordinal).ToArray();
    });

    public string? Read(string name) => Ask(() => GetItem(_saves + name));

    public void Write(string name, string text) => Ask(() =>
    {
        SetItem(_saves + name, text);
        return true;
    });

    public void Delete(string name) => Ask(() =>
    {
        RemoveItem(_saves + name);
        return true;
    });

    public void SetAside(string name) => Ask(() =>
    {
        if (GetItem(_saves + name) is not { } text)
            return true;

        for (var number = 1; number <= MostSetAside; number++)
        {
            var aside = _aside + name + (number == 1 ? string.Empty : number);
            if (GetItem(aside) != null)
                continue;

            // First the copy, so that there is never none.
            SetItem(aside, text);
            RemoveItem(_saves + name);
            return true;
        }

        throw new IOException($"{MostSetAside} saves of {name} were set aside already.");
    });

    private static T Ask<T>(Func<T> work)
    {
        try
        {
            return work();
        }
        catch (JSException problem)
        {
            throw new IOException("the browser's storage is full or not allowed for this page. " + problem.Message, problem);
        }
    }

    [JSImport("globalThis.localStorage.getItem")]
    private static partial string? GetItem(string key);

    [JSImport("globalThis.localStorage.setItem")]
    private static partial void SetItem(string key, string value);

    [JSImport("globalThis.localStorage.removeItem")]
    private static partial void RemoveItem(string key);

    [JSImport("globalThis.localStorage.key")]
    private static partial string? KeyAt(int index);
}
