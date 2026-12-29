# Compiler warnings for common mistakes

2026-12-29. Finding `GE-223`, proposal 7 of [16-scripting.md](16-scripting.md).

The engine ships a Roslyn analyzer. It warns, as the game compiles, about mistakes that compile and
run but do something else, or that make every frame slow. Each rule stays silent unless the code
leaves no doubt, so a warning is worth acting on. [Script reports](19-script-reports.md) cover what
can only be seen while a game runs.

## Get it

- **From the package:** nothing to do in a project that references `GameEngine.Core` itself, as the
  template's game does. A project that only gets it through another package or project has no rules.
- **From source**, as a project reference: add this to the game's project file.

  ```xml
  <Import Project="path/to/GameEngine/GameEngine.Analyzers/FromSource.targets" />
  ```

It needs the .NET 10 SDK or later. Nothing is added to the built game.

## Turn a rule off

A project with `TreatWarningsAsErrors` fails to build on a new warning, and the template sets it.
Keep the warnings and let the build pass with this in the project file:

```xml
<WarningsNotAsErrors>$(WarningsNotAsErrors);GAME001;GAME002;GAME003;GAME004;GAME005;GAME006;GAME007</WarningsNotAsErrors>
```

Turn one off with `<NoWarn>$(NoWarn);GAME004</NoWarn>`, with
`dotnet_diagnostic.GAME004.severity = none` in `.editorconfig`, or for one place with
`#pragma warning disable GAME004`.

## The rules

| Rule | Warns about | Fix offered |
|---|---|---|
| [GAME001](#game001) | An asset name the manifest does not declare | Yes, for a near miss |
| [GAME002](#game002) | A tag that is a near miss for one the project creates | Yes |
| [GAME003](#game003) | A `oneShot` callback that ignores the release, so it runs twice | No |
| [GAME004](#game004) | A `oneShot` callback that only filters out the release | Yes |
| [GAME005](#game005) | `entity.Active = true` | No |
| [GAME006](#game006) | Loading or decoding in every frame | No |
| [GAME007](#game007) | Walking every entity to find a few, or inside a loop | No |

### GAME001

`GetAnimation`, `GetTexture` or `GetSound` with a constant name that `assets.json` does not
declare. It would throw when the scene loads.

Silent when the name is put together at run time, and in the whole project when any code loads a
manifest the compiler was not shown. It is shown `assets.json` beside the project file; add others
with `<AdditionalFiles Include="other.json" />`.

### GAME002

A constant tag in `GetEntityWithTag`, `GetEntitiesWithTag`, `RequireEntityWithTag`, `TryMatch` or a
comparison with `entity.Tag`, when that text appears nowhere else in the project, could not be put
together from other text, and is a near miss for a tag the project creates. Tags in
`levels/**/*.json` count. At run time a misspelled tag finds nothing and says nothing.

Silent when the project loads levels and none are among the files shown to the compiler.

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
Reported only when the callback leaves its component alone. `OnPressed` throws when no key is
mapped to the action yet, so map the keys first.

### GAME005

`Active = false` and `Destroy()` remove an entity for good at the end of the frame. Setting `Active`
back to true after that does nothing. Create a new entity, or hide this one with `ShouldDraw`.

### GAME006

Creating an `Assets`, loading a level, opening an asset, decoding an image, creating an `SKBitmap`
or reading a file, where it certainly runs in every frame.

### GAME007

`GetEntities()` walked in every frame, either with a filter that `GetEntitiesWithTag` or
`GetEntitiesWithComponents<T>` answers from a cache, or again for each pass of a loop. 400 walks
over 2,000 entities took 3 ms a frame on an Apple M4.

### What counts as every frame

The `Update` of a scene or system and the methods of the same class it calls, leaving out anything
behind an `if`, `switch`, `??` or early `return`, inside a lambda, or, for GAME006, inside a loop
that may be working through a queue. For GAME007 a condition inside the loop does not excuse the
walk. Code reached through another class is not followed.

## What it found here

| Where | Found |
|---|---|
| Demo games, 7,200 lines | 7 of GAME004, all converted to `OnPressed`. One helper method, two fields and an entity that existed only to carry a binding went with them. |
| Benchmarks | 1 of GAME007, in the scene that makes the mistake on purpose |
| Template | None |

The other rules found nothing in the demos, and are here because of what they cost when they do
happen: GAME002, GAME003 and GAME005 are quiet failures from the
[scripting review](16-scripting.md#what-authors-get-wrong), GAME001 stops a scene from loading, and
GAME006 and GAME007 are what script reports name most often in bad scenes.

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
measurement, a message that says what to do, tests for what it must not report as well as what it
must, and no warnings left in this repository. Never change what an existing number means.
