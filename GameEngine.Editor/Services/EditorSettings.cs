using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace GameEngine.Editor.Services
{
    /// <summary>
    /// What the editor remembers about itself between two starts: how large its parts are and which
    /// switches are on. Losing it costs nothing but that, so problems with the file are not reported.
    /// </summary>
    public sealed class EditorSettings
    {
        private readonly string _file;
        private Dictionary<string, double> _values;

        public EditorSettings(string folder)
        {
            Folder = folder;
            _file = Path.Combine(folder, "layout.json");
            _values = Read(_file);
        }

        /// <summary>Where the editor keeps its own files. Tests put it somewhere else.</summary>
        public static EditorSettings Current { get; set; } =
            new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GameEngine.Editor"));

        public string Folder { get; }

        public double? Get(string key) => _values.TryGetValue(key, out var value) && double.IsFinite(value) ? value : null;

        public void Set(string key, double value) => _values[key] = value;

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(_file, JsonSerializer.Serialize(_values, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
            {
            }
        }

        private static Dictionary<string, double> Read(string file)
        {
            try
            {
                return File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(file)) ?? [] : [];
            }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or JsonException)
            {
                return [];
            }
        }
    }
}
