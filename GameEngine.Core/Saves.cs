using System.Text;

namespace GameEngine.Core;

/// <summary>Who decided where saves are kept.</summary>
public enum SavesPlace
{
    /// <summary>The variable <see cref="Saves.FolderVariable"/>, which tools set when they try a game out.</summary>
    Variable,
    Host,
    Platform
}

/// <summary>
/// What a game keeps for its player: texts under names, such as progress as JSON. The engine decides
/// where, so the same game saves on every platform, and a tool that tries it out can keep it away from
/// the player's real saves.
/// </summary>
/// <remarks>
/// What an author did wrong throws: a bad name, no text, or too much of it. What the world did wrong does
/// not, because an exception in Update stops the game: a full disk, no permission, a blocked browser
/// store. Then <see cref="Write"/> returns false, and <see cref="Problem"/> says why.
/// </remarks>
public sealed class Saves
{
    /// <summary>A folder that takes the place of the usual one.</summary>
    public const string FolderVariable = "GAMEENGINE_SAVES";

    /// <summary>The most one save can hold, in bytes of UTF-8.</summary>
    public const int MostBytes = 1024 * 1024;

    public const int LongestName = 64;

    private const int MostFailures = 20;

    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly ISaveStore _store;
    private readonly Lock _gate = new();
    private readonly HashSet<string> _unreadable = [];
    private readonly List<string> _failures = [];

    public Saves(ISaveStore store, SavesPlace chosenBy = SavesPlace.Host)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        ChosenBy = chosenBy;
    }

    public SavesPlace ChosenBy { get; }

    /// <summary>Where the saves are, in words for a person: a folder, or the browser's storage.</summary>
    public string Place => _store.Place;

    /// <summary>Why the last call did not do what it should, or null when it did.</summary>
    public string? Problem { get; private set; }

    /// <summary>What went wrong so far, for a tool that watches the game.</summary>
    public IReadOnlyList<string> Failures
    {
        get
        {
            lock (_gate)
                return [.. _failures];
        }
    }

    /// <summary>The names of all saves of this game, or none when they cannot be listed.</summary>
    public IReadOnlyList<string> Names => Try("The saves could not be listed", () => _store.Names) ?? [];

    /// <summary>
    /// The text saved under a name, or null when there is none. Also null when there is one that cannot be
    /// read: then <see cref="Problem"/> says why, and the next <see cref="Write"/> to that name sets the
    /// old one aside before it writes.
    /// </summary>
    public string? Read(string name)
    {
        Check(name);
        lock (_gate)
        {
            var text = Try($"The save '{name}' could not be read", () => _store.Read(name));
            if (Problem != null)
                _unreadable.Add(name);
            else
                _unreadable.Remove(name);
            return text;
        }
    }

    /// <summary>
    /// Saves a text under a name, in place of what was there. Returns whether it was saved; when not, what
    /// was there still is, and <see cref="Problem"/> says why.
    /// </summary>
    /// <param name="name">Small letters, digits, - and _, such as "progress".</param>
    /// <param name="text">At most <see cref="MostBytes"/>.</param>
    public bool Write(string name, string text)
    {
        Check(name);
        ArgumentNullException.ThrowIfNull(text);
        var size = Strict.GetByteCount(text);
        if (size > MostBytes)
            throw new ArgumentException($"The save '{name}' has {size} bytes, and the most is {MostBytes}. Split it over several names, or save less.", nameof(text));
        if (text.Contains('\0'))
            throw new ArgumentException($"The save '{name}' is not text: it holds a character 0.", nameof(text));

        lock (_gate)
        {
            return Try($"The save '{name}' could not be written", () =>
            {
                // A game takes "cannot be read" for a new player. What it starts then must not replace
                // what may still be somebody's progress.
                if (_unreadable.Contains(name))
                {
                    _store.SetAside(name);
                    _unreadable.Remove(name);
                }

                _store.Write(name, text);
                return true;
            });
        }
    }

    /// <summary>Removes a save. Returns whether it is gone, also when there was none.</summary>
    public bool Delete(string name)
    {
        Check(name);
        lock (_gate)
        {
            return Try($"The save '{name}' could not be deleted", () =>
            {
                _store.Delete(name);
                _unreadable.Remove(name);
                return true;
            });
        }
    }

    /// <summary>
    /// Keeps a save that the game can read and does not understand, for example one of a newer version,
    /// under another name, so that the next <see cref="Write"/> does not replace it.
    /// </summary>
    public bool SetAside(string name)
    {
        Check(name);
        lock (_gate)
        {
            return Try($"The save '{name}' could not be set aside", () =>
            {
                _store.SetAside(name);
                _unreadable.Remove(name);
                return true;
            });
        }
    }

    public static bool IsName(string? name) =>
        name is { Length: > 0 and <= LongestName } && name.All(letter => letter is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_');

    /// <summary>
    /// The folder where a game keeps its saves on this computer when nobody decides otherwise, whether or
    /// not it exists. A tool can ask without starting the game.
    /// </summary>
    /// <param name="applicationId">Such as com.mystudio.mygame.</param>
    public static string UsualFolder(string applicationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationId);
        var folder = string.Concat(applicationId.Select(letter => char.IsAsciiLetterOrDigit(letter) || letter is '.' or '-' or '_' ? letter : '_')).Trim('.');
        if (folder.Length == 0 || KeptByWindows(folder.Split('.')[0]))
            folder = "_" + folder;

        // Not verified, because it does not exist yet on a fresh account.
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), folder, "saves");
    }

    internal static Saves For(HostServices host, string fallbackId)
    {
        // Nothing leaves memory, so there is nothing a tool would have to keep apart.
        if (host.Saves is MemorySaveStore memory)
            return new Saves(memory);
        if (Environment.GetEnvironmentVariable(FolderVariable) is { Length: > 0 } folder)
            return new Saves(new FolderSaveStore(folder), SavesPlace.Variable);
        if (host.Saves is { } store)
            return new Saves(store);
        return new Saves(OperatingSystem.IsBrowser() ? new NoSaveStore() : new FolderSaveStore(UsualFolder(host.ApplicationId ?? fallbackId)), SavesPlace.Platform);
    }

    private static bool KeptByWindows(string word) =>
        word.ToLowerInvariant() is "con" or "prn" or "aux" or "nul" or ['c', 'o', 'm', >= '0' and <= '9'] or ['l', 'p', 't', >= '0' and <= '9'];

    private static void Check(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!IsName(name))
            throw new ArgumentException($"'{name}' cannot be the name of a save. Use 1 to {LongestName} small letters, digits, - and _, such as 'progress'.", nameof(name));
    }

    private T? Try<T>(string what, Func<T?> work)
    {
        lock (_gate)
        {
            try
            {
                var result = work();
                Problem = null;
                return result;
            }
            catch (Exception problem)
            {
                Problem = $"{what}: {problem.Message}";
                if (_failures.LastOrDefault() != Problem)
                {
                    // Said once, and not again with every frame that tries.
                    Console.Error.WriteLine(Problem);
                    if (_failures.Count < MostFailures)
                        _failures.Add(Problem);
                }

                return default;
            }
        }
    }

    // A browser has no folders, so there only the host can keep anything.
    private sealed class NoSaveStore : ISaveStore
    {
        public string Place => "nowhere: this host keeps no saves";

        public IReadOnlyList<string> Names => [];

        public string? Read(string name) => null;

        public void Write(string name, string text) => throw new IOException("this host keeps no saves. Set HostServices.Saves.");

        public void Delete(string name)
        {
        }

        public void SetAside(string name)
        {
        }
    }
}
