# Compiler warnings for common mistakes

2026-12-29. Finding `GE-223`, proposal 7 of [16-scripting.md](16-scripting.md).

The engine ships a Roslyn analyzer. It warns, as the game compiles, about mistakes that compile and
run but do something else, or that load or search the same thing in every frame. Each rule stays
silent unless the code leaves no doubt, because an agent does what a warning tells it to. A name or
a value it cannot trace to where it is written is one it does not judge. [Script reports](19-script-reports.md) cover what
can only be seen while a game runs.

## Get it

- **From the package:** nothing to do in a project that references `GameEngine.Core` itself, as the
  template's game does. A project that only gets it through another package or project has no rules.
- **From source**, as a project reference: add this to the game's project file.

  ```xml
  <Import Project="path/to/GameEngine/GameEngine.Analyzers/FromSource.targets" />
  ```

It needs the .NET 10 SDK or later. Nothing is added to the built game.

## Which rules fail a build

| Rules | With `TreatWarningsAsErrors`, which the template sets |
|---|---|
| GAME001, GAME003, GAME005 | Fail the build |
| GAME002, GAME004, GAME006, GAME007 | Stay warnings |

The second group has only met this repository's games and one other. They never fail a build
unasked, wherever the engine is used, until they have proved themselves on more. To the compiler
they are suggestions, which `dotnet build` does not print, and a step in `GameEngine.Core.targets`
raises each to a warning when that cannot fail the build:

- **`-p:WarningsNotAsErrors=...`** on the command line does not change that.
- **`-warnaserror`** on the command line turns every warning into an error, so under it they stay
  suggestions and are not printed. Build once without it to see them.
- **A build large enough for MSBuild to share between processes** may compile the game in one that
  is not told about `-warnaserror`. There too they are not printed. Building the game's own project
  always prints them.
- **A severity in `.editorconfig` wins:** `dotnet_diagnostic.GAME002.severity = error` makes that rule
  fail the build, and `none` turns it off. With `TreatWarningsAsErrors`, `warning` fails it too. The
  same goes for a rule named in `WarningsAsErrors`.

Turn any rule off with `<NoWarn>$(NoWarn);GAME004</NoWarn>`, with
`dotnet_diagnostic.GAME004.severity = none` in `.editorconfig`, or for one place with
`#pragma warning disable GAME004`. To keep one of the first group from failing the build, add it to
`WarningsNotAsErrors`.

## The rules

