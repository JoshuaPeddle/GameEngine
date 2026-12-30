using System.ComponentModel;
using System.IO.Enumeration;
using System.Text;
using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Operations.Workspace;
using GameEngine.Editor.PlayWorker;
using SkiaSharp;

namespace GameEngine.Editor.Operations.Surface;

public sealed record TextReplacement
{
    [Description("Exact text to find, including indentation. It has to occur exactly once unless 'all' is true.")]
    public required string Find { get; init; }

    [Description("Text to put in its place. Empty deletes it.")]
    public required string Replace { get; init; }

    [Description("Replace every occurrence.")]
    public bool? All { get; init; }
}

internal sealed class FileOperations(EditorSession session)
{
    private const int MaxTextBytes = 2 * 1024 * 1024;
    private const int MaxImageBytes = 1024 * 1024;
    private const int DefaultLines = 400;
    private const int MaxCharacters = 30_000;
    private const int MaxMatches = 200;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    [Operation("files_find", "List or search files", ReadOnly = true, Idempotent = true)]
    [Description("Lists the project's files, or with 'text' the lines that contain it. Build output and git's own files are left out.")]
    public OperationResult Find(
        [Description("Only files whose path matches, where * matches anything. Example: *.cs or src/MyGame/levels/*.")] string? pattern = null,
        [Description("Only lines containing this, ignoring case.")] string? text = null)
    {
        var project = session.Require();
        var files = project.Files.Files()
            .Select(file => (Full: file, Path: project.Files.Relative(file)))
            .Where(file => pattern == null
                || FileSystemName.MatchesSimpleExpression(pattern, file.Path)
                || FileSystemName.MatchesSimpleExpression(pattern, Path.GetFileName(file.Path)))
            .ToList();

        if (text == null)
        {
            return OperationResult.Of($"{files.Count} files.", new
            {
                files = files.Take(MaxMatches * 2).Select(file => new { file.Path, bytes = new FileInfo(file.Full).Length }),
                notShown = files.Count > MaxMatches * 2 ? files.Count - MaxMatches * 2 : (int?)null
            });
        }

        var matches = new List<object>();
        var total = 0;
        foreach (var file in files.Where(file => new FileInfo(file.Full).Length <= MaxTextBytes))
        {
            if (TryDecode(File.ReadAllBytes(file.Full)) is not { } content)
                continue;

            var number = 0;
            foreach (var line in content.Split('\n'))
            {
                number++;
                if (!line.Contains(text, StringComparison.OrdinalIgnoreCase))
                    continue;

                total++;
                if (matches.Count < MaxMatches)
                    matches.Add(new { file.Path, line = number, text = Shortened.To(line.Trim(), 240) });
            }
        }

        return OperationResult.Of($"{total} matching lines.", new { matches, notShown = total > matches.Count ? total - matches.Count : (int?)null });
    }

