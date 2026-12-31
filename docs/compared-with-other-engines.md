<!-- Generated from site/pages/compare.md. Change that file, then run: dotnet run site/build.cs -- write -->

# Compared with other engines

Unscripted is small, young and 2D only. The engines below have years of use, large communities and many finished games behind them. For most projects led by a person, one of them is the safer choice.

It fits when an AI agent does most of the work, on a machine where nobody has an editor open, and you want the result to be plain C# that you own.

| Question | Unscripted | Godot | Unity | GDevelop | MonoGame | Phaser |
|---|---|---|---|---|---|---|
| Licence | [MIT](https://github.com/JoshuaPeddle/UnscriptedEngine/blob/master/LICENSE) | [MIT](https://godotengine.org/license/) | [Commercial, free below a revenue limit](https://unity.com/products/pricing-updates) | [MIT](https://github.com/4ian/GDevelop#license) | [Ms-PL and MIT](https://github.com/MonoGame/MonoGame/blob/develop/LICENSE.txt) | [MIT](https://github.com/phaserjs/phaser/blob/master/LICENSE.md) |
| 3D | no | yes | yes | [yes](https://github.com/4ian/GDevelop) | yes | no |
| You write | C# | GDScript, C# or C++ | C# | events, no code needed | C# | JavaScript or TypeScript |
| C# games in a browser | yes | [not in Godot 4](https://docs.godotengine.org/en/stable/tutorials/scripting/c_sharp/index.html) | yes | not C# | [preview](https://github.com/MonoGame/MonoGame#supported-platforms) | not C# |
| Agent tools over MCP | built in | [community projects](https://godotengine.org/asset-library/asset?filter=mcp) | [official, in its AI Assistant package](https://docs.unity3d.com/Packages/com.unity.ai.assistant@2.6/manual/integration/unity-mcp-get-started.html) | [official, in the desktop app](https://wiki.gdevelop.io/gdevelop5/interface/ai/mcp/) | [a small community project](https://github.com/jchambless/monogame-mcp) | [a small community project](https://github.com/Mlcastor/phaser-mcp) |
| An editor has to be open for them | no | depends on the project | [yes](https://docs.unity3d.com/Packages/com.unity.ai.assistant@2.6/manual/integration/unity-mcp-get-started.html) | [yes](https://wiki.gdevelop.io/gdevelop5/interface/ai/mcp/) | not checked | not checked |

Checked on 2026-12-29. Engines change. If something here is wrong or out of date, please [open an issue](https://github.com/JoshuaPeddle/UnscriptedEngine/issues).

## Choose something else when

- **You want 3D**, or a game for a console: Unity or Godot.
- **You want to build the game yourself in a visual editor**: Godot, Unity or GDevelop.
- **You do not want to touch code at all**: GDevelop.
- **You want a lot of tutorials, add-ons and people to ask**: any of them.
- **You need iPhone builds that are known to work**: Unity or MonoGame. In Godot, [C# games on iOS are experimental](https://docs.godotengine.org/en/stable/tutorials/scripting/c_sharp/index.html).
- **Your game is a web page first**: Phaser.