| Rule | Warns about | Fix offered |
|---|---|---|
| [GAME001](#game001) | An asset name the manifest does not declare | Yes, for a near miss |
| [GAME002](#game002) | A tag that is a near miss for one the project creates | Yes |
| [GAME003](#game003) | A `oneShot` callback that ignores the release, so it runs twice | No |
| [GAME004](#game004) | A `oneShot` callback that only filters out the release | Yes, when the keys are mapped first |
| [GAME005](#game005) | `entity.Active = true` | No |
| [GAME006](#game006) | Loading the same thing again in every frame | No |
| [GAME007](#game007) | Walking every entity to pick out a tag or a component | No |

### GAME001

`GetAnimation`, `GetTexture` or `GetSound` with a constant name that `assets.json` does not
declare. It would throw when the scene loads.

Silent when the name is put together at run time, and when the `Assets` cannot be traced, through
private fields, locals and helpers, to a manifest the compiler was shown. It is shown `assets.json`
beside the project file; add others with `<AdditionalFiles Include="other.json" />`.

### GAME002

A constant tag in `GetEntityWithTag`, `GetEntitiesWithTag`, `RequireEntityWithTag`, `TryMatch` or a
comparison with `entity.Tag`, when nothing in the project creates it, its text appears nowhere else,
and it is a near miss for a tag that is created. At run time a misspelled tag finds nothing and says
nothing.

**It judges a project only when it can trace every tag in it** to text in the code or to a level
file the compiler was shown, which is `levels/**/*.json`. One tag read from data, made with
`string.Format`, or passed to a public helper silences the rule for the whole project, and so does
a referenced project that uses the engine. A tag such as `"enemy" + i` can be traced: it rules out
every name that starts with `enemy`.

### GAME003

```csharp
mapper.MapActionToComponent<CInput>("Jump", player, (_, _) => Jump(), oneShot: true);  // jumps twice
input.OnPressed("Jump", Jump);                                                         // jumps once
```

`oneShot` calls back when the action starts and again when it ends.

### GAME004

```csharp
mapper.MapActionToComponent<CInput>("Jump", player, (_, active) => { if (active) Jump(); }, oneShot: true);
input.OnPressed("Jump", () => Jump());
```

Not a fault, but a sign of one: it is the form that turns into GAME003 when the test is forgotten.
Reported only when the callback leaves its component alone and nothing in the project removes such a
component, since that would end the binding. The two differ in one more way: `OnPressed` throws when
no key is mapped to the action yet. The fix is therefore offered only after a `MapKeys` for the same
action that certainly runs first, with no `RemoveAction` in between.

### GAME005

`Active = false` and `Destroy()` remove an entity for good at the end of the frame. Setting `Active`
back to true after that does nothing. Create a new entity, or hide this one with `ShouldDraw`.

Within the same frame it does take the removal back, and on an entity just created it is harmless. It
is not reported where the same class may have done either first: in the method, in one it calls, or
in one that calls it. Nor is it reported for an entity handed to a method that other classes can
call. One doubt is left: an entity that a system of the game removes earlier in the frame. Suppress
the rule at a line that relies on that.

### GAME006

Creating an `Assets`, loading a level, opening an asset, decoding an image or reading a whole file,
from a path written in the code, where it certainly runs in every frame. A path that can change is
not reported: it may be a loading screen or a slide show. Nor is anything in a scene that hands over
to another scene.

### GAME007

`GetEntities()` walked in every frame with a filter that `GetEntitiesWithTag` or
`GetEntitiesWithComponents<T>` answers from a cache. A walk inside a loop is not reported, because
the game may need every pair; the script report counts those.

### What counts as every frame

The `Update` of a scene or system and the methods of the same class it always calls. Anything behind
an `if`, `switch`, `??` or early exit, inside a loop or inside a lambda is left out. Code reached
through another class is not followed.

## What it found here

| Where | Found |
|---|---|
| Demo games, 7,200 lines | 7 of GAME004, all converted to `OnPressed`. One helper method, two fields and an entity that existed only to carry a binding went with them. |
| Template | None |

The other rules found nothing in the demos, and are here because of what they cost when they do
happen: GAME002, GAME003 and GAME005 are quiet failures from the
[scripting review](16-scripting.md#what-authors-get-wrong), GAME001 stops a scene from loading, and
GAME006 and GAME007 repeat in every frame work that needs doing once.

`OrdinaryGameCodeTests` holds the rules to silence on correct code of the kinds games are full of.
An independent review found that the first version of these rules warned about 38 of them.

**Left out:** ordinary allocation in `Update`. Emberbrook allocates 23 KB a frame and stays far
inside its budget, so a warning would be wrong more often than right. The script report names the
scope that allocates the most when garbage collection does cost something.

## In the editor's live compile

`Compilation.Emit`, which `SceneProjectCompiler` uses, does not run analyzers. The project the
editor opens already carries them and the data files, so it takes one more call beside the emit:

```csharp
var analyzers = _project.AnalyzerReferences
    .Where(reference => reference.Display?.StartsWith("GameEngine.Analyzers") == true)
    .SelectMany(reference => reference.GetAnalyzers(LanguageNames.CSharp))
    .ToImmutableArray();

if (!analyzers.IsEmpty)
{
    var warnings = await compilation
        .WithAnalyzers(analyzers, _project.AnalyzerOptions)
        .GetAnalyzerDiagnosticsAsync(ct);
    LastDiagnostics = [.. LastDiagnostics, .. warnings.Select(CompileDiagnostic.From)];
}
```

Tried outside the editor on the demo project, through the same `MSBuildWorkspace`: it reported a
planted GAME003 on each of six edits, in 260 to 360 ms beside an emit of 390 to 550 ms. Run it after
the emit succeeds and do not hold up the scene for it. In a project that treats warnings as errors
these arrive with error severity, which must not stop the scene from running.

## Adding a rule

Rules live in `GameEngine.Analyzers`, fixes in `GameEngine.Analyzers.CodeFixes`, because the
compiler cannot load the libraries a fix needs. A rule needs an example from real code or a
measurement, a message that says what to do, new cases in `OrdinaryGameCodeTests`, and no warnings
left in this repository. It starts as one that cannot fail a build. Never change what an existing number means.