    [Operation("files_read", "Read a file", ReadOnly = true, Idempotent = true)]
    [Description("Reads a text file, or shows an image. 'complete' says whether the end of the file was reached; if not, go on from 'nextLine', and from 'nextCharacter' when a very long line was cut. The 'revision' can be given when changing the file, to be sure nobody else did in between.")]
    public OperationResult Read(
        [Description("Path relative to the project, like src/MyGame/MainScene.cs.")] string path,
        [Description("First line to return, from 1.")] int? fromLine = null,
        [Description("Most lines to return. Defaults to 400.")] int? lines = null,
        [Description("Where in the first line to start, from 1. Only for a line that was cut before.")] int? fromCharacter = null)
    {
        var project = session.Require();
        var full = Existing(project, path);
        if (new FileInfo(full).Length > MaxTextBytes && !IsImage(full))
            throw new OperationException($"{path} is larger than {MaxTextBytes / 1024 / 1024} MB, too large to read here.");

        var bytes = File.ReadAllBytes(full);
        var revision = ChangeJournal.RevisionOf(bytes);
        project.Journal.Seen[full] = revision;

        if (IsImage(full))
            return ShowImage(path, bytes, revision);

        var content = TryDecode(bytes) ?? throw new OperationException($"{path} is not a text file or an image ({bytes.Length} bytes).");
        if (fromLine is < 1 || lines is < 1 || fromCharacter is < 1)
            throw new OperationException("fromLine, lines and fromCharacter have to be 1 or more.");

        var all = content.Split('\n');
        var line = (fromLine ?? 1) - 1;
        if (line >= all.Length)
            throw new OperationException($"{path} has {all.Length} lines, so there is no line {fromLine}.");

        var offset = (fromCharacter ?? 1) - 1;
        if (offset > all[line].Length)
            throw new OperationException($"Line {line + 1} of {path} has {all[line].Length} characters, so there is no character {fromCharacter}.");

        var shown = new StringBuilder();
        var first = line;
        var cut = false;
        while (line < all.Length && line - first < (lines ?? DefaultLines))
        {
            var rest = all[line].Length - offset;
            var room = MaxCharacters - shown.Length;
            if (rest < room)
            {
                shown.Append(all[line], offset, rest);
                if (++line < all.Length)
                    shown.Append('\n');
                offset = 0;
                continue;
            }

            // A line that fits in one answer is kept whole for the next one; only a longer one is cut.
            if (shown.Length > 0 && rest < MaxCharacters)
                break;

            var end = offset + room;
            if (char.IsHighSurrogate(all[line][end - 1]))
                end--;
            shown.Append(all[line], offset, end - offset);
            offset = end;
            cut = true;
            break;
        }

        var complete = line == all.Length;
        return OperationResult.Of(
            $"Read {path}, lines {first + 1} to {(cut ? line + 1 : line)} of {all.Length}"
            + $"{(cut ? $"; line {line + 1} only up to character {offset} of {all[line].Length}" : string.Empty)}.", new
            {
                path = project.Files.Relative(full),
                revision,
                text = shown.ToString(),
                complete,
                nextLine = complete ? (int?)null : line + 1,
                nextCharacter = cut ? offset + 1 : (int?)null
            });
    }

    [Operation("files_write", "Create or replace a file", Destructive = true)]
    [Description("Writes a whole text file. A file that already exists is only replaced if this session has read or written it as it now is, so nobody else's change is lost. Level files and assets.json are checked by the engine's own rules first and refused with the reason. Undoable.")]
    public async Task<OperationResult> Write(
        [Description("Path relative to the project. Missing folders are made.")] string path,
        [Description("The complete new content.")] string content,
        [Description("Refuse if the file is no longer at this revision.")] string? revision = null,
        CancellationToken cancellation = default)
    {
        var project = session.Require();
        var full = project.Files.ResolveForWriting(path);
        var exists = File.Exists(full);
        if (exists)
            revision ??= LastSeen(project, full, path);

        ContentCheck.RequireValid(project, path, content);
        var changed = await project.Journal.CommitAsync(
            $"{(exists ? "replace" : "create")} {path}", [new FileChange(path, StrictUtf8.GetBytes(content), revision)], cancellation);

        return Written(project, full, changed.Count == 0 ? $"{path} already had that content." : $"{(exists ? "Replaced" : "Created")} {path}.");
    }

    [Operation("files_edit", "Change part of a file", Destructive = true)]
    [Description("Replaces exact pieces of text in a file. All replacements are made or none. Level files and assets.json are checked before they are saved. Undoable.")]
    public async Task<OperationResult> Edit(
        [Description("Path relative to the project.")] string path,
        [Description("Replacements, made in order.")] TextReplacement[] edits,
        [Description("Refuse if the file is no longer at this revision.")] string? revision = null,
        CancellationToken cancellation = default)
    {
        var project = session.Require();
        var full = Existing(project, path);
        var bytes = await File.ReadAllBytesAsync(full, cancellation);
        var content = TryDecode(bytes) ?? throw new OperationException($"{path} is not a text file.");
        if (edits.Length == 0)
            throw new OperationException("Give at least one edit.");

        // Editors on Windows leave CRLF behind; a caller who read the text as lines should not
        // have to know that to match it.
        var windowsLines = content.Contains("\r\n");
        for (var index = 0; index < edits.Length; index++)
        {
            var find = windowsLines ? ToWindowsLines(edits[index].Find) : edits[index].Find;
            var replace = windowsLines ? ToWindowsLines(edits[index].Replace) : edits[index].Replace;
            if (find.Length == 0)
                throw new OperationException($"edits[{index}].find is empty.");

            var count = content.Split(find).Length - 1;
            if (count == 0)
                throw new OperationException($"edits[{index}].find does not occur in {path}. Read the file again and copy the text exactly. Nothing was written.");
            if (count > 1 && edits[index].All != true)
                throw new OperationException($"edits[{index}].find occurs {count} times in {path}. Include more of the text around it, or set all to true. Nothing was written.");

            content = content.Replace(find, replace);
        }

        ContentCheck.RequireValid(project, path, content);
        var changed = await project.Journal.CommitAsync(
            $"edit {path}", [new FileChange(path, StrictUtf8.GetBytes(content), revision ?? ChangeJournal.RevisionOf(bytes))], cancellation);

        return Written(project, full, changed.Count == 0 ? $"{path} did not change." : $"Edited {path}.");
    }

