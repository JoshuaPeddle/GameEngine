using System.Text;

namespace GameEngine.Core;

/// <summary>
/// Where saves are kept. Games use <see cref="Saves"/>, which checks names and sizes before it asks and
/// turns what a store throws into an answer. A host can bring a store of its own.
/// </summary>
public interface ISaveStore
{
    /// <summary>Where that is, in words for a person.</summary>
    string Place { get; }

    IReadOnlyList<string> Names { get; }

    /// <summary>The text, or null when there is none. Throws when there is one that cannot be read.</summary>
    string? Read(string name);

    /// <summary>Puts the whole text there, or throws and leaves the old one.</summary>
    void Write(string name, string text);

    void Delete(string name);

    /// <summary>
    /// Keeps what is there where <see cref="Read"/> and <see cref="Names"/> no longer see it, beside
    /// whatever was set aside before. Does nothing when there is nothing.
    /// </summary>
    void SetAside(string name);
}

/// <summary>Keeps saves for as long as it lives. For tests, which should leave nothing behind.</summary>
public sealed class MemorySaveStore : ISaveStore
{
    private readonly SortedDictionary<string, string> _saves = new(StringComparer.Ordinal);

    public string Place => "memory";

    public IReadOnlyList<string> Names => [.. _saves.Keys];

    public string? Read(string name) => _saves.GetValueOrDefault(name);

    public void Write(string name, string text) => _saves[name] = text;

    public void Delete(string name) => _saves.Remove(name);

    public void SetAside(string name) => _saves.Remove(name);
}

/// <summary>Keeps each save as a text file in one folder, which is made with the first of them.</summary>
public sealed class FolderSaveStore(string folder) : ISaveStore
{
    // In front of every name, so that none of them is one that Windows keeps for itself, such as con.
    private const string Prefix = "save-";
    private const string Ending = ".txt";
    private const int MostSetAside = 1000;

    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly string _folder = Path.GetFullPath(folder);

    public string Place => _folder;

    public IReadOnlyList<string> Names
    {
        get
        {
            try
            {
                return [.. Directory.EnumerateFiles(_folder, Prefix + "*" + Ending).Select(file => Path.GetFileName(file)[Prefix.Length..^Ending.Length])
                    .Where(Saves.IsName).Order(StringComparer.Ordinal)];
            }
            catch (DirectoryNotFoundException)
            {
                return [];
            }
        }
    }

    public string? Read(string name)
    {
        byte[] content;
        try
        {
            // Opened without asking first whether it is there: that question is answered with no as well
            // when the folder may not be looked into, and a game would take its player for a new one.
            content = File.ReadAllBytes(PathOf(name));
        }
        catch (Exception missing) when (missing is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        try
        {
            var text = Strict.GetString(content);
            if (!text.Contains('\0'))
                return text;
        }
        catch (DecoderFallbackException)
        {
        }

        // A computer that lost its power can leave a file of the right length with nothing in it.
        throw new InvalidDataException($"{PathOf(name)} is damaged: it is not text.");
    }

    public void Write(string name, string text)
    {
        Directory.CreateDirectory(_folder);
        var path = PathOf(name);
        var fresh = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var file = new FileStream(fresh, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(Strict.GetBytes(text));
                file.Flush(flushToDisk: true);
            }

            File.Move(fresh, path, overwrite: true);
        }
        finally
        {
            File.Delete(fresh);
        }
    }

    public void Delete(string name)
    {
        try
        {
            File.Delete(PathOf(name));
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    public void SetAside(string name)
    {
        for (var number = 1; number <= MostSetAside; number++)
        {
            var aside = Path.Combine(_folder, $"{Prefix}{name}.unreadable{(number == 1 ? string.Empty : number)}");
            if (File.Exists(aside) || Directory.Exists(aside))
                continue;

            try
            {
                File.Move(PathOf(name), aside, overwrite: false);
            }
            catch (Exception missing) when (missing is FileNotFoundException or DirectoryNotFoundException)
            {
            }

            return;
        }

        throw new IOException($"{_folder} already holds {MostSetAside} saves of {name} that were set aside.");
    }

    private string PathOf(string name) => Path.Combine(_folder, Prefix + name + Ending);
}
