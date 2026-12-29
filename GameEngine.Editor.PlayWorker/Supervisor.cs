using System.ComponentModel;
using System.Diagnostics;

namespace GameEngine.Editor.PlayWorker;

// Runs one program and never outlives whoever asked for it. The caller holds the other end of
// stdin; however it goes away, even killed outright, the pipe closes, and the program and
// everything it started are stopped. No operating system but Linux offers that by itself.
public static class Supervisor
{
    public const string Argument = "--supervise";
    public const string CannotStart = "@cannot-start";
    public const int CannotStartCode = 127;

    internal static int Run(string program, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardInput = true };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        Process child;
        try
        {
            child = Process.Start(start)!;
        }
        catch (Win32Exception)
        {
            Console.Error.WriteLine(CannotStart);
            return CannotStartCode;
        }

        child.StandardInput.Close();

        new Thread(() =>
        {
            var ignored = new byte[256];
            using var caller = Console.OpenStandardInput();
            while (caller.Read(ignored) > 0)
            {
            }

            try
            {
                child.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            Environment.Exit(1);
        })
        { IsBackground = true, Name = "watch-caller" }.Start();

        child.WaitForExit();
        return child.ExitCode;
    }
}

// Text that had to be shortened says so, and by how much, so nobody mistakes it for all of it.
public static class Shortened
{
    public static string To(string text, int length) =>
        text.Length <= length ? text : $"{text[..length]}... ({text.Length - length} more characters)";
}
