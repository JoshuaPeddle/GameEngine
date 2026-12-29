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
    public async Task<IReadOnlyList<string>> CommitAsync(
        string description, IReadOnlyList<FileChange> changes, CancellationToken cancellation)
    {
        using var held = await state.LockAsync("files", LockPatience, cancellation);

        var files = new List<(string Full, JournalFile Journal, byte[]? Content)>();
        foreach (var change in changes)
        {
            var full = project.ResolveForWriting(change.Path);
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

    public Task<JournalEntry> UndoAsync(CancellationToken cancellation) => StepAsync(back: true, cancellation);

    public Task<JournalEntry> RedoAsync(CancellationToken cancellation) => StepAsync(back: false, cancellation);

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
        return latest?.Before is { } hash && File.Exists(BlobPath(hash)) ? File.ReadAllBytes(BlobPath(hash)) : null;
    }

    private async Task<JournalEntry> StepAsync(bool back, CancellationToken cancellation)
    {
        using var held = await state.LockAsync("files", LockPatience, cancellation);

        var document = Read();
        if (back ? document.Position == 0 : document.Position == document.Entries.Count)
            throw new OperationException(back ? "There is nothing to undo in this project." : "There is nothing to redo in this project.");

        var entry = document.Entries[back ? document.Position - 1 : document.Position];
        var verb = back ? "undo" : "redo";
        var writes = new List<(string Full, byte[]? Content)>();

        foreach (var file in entry.Files)
        {
            var full = project.ResolveForWriting(file.Path);
            var present = File.Exists(full) ? Hash(await File.ReadAllBytesAsync(full, cancellation)) : null;
            if (present != (back ? file.After : file.Before))
                throw new OperationException(
                    $"Cannot {verb} '{entry.Description}': {file.Path} has been changed since by something outside this history. "
                    + "Nothing was touched. Edit the file directly instead.");

            writes.Add((full, Load(back ? file.Before : file.After)));
        }

        Apply(writes);
        Save(document with { Position = document.Position + (back ? -1 : 1) });
        return entry;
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

    private static void Apply(IReadOnlyList<(string Full, byte[]? Content)> writes)
    {
        var done = new Stack<(string Full, byte[]? Content)>();
        try
        {
            foreach (var (full, content) in writes)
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

    private string BlobPath(string hash) => Path.Combine(state.History, "files", hash);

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