    [Operation("files_delete", "Delete files", Destructive = true)]
    [Description("Deletes files from the project: code, levels, images, sounds. As with replacing, each file has to be as this session last read or wrote it. Undoable. Fix what referred to them, such as entries in assets.json.")]
    public async Task<OperationResult> Delete(
        [Description("Paths relative to the project.")] string[] paths, CancellationToken cancellation = default)
    {
        var project = session.Require();
        if (paths.Length == 0)
            throw new OperationException("Give at least one path.");

        var deletions = paths.Select(path => new FileChange(path, null, LastSeen(project, Existing(project, path), path))).ToArray();

        var named = paths.Length == 1 ? paths[0] : $"{paths.Length} files";
        var changed = await project.Journal.CommitAsync($"delete {named}", deletions, cancellation);
        return OperationResult.Of($"Deleted {named}.", new { changed });
    }

    [Operation("files_move", "Move or rename a file", Destructive = false)]
    [Description("Moves or renames one file inside the project, of any kind. Refuses to overwrite. Undoable. Text that refers to the old path is not changed.")]
    public async Task<OperationResult> Move(string from, string to, CancellationToken cancellation = default)
    {
        var project = session.Require();
        var source = Existing(project, from);
        if (File.Exists(project.Files.ResolveForWriting(to)))
            throw new OperationException($"{to} already exists.");

        var changed = await project.Journal.CommitAsync($"move {from} to {to}",
            [new FileChange(to, await File.ReadAllBytesAsync(source, cancellation)), new FileChange(from, null)], cancellation);
        return OperationResult.Of($"Moved {from} to {to}.", new { changed });
    }

    private static string LastSeen(OpenProject project, string full, string path) =>
        project.Journal.Seen.TryGetValue(full, out var revision)
            ? revision
            : throw new OperationException($"{path} already exists and has not been read in this session, so it may hold something nobody here knows about. Read it first.");

    internal static string Existing(OpenProject project, string path)
    {
        var full = project.Files.ResolveForReading(path);
        if (File.Exists(full))
            return full;

        if (Directory.Exists(full))
            throw new OperationException($"{path} is a folder. List it with files_find and the pattern '{path.TrimEnd('/')}/*'.");

        var name = Path.GetFileName(path);
        var alike = project.Files.Files().Select(project.Files.Relative)
            .Where(file => Path.GetFileName(file).Equals(name, StringComparison.OrdinalIgnoreCase)).Take(5).ToArray();
        throw new OperationException($"{path} does not exist.{(alike.Length > 0 ? $" Did you mean {string.Join(" or ", alike)}?" : string.Empty)}");
    }

    private static OperationResult Written(OpenProject project, string full, string summary)
    {
        var revision = ChangeJournal.RevisionOf(full)!;
        project.Journal.Seen[full] = revision;
        return OperationResult.Of(summary, new { path = project.Files.Relative(full), revision });
    }

    private static OperationResult ShowImage(string path, byte[] bytes, string revision)
    {
        using var bitmap = SKBitmap.Decode(bytes) ?? throw new OperationException($"{path} is not an image that can be read.");
        var described = new { path, revision, width = bitmap.Width, height = bitmap.Height, bytes = bytes.Length };
        var type = Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
        return bytes.Length > MaxImageBytes || Path.GetExtension(path).Equals(".bmp", StringComparison.OrdinalIgnoreCase)
            ? OperationResult.Of($"{path} is {bitmap.Width}x{bitmap.Height}; not shown, because of its size or format.", described)
            : OperationResult.Of($"{path} is {bitmap.Width}x{bitmap.Height}.", described, [new OperationImage(path, bytes, type)]);
    }

    private static bool IsImage(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp";

    private static string? TryDecode(byte[] bytes)
    {
        if (bytes.AsSpan().Contains((byte)0))
            return null;

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private static string ToWindowsLines(string text) => text.Replace("\r\n", "\n").Replace("\n", "\r\n");

}
