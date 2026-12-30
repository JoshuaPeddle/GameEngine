using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace GameEngine.Editor.Operations.Workspace;

// Content is null when the change deletes the file. A revision, when given, is the one the
// caller last read; a mismatch means someone else has changed the file since.
public sealed record FileChange(string Path, byte[]? Content, string? ExpectedRevision = null);

public sealed record JournalFile(string Path, string? Before, string? After);

public sealed record JournalEntry(string Id, DateTimeOffset At, string Description, JournalFile[] Files);

// The one way anything in a project is written. Each commit replaces whole files atomically
// and keeps what was there before, which is what makes every operation undoable.
public sealed class ChangeJournal(ConfinedFolder project, ProjectState state)
{
    private const int MaxEntries = 200;
    private const long MaxStoredBytes = 200L * 1024 * 1024;

    private static readonly TimeSpan LockPatience = TimeSpan.FromSeconds(10);

    private sealed record Document(int Position, List<JournalEntry> Entries);

    public static string RevisionOf(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content))[..12];

    public static string? RevisionOf(string fullPath) =>
        File.Exists(fullPath) ? RevisionOf(File.ReadAllBytes(fullPath)) : null;

    /// <summary>Applies every change or none. Returns the files that actually differ.</summary>
    public Task<IReadOnlyList<string>> CommitAsync(
        string description, IReadOnlyList<FileChange> changes, CancellationToken cancellation) => CommitAsync(description, () => changes, cancellation);

    /// <summary>
    /// Commits what is decided while nobody else can write, for a change that depends on what
    /// a file holds: two of those at once would otherwise each undo the other.
    /// </summary>
    public async Task<IReadOnlyList<string>> CommitAsync(
        string description, Func<IReadOnlyList<FileChange>> decide, CancellationToken cancellation)
    {
        using var held = await state.LockAsync("files", LockPatience, cancellation);
        var changes = decide();

        if (changes.GroupBy(change => change.Path, StringComparer.OrdinalIgnoreCase).FirstOrDefault(same => same.Count() > 1) is { } twice)
            throw new OperationException($"One change cannot name the same file twice: {string.Join(" and ", twice.Select(change => change.Path))}. Capitals do not make it another file.");

        var files = new List<(string Full, JournalFile Journal, byte[]? Content)>();
        foreach (var change in changes)
        {
            var full = project.ResolveForWriting(change.Path);
            if (project.SpelledOtherwise(change.Path) is { } other)
                throw new OperationException($"'{change.Path}' differs only in case from '{other}', which exists. On a Mac or Windows they are the same file. Use that spelling, or another name.");
            if (Directory.Exists(full))
                throw new OperationException($"'{change.Path}' is a folder, not a file.");

            var before = File.Exists(full) ? await File.ReadAllBytesAsync(full, cancellation) : null;
            CheckRevision(change, before);

            if (before == null ? change.Content == null : change.Content != null && before.AsSpan().SequenceEqual(change.Content))
                continue;

            files.Add((full, new JournalFile(project.Relative(full), Store(before), Store(change.Content)), change.Content));
        }

        if (files.Count == 0)
            return [];

        var document = Read();
        document.Entries.RemoveRange(document.Position, document.Entries.Count - document.Position);
        document.Entries.Add(new JournalEntry(
            Guid.NewGuid().ToString("n")[..8], DateTimeOffset.UtcNow, description, [.. files.Select(file => file.Journal)]));

        // The history is saved first: if this process dies half way, undo finds files that do
        // not match and says so, instead of the change being there with no record of it.
        Save(Trim(document with { Position = document.Entries.Count }));
        Apply([.. files.Select(file => (file.Full, file.Content))]);
        return [.. files.Select(file => file.Journal.Path)];
    }

    /// <summary>
    /// The revision of each file as this session last saw it, by full path. What a caller has not
    /// seen it cannot mean to replace or delete.
    /// </summary>
    public ConcurrentDictionary<string, string> Seen { get; } = new();

    public Task<(JournalEntry Done, IReadOnlyList<JournalEntry> Skipped)> UndoAsync(CancellationToken cancellation, bool skipBlocked = false) =>
        StepAsync(back: true, skipBlocked, cancellation);

    public Task<(JournalEntry Done, IReadOnlyList<JournalEntry> Skipped)> RedoAsync(CancellationToken cancellation, bool skipBlocked = false) =>
        StepAsync(back: false, skipBlocked, cancellation);

    /// <summary>What was changed after a moment and still stands, oldest first.</summary>
    public IReadOnlyList<string> Since(DateTimeOffset moment)
    {
        var document = Read();
        return [.. document.Entries.Take(document.Position).Where(entry => entry.At > moment).Select(entry => entry.Description)];
    }

    public (JournalEntry? Undo, JournalEntry? Redo) Next()
    {
        var document = Read();
        return (document.Position > 0 ? document.Entries[document.Position - 1] : null,
            document.Position < document.Entries.Count ? document.Entries[document.Position] : null);
    }

    /// <summary>What a file held before the latest change to it, or null if it did not exist.</summary>
    public byte[]? Before(string relativePath)
    {
        var document = Read();
        var latest = document.Entries.Take(document.Position).Reverse()
            .SelectMany(entry => entry.Files).FirstOrDefault(file => file.Path == relativePath);
        return latest?.Before is { } hash ? Load(hash) : null;
    }

    private async Task<(JournalEntry, IReadOnlyList<JournalEntry>)> StepAsync(bool back, bool skipBlocked, CancellationToken cancellation)
    {
        using var held = await state.LockAsync("files", LockPatience, cancellation);

        var verb = back ? "undo" : "redo";
        var document = Read();
        var skipped = new List<JournalEntry>();

        while (true)
        {
            if (back ? document.Position == 0 : document.Position == document.Entries.Count)
                throw new OperationException(skipped.Count == 0
                    ? $"There is nothing to {verb} in this project."
                    : $"Nothing beyond that can be {(back ? "undone" : "redone")} either, so nothing was changed or forgotten.");

            var entry = document.Entries[back ? document.Position - 1 : document.Position];
            var (writes, blocked) = Plan(entry, back);
            if (blocked == null)
            {
                Apply(writes);
                Save(document with { Position = document.Position + (back ? -1 : 1) });
                return (entry, skipped);
            }

            if (!skipBlocked)
                throw new OperationException(
                    $"Cannot {verb} '{entry.Description}': {blocked} has been changed since by something outside this history. "
                    + $"Nothing was touched. Set skipBlocked to true to leave that change as it is, forget it, and {verb} the next one instead.");

            skipped.Add(entry);
            document.Entries.Remove(entry);
            if (back)
                document = document with { Position = document.Position - 1 };
        }
    }

    // A file already in the state asked for needs nothing. That is how a change that was cut
    // off half way, after it was recorded, is taken back all the same.
    private (List<(string Full, byte[]? Content)> Writes, string? Blocked) Plan(JournalEntry entry, bool back)
    {
        var writes = new List<(string Full, byte[]? Content)>();
        foreach (var file in entry.Files)
        {
            var full = project.ResolveForWriting(file.Path);
            var present = File.Exists(full) ? Hash(File.ReadAllBytes(full)) : null;
            var (from, to) = back ? (file.After, file.Before) : (file.Before, file.After);
            if (present == to)
                continue;
            if (present != from)
                return (writes, file.Path);

            writes.Add((full, Load(to)));
        }

        return (writes, null);
    }

    private static void CheckRevision(FileChange change, byte[]? before)
    {
        if (change.ExpectedRevision == null)
            return;

        var actual = before == null ? null : RevisionOf(before);
        if (actual == change.ExpectedRevision)
            return;

        throw new OperationException(actual == null
            ? $"{change.Path} no longer exists, so revision '{change.ExpectedRevision}' cannot be changed."
            : $"{change.Path} has changed since revision '{change.ExpectedRevision}' was read; it is now '{actual}'. "
              + "Read it again and reapply the change. Nothing was written.");
    }

    private void Apply(IReadOnlyList<(string Full, byte[]? Content)> writes)
    {
        var done = new Stack<(string Full, byte[]? Content)>();
        try
        {
            // New content is in place before anything is deleted.
            foreach (var (full, content) in writes.OrderBy(write => write.Content == null))
            {
                var before = File.Exists(full) ? File.ReadAllBytes(full) : null;
                Replace(full, content);
                done.Push((full, before));
            }
        }
        catch
        {
            foreach (var (full, before) in done)
                Replace(full, before);
            throw;
        }

        foreach (var (full, content) in writes)
        {
            if (content == null)
                Seen.TryRemove(full, out _);
            else
                Seen[full] = RevisionOf(content);
        }
    }

    public static void Replace(string full, byte[]? content)
    {
        if (content == null)
        {
            File.Delete(full);
            return;
        }

        var folder = Path.GetDirectoryName(full)!;
        Directory.CreateDirectory(folder);
        var temporary = Path.Combine(folder, $".{Path.GetFileName(full)}.{Guid.NewGuid():n}.tmp");
        try
        {
            File.WriteAllBytes(temporary, content);
            if (!OperatingSystem.IsWindows() && File.Exists(full))
                File.SetUnixFileMode(temporary, File.GetUnixFileMode(full));
            File.Move(temporary, full, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private string DocumentPath => Path.Combine(state.History, "journal.json");

    // The history is a file like any other, so what it says is checked before it becomes a path.
    private string BlobPath(string hash) => hash.Length == 64 && hash.All(char.IsAsciiHexDigitLower)
        ? Path.Combine(state.History, "files", hash)
        : throw new OperationException("The undo history of this project is damaged, so this change cannot be undone or redone.");

    private Document Read()
    {
        if (!File.Exists(DocumentPath))
            return new Document(0, []);

        try
        {
            return JsonSerializer.Deserialize<Document>(File.ReadAllText(DocumentPath), OperationJson.Options)
                ?? new Document(0, []);
        }
        catch (JsonException)
        {
            // Losing undo is better than refusing every later write to the project.
            return new Document(0, []);
        }
    }

    private void Save(Document document) =>
        Replace(DocumentPath, JsonSerializer.SerializeToUtf8Bytes(document, OperationJson.Options));

    private Document Trim(Document document)
    {
        var entries = document.Entries;
        var position = document.Position;

        while (entries.Count > 1 && (entries.Count > MaxEntries || StoredBytes(entries) > MaxStoredBytes))
        {
            entries.RemoveAt(0);
            position--;
        }

        var kept = Hashes(entries).ToHashSet();
        foreach (var blob in Directory.EnumerateFiles(Path.Combine(state.History, "files")))
        {
            if (!kept.Contains(Path.GetFileName(blob)))
                File.Delete(blob);
        }

        return document with { Position = Math.Max(0, position) };
    }

    private long StoredBytes(List<JournalEntry> entries) =>
        Hashes(entries).Distinct().Select(BlobPath).Where(File.Exists).Sum(path => new FileInfo(path).Length);

    private static IEnumerable<string> Hashes(IEnumerable<JournalEntry> entries) =>
        entries.SelectMany(entry => entry.Files).SelectMany(file => new[] { file.Before, file.After }).OfType<string>();

    private static string Hash(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private string? Store(byte[]? content)
    {
        if (content == null)
            return null;

        var hash = Hash(content);
        if (!File.Exists(BlobPath(hash)))
            Replace(BlobPath(hash), content);
        return hash;
    }

    private byte[]? Load(string? hash)
    {
        if (hash == null)
            return null;

        return File.Exists(BlobPath(hash))
            ? File.ReadAllBytes(BlobPath(hash))
            : throw new OperationException("The stored copy of this change is missing, so it cannot be undone or redone.");
    }
}
