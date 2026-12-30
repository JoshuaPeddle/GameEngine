# {{name}} engine packages

These packages are parts of [{{name}}]({{site}}), a free, MIT licensed 2D game engine for .NET. A game made with its tool already has the ones it needs.

| Package | What it is |
|---|---|
| `GameEngine.Core` | The engine: entities, components, systems, input, levels and drawing with SkiaSharp. No UI framework. |
| `GameEngine.Runner.Avalonia` | `GameView`, an Avalonia control that shows a game |
| `GameEngine.Audio.Sdl` | Desktop sound: WAV, OGG and MP3. ARM Linux needs SDL2 installed; elsewhere it comes with the package. |
| `GameEngine.UI.Avalonia` | Buttons, panels and themes for games |
| `GameEngine.Templates` | The `dotnet new` template for a game |

- [Write a game in C#]({{site}}csharp/)
- [Engine reference]({{repo}}/blob/master/docs/engine-reference.md)
- [Source]({{repo}}) and [issues]({{repo}}/issues)
