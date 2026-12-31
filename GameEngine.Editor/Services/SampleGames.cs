using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using GameEngine.Core;
using GameEngine.Editor.Operations.Projects;

namespace GameEngine.Editor.Services
{
    /// <summary>A small finished game that comes with the editor, to play and to take apart.</summary>
    public sealed record SampleGame(string Key, string Title, string Line, string Scene)
    {
        public Uri Picture => new($"avares://GameEngine.Editor/Assets/Samples/{Key}.png");
    }

    /// <summary>
    /// The samples are scenes of GameEngine.Demo, packed into this assembly with the pictures they
    /// use. Opening one makes an ordinary game from the template, which is the reader's own copy.
    /// </summary>
    public static class SampleGames
    {
        private const string Root = "Samples/";

        public static IReadOnlyList<SampleGame> All { get; } =
        [
            new("AstralRelay", "Astral Relay", "Light the relays, dodge the hunters, reach the gate.", "SceneAstralRelay"),
            new("VoidSiege", "Void Siege", "Hold the arena against five waves. Space begins.", "SceneVoidSiege"),
            new("FallingBlocks", "Falling Blocks", "Turn them, drop them, fill the rows.", "SceneTetris"),
            new("Snake", "Snake", "The smallest one, best to read first. Steer with W A S D.", "SceneSnake")
        ];

        public static string FolderFor(string settingsFolder) => Path.Combine(settingsFolder, "Samples");

        /// <summary>Makes the game if it is not there yet. What was changed in it before is kept.</summary>
        public static async Task<NewProjectResult> PrepareAsync(SampleGame sample, string folder, EnginePackages? packages)
        {
            var projectFile = ProjectCreator.ProjectPathFor(folder, sample.Key);
            // There from before the game is made until it is whole. A full disk or a crash in between
            // would otherwise leave an empty game that is taken for the sample from then on.
            var unfinished = Path.Combine(folder, $"{sample.Key}.unfinished");
            var isThere = File.Exists(projectFile);
            if (isThere && !File.Exists(unfinished))
                return new NewProjectResult(true, $"Opened {sample.Title}.", projectFile);

            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(unfinished, string.Empty);
            var made = isThere
                ? new NewProjectResult(true, $"Opened {sample.Title}.", projectFile)
                : await ProjectCreator.CreateAsync(folder, sample.Key, packages, empty: true);
            if (made.ProjectPath == null)
                return made;

            Fill(sample, Path.GetDirectoryName(made.ProjectPath)!);
            File.Delete(unfinished);
            return made;
        }

        /// <summary>Puts the sample's scene, pictures and list of pictures into an empty game.</summary>
        public static void Fill(SampleGame sample, string gameFolder)
        {
            var code = new List<string>();
            var assets = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in Names(sample))
            {
                // Every version of a game starts with its MainScene, so the sample's own scene becomes that.
                var file = name[(Root + sample.Key).Length..].TrimStart('/').Replace($"{sample.Scene}.cs", "MainScene.cs");
                var target = Path.Combine(gameFolder, file.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (file.EndsWith(".cs", StringComparison.Ordinal))
                {
                    var text = ReadText(name).Replace("namespace GameEngine.Demo", $"namespace {sample.Key}")
                        .Replace(sample.Scene, "MainScene")
                        // The demo goes back to its menu, which a single game does not have.
                        .Replace("new SceneMenu()", "new MainScene()");
                    code.Add(text);
                    File.WriteAllText(target, text);
                }
                else
                {
                    using var from = Open(name);
                    using var to = File.Create(target);
                    from.CopyTo(to);
                    assets.Add(file["assets/".Length..]);
                }
            }

            WriteManifest(gameFolder, assets, string.Concat(code));
        }

        // Of the demo's list only what this game has files for and uses.
        private static void WriteManifest(string gameFolder, HashSet<string> assets, string code)
        {
            var all = JsonNode.Parse(ReadText(Root + "assets.json"))!;
            var textures = all["textures"]!.AsObject().Where(texture => assets.Contains(texture.Value!.GetValue<string>())).ToList();
            var animations = all["animations"]!.AsObject()
                .Where(animation => textures.Any(texture => texture.Key == animation.Value!["texture"]!.GetValue<string>()));
            // Asked for by name, or by a name that is put together from the part it begins with.
            animations = animations.Where(animation => code.Contains($"\"{animation.Key}\"")
                || NameStarts.Matches(code).Any(match => animation.Key.StartsWith(match.Groups["start"].Value, StringComparison.Ordinal)));
            var sounds = all["sounds"]!.AsObject().Where(sound => assets.Contains(sound.Value!.GetValue<string>()));
            var manifest = new JsonObject
            {
                ["$schema"] = "./assets.schema.json",
                ["textures"] = new JsonObject(textures.Select(texture => KeyValuePair.Create(texture.Key, (JsonNode?)texture.Value!.DeepClone()))),
                ["animations"] = new JsonObject(animations.Select(animation => KeyValuePair.Create(animation.Key, (JsonNode?)animation.Value!.DeepClone()))),
                ["sounds"] = new JsonObject(sounds.Select(sound => KeyValuePair.Create(sound.Key, (JsonNode?)sound.Value!.DeepClone())))
            };
            File.WriteAllText(Path.Combine(gameFolder, AssetManifest.DefaultFileName), manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        }

        // "Start" + something, and $"Start{something}".
        private static readonly Regex NameStarts = new("\"(?<start>\\w+)\" \\+|\\$\"(?<start>\\w+)\\{");

        private static IEnumerable<string> Names(SampleGame sample) =>
            Assembly.GetManifestResourceNames().Where(name => name.StartsWith($"{Root}{sample.Key}/", StringComparison.Ordinal));

        private static Assembly Assembly => typeof(SampleGames).Assembly;

        private static Stream Open(string name) => Assembly.GetManifestResourceStream(name) ?? throw new FileNotFoundException(name);

        private static string ReadText(string name)
        {
            using var reader = new StreamReader(Open(name));
            return reader.ReadToEnd();
        }
    }
}
