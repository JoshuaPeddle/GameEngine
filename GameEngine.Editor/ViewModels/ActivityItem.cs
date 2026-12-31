using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Editor.Operations.Workspace;
using ReactiveUI;

namespace GameEngine.Editor.ViewModels
{
    /// <summary>One thing that was done to the project, by an assistant or by a person here.</summary>
    public sealed class ActivityItem(ActivityEvent done, bool isNew) : ReactiveObject
    {
        public const string SavedHere = "editor_save";
        public const string UndoneHere = "editor_undo";

        public ActivityEvent Done { get; } = done;

        public DateTimeOffset At => Done.At;

        public string Text => Done.Summary;

        public bool Succeeded => Done.Succeeded;

        public bool IsNew { get; } = isNew;

        public string Time => At.ToLocalTime().ToString("HH:mm:ss");

        public IReadOnlyList<string> Files => Done.Files;

        public bool HasFiles => Files.Count > 0;

        public string FilesText => string.Join("\n", Files);

        public bool IsByPerson => Done.Operation is SavedHere or UndoneHere;

        public string Who => IsByPerson ? "Your latest step" : "Latest step";

        /// <summary>One small word to scan the list by, as on the cards of the logic graph.</summary>
        public string Kind => Done.Operation switch
        {
            SavedHere or UndoneHere => "YOU",
            "undo" or "redo" => "UNDO",
            "asset_add" => Files.Any(file => file.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)) ? "SOUND" : "ART",
            "tests_run" => "TEST",
            var name when name.StartsWith("level_", StringComparison.Ordinal) => "LEVEL",
            var name when name.StartsWith("files_", StringComparison.Ordinal) => Files.Count == 0 || Files.Any(file => file.EndsWith(".cs", StringComparison.Ordinal)) ? "CODE" : "FILE",
            var name when name.StartsWith("play_", StringComparison.Ordinal) => "PLAY",
            var name when name.StartsWith("project_", StringComparison.Ordinal) => "GAME",
            var name when name.StartsWith("release_", StringComparison.Ordinal) => "RELEASE",
            "game_build" => "BUILD",
            _ => "STEP"
        };

        /// <summary>How long ago something was, in the words a person would use.</summary>
        public static string Ago(TimeSpan past) => past.TotalSeconds switch
        {
            < 5 => "just now",
            < 60 => $"{(int)past.TotalSeconds} seconds ago",
            < 120 => "a minute ago",
            < 3600 => $"{(int)past.TotalMinutes} minutes ago",
            < 7200 => "an hour ago",
            < 86400 => $"{(int)past.TotalHours} hours ago",
            < 172800 => "yesterday",
            _ => $"{(int)past.TotalDays} days ago"
        };
    }
}
