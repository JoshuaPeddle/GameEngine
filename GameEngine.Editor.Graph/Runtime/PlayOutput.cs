using System.Text;

namespace GameEngine.Editor.Graph.Runtime;

// Reads what a game's process writes, whatever that is. A game can write as much as it likes, with
// no line break ever, so only the beginning of a line is kept. Behind `prefix` comes an answer to
// the editor, which is kept whole, and is found in the middle of a line too.
internal static class PlayOutput
{
    public const int KeptOfALine = 300;
    private const int LongestAnswer = 8 << 20;

    public static async Task ReadAsync(TextReader reader, string? prefix, Action<string> said, Action<string>? answered)
    {
        var buffer = new char[8192];
        var line = new StringBuilder();
        // How much of the prefix the last characters are.
        int matched = 0;
        bool isAnswer = false, isTooLong = false;
        while (await reader.ReadAsync(buffer) is > 0 and var read)
            for (int i = 0; i < read; i++)
            {
                char c = buffer[i];
                if (c == '\n') { End(); continue; }
                if (isAnswer)
                {
                    if (line.Length < LongestAnswer) line.Append(c); else isTooLong = true;
                    continue;
                }
                if (line.Length < KeptOfALine) line.Append(c);
                if (prefix == null) continue;
                matched = c == prefix[matched] ? matched + 1 : c == prefix[0] ? 1 : 0;
                if (matched < prefix.Length) continue;
                string before = line.Length >= KeptOfALine ? line.ToString() : line.ToString(0, line.Length - prefix.Length);
                if (before.Length > 0) said(before);
                line.Clear();
                isAnswer = true;
            }
        if (line.Length > 0) End();

        void End()
        {
            string text = line.ToString().TrimEnd('\r');
            if (isAnswer) { if (!isTooLong) answered!(text); }
            else if (text.Length > 0) said(text);
            line.Clear();
            matched = 0;
            (isAnswer, isTooLong) = (false, false);
        }
    }
}
