---
title: Write a game in C#
description: Start a 2D game by hand in C# with {{name}}. An ordinary .NET 10 project, scenes in C#, levels in JSON, tests without a window.
---
# Write a game in C\#

You do not need an AI agent. A {{name}} game is an ordinary .NET 10 project that you can open in Rider, Visual Studio or VS Code.

The code lives in the `GameEngine` namespaces, such as `GameEngine.Core`, whatever the product is called.

## Make a project

First [install the tool]({{site}}agents.md#1-install). It can make a project from the command line, with no agent:

{{#published}}
```bash
{{command}} --projects ~/Games project_create '{ "name": "MyGame" }'
cd ~/Games/MyGame
dotnet run --project src/MyGame.Desktop
```
{{/published}}
{{^published}}
```bash
dotnet run --project GameEngine.Editor.Cli -- --projects ~/Games --engine-packages ~/.{{command}}/mcp/engine-packages project_create '{ "name": "MyGame" }'
cd ~/Games/MyGame
dotnet run --project src/MyGame.Desktop
```

Run the first line in the folder you cloned.
{{/published}}

You get a small playable game with desktop, browser, Android and iOS versions, a test project, and a GitHub Actions workflow that builds every version when you push a tag. The project carries its own copy of the engine, so it builds on another computer too.

| Version | It also needs |
|---|---|
| Desktop | nothing |
| Browser | `dotnet workload install wasm-tools` |
| Android | `dotnet workload install android`, and a JDK |
| iOS | `dotnet workload install ios`, and Xcode on a Mac. No iPhone build has been proven yet. |

## A scene

A scene makes entities in `Initialize` and reacts in `Update`, which runs every frame after movement and collisions.

```csharp
public class MyScene : Scene
{
    public override int VirtualWidth => 800;
    public override int VirtualHeight => 600;

    public override void Initialize(EntityManager entities, InputManager input,
        AudioSystem? audio, Action<Scene?> resetScene)
    {
        var player = entities.CreateEntity("player")
            .With(new CTransform(new Vec2(100, 100)))
            .With(new CAnimation(LoadAssets().GetAnimation("PlayerIdle")))
            .With(new CBoundingBox(new Vec2(32, 32), blockVision: false, blockMove: false))
            .With(new CMovement(600, 250))
            .With<CInput>();

        input.MapDirections(player);
        input.OnPressed(GeKeys.R, () => ChangeScene(new MyScene()));
    }

    public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
    {
        foreach (var contact in systems.Get<PhysicsSystem>().CollisionEvents)
        {
            if (contact.TryMatch("player", "coin", out var player, out var coin))
                coin.Destroy();
        }
    }
}
```

Coordinates are virtual: the scene says how big it is, and the engine fits it to the window. Time is in seconds.

## What helps you

- **Tests without a window.** `dotnet test` starts your scenes in a real engine and plays them step by step.
- **Compiler warnings** for common mistakes in game code, `GAME001` to `GAME007`: [the list]({{repo}}/blob/master/docs/20-analyzer.md).
- **Reports that name slow code**, with who asked for it: [script reports]({{repo}}/blob/master/docs/19-script-reports.md).
- **Strict files.** A level or `assets.json` with a typo is refused with the names that are allowed.
- **An editor** for levels, pictures and code that reloads scenes while you type: `dotnet run --project GameEngine.Editor.Desktop` in a clone of the repository.

## Read next

- [Engine reference]({{repo}}/blob/master/docs/engine-reference.md): components, input, assets, level files, embedding
- [Scripting guide]({{repo}}/blob/master/docs/16-scripting.md)
- [Visual effects]({{repo}}/blob/master/docs/12-render-effects.md) and the [UI kit]({{repo}}/blob/master/docs/13-ui-kit.md)
- [Phones]({{repo}}/blob/master/docs/09-mobile-platforms.md) and [sound]({{repo}}/blob/master/docs/11-platform-audio.md)
