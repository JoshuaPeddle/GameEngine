using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using System;

namespace GameEngine.Runner.Avalonia
{
    public static class DesktopGame
    {
        /// <summary>The exit code of a game that found no screen to open its window on.</summary>
        public const int NoScreen = 3;

        /// <summary>
        /// Runs a game in a window until it is closed. Without a screen, as over a remote shell or on
        /// a Mac whose display is asleep, it says so and ends with <see cref="NoScreen"/>.
        /// </summary>
        public static int StartGame(this AppBuilder builder, string[] args)
        {
            try
            {
                return builder.StartWithClassicDesktopLifetime(args);
            }
            catch (Exception problem) when (IsAboutTheScreen(problem))
            {
                Console.Error.WriteLine(
                    "This game needs a screen to open its window on, and there is none that is awake. "
                    + "Wake the display or start it from a desktop session. To play it without a window, "
                    + $"use its tests or the editor's play operations. ({problem.Message.Split('\n')[0]})");
                return NoScreen;
            }
        }

        // Avalonia has no exception of its own for this. These are what it says on a Mac without an
        // active display, on Linux without an X server, and on one that does not even have X's library.
        internal static bool IsAboutTheScreen(Exception? problem) =>
            problem != null
            && (problem.Message.Contains("RenderTimer", StringComparison.OrdinalIgnoreCase)
                || problem.Message.Contains("XOpenDisplay", StringComparison.OrdinalIgnoreCase)
                || (problem is DllNotFoundException && problem.Message.Contains("libX11", StringComparison.Ordinal))
                || IsAboutTheScreen(problem.InnerException));
    }
}
