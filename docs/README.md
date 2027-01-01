# Documentation

New here? Start with the [README](../README.md).

## Guides

| Document | What it is for |
|---|---|
| [Agent guide](agent-guide.md) | Set up an AI agent, make a first game, recover from mistakes |
| [Agent tools](agent-tools.md) | Every MCP tool with its arguments, generated from the server |
| [Write a game in C#](write-in-csharp.md) | Start by hand, without an agent |
| [Engine reference](engine-reference.md) | Components, input, assets, level files, embedding, testing |
| [Scripting](16-scripting.md) | Writing games in C#: patterns, quiet failures, costs |
| [Compiler warnings](20-analyzer.md) | `GAME001` to `GAME007`, and how to turn one off |
| [Script reports](19-script-reports.md) | Finding out what a slow frame spent its time on |
| [Visual effects](12-render-effects.md) | Shaders, colour, bloom, camera response |
| [Frame pacing](14-frame-pacing.md) | Saving battery when nothing moves |
| [UI kit](13-ui-kit.md) | Buttons, panels and themes |
| [Phones](09-mobile-platforms.md) and [sound](11-platform-audio.md) | What each platform needs |
| [Sample games](sample-games.md) | How to play and run them |
| [Coin Dash](coin-dash.md) | A game from one sentence: how it was made, and what went wrong. Its code is in [`showcase/coin-dash`](../showcase/coin-dash). |
| [Moth Light](moth-light.md) | One request, two assistants, and what they made. The [record](moth-light-record.md) has the numbers. |
| [Compared with other engines](compared-with-other-engines.md) | When to choose another one |

## For the maintainers

The rest is the working record of the project: reviews, a findings register, plans and measurements.
They describe the engine at the time they were written.

| Document | What it's for |
|---|---|
| [`release-checklist.md`](release-checklist.md) | The steps only the owner can do to publish the tool, in order. |
| [`01-review.md`](01-review.md) | Full narrative review, organised by subsystem. Read this first. |
| [`02-findings.md`](02-findings.md) | Every finding with a stable ID (`GE-01`…`GE-104`), severity, location, and status. The tracking surface. |
| [`03-action-plan.md`](03-action-plan.md) | Phased, checkboxed work plan. This is what we execute against. |
| [`04-evidence.md`](04-evidence.md) | The probe harness source and its measured output. Re-runnable. |
| [`05-vision-review.md`](05-vision-review.md) | 2026-08-30 review against the product vision (editor, publish-everywhere, embeddability, LLM-friendliness, licensing). Findings `GE-67`…`GE-79`. |
| [`06-reliability-plan.md`](06-reliability-plan.md) | Draft implementation plan from the September 2026 review: content safety, mutation consistency, host lifecycle, rendering, physics, and a complete editing workflow. |
| [`07-emberbrook-engine-review.md`](07-emberbrook-engine-review.md) | Engine ergonomics after building Emberbrook, prioritized improvements, and browser deployment findings. |
| [`08-batched-rendering.md`](08-batched-rendering.md) | Sprite groups, pooled particles, snapshot ordering, mobile rates and measured benchmarks. |
| [`13-ui-kit.md`](13-ui-kit.md) | The Avalonia game UI kit, themes, adoption guide, gallery captures, idle and repaint measurements, and package verification. |
| [`14-frame-pacing.md`](14-frame-pacing.md) | Demand-driven activity policy, battery cap, static caching, measured costs and Tower Idle adoption. |
| [`15-editor-mcp.md`](15-editor-mcp.md) | The MCP server and the operations library behind it: setup, trust model, tools, environments and live editing. |
| [`16-scripting.md`](16-scripting.md) | Writing games in C#: repeated patterns, quiet failures, per-frame and reload costs, the helpers added, and ranked proposals. |
| [`17-visual-logic.md`](17-visual-logic.md) | A Blueprint style view of scene logic derived from C#: approaches compared, the prototype, its limits and the editor hookup. |
| [`19-script-reports.md`](19-script-reports.md) | Script reports: what a slow frame spent its time on, the JSON shape, limits for tests, and what measuring costs. |
| [`20-analyzer.md`](20-analyzer.md) | The compiler warnings shipped with the engine: each rule, how to turn it off, and how the editor can show them. |
| [`21-world-check.md`](21-world-check.md) | Measuring a game world against its sources, its drawing and independent evidence of the real place: causes, ranking, formats, limits and the MCP hookup. |
| [`22-3d-package-and-mcp.md`](22-3d-package-and-mcp.md) | Design for an opt-in 3D package and a separate MCP server: scene model, pictures without a GPU, tools, plan, and what the browser would need. |
| [`23-3d-on-android.md`](23-3d-on-android.md) | 3D with the 2D layer on top on an Android phone: limits set beforehand, results, faults found, and which phones it needs. |

## How these fit together

- **`01-review.md`** explains *why* something is a problem, with context.
- **`02-findings.md`** is the register — one row per finding, referenced by ID.
- **`03-action-plan.md`** sequences the fixes into phases with dependencies.
- **`04-evidence.md`** is proof: every finding marked **confirmed** was reproduced
  by the harness in this file, not inferred from reading.

Reference finding IDs in commit messages so the register stays live:

```
fix(core): monotonic entity IDs and dictionary lookup (GE-01)
```

Update the **Status** column in `02-findings.md` as items land.

## Review baseline

| | |
|---|---|
| Date | 2026-07-31 |
| Commit | `df48b9f` — *Merge branch 'core-op': allocation-free render snapshot* |
| Scope | `GameEngine.Core`, all four runners, `GameEngine.Editor`, the level system, demos, tests, build and CI |
| Size | ~10,463 lines of C# across 13 projects in the solution |
| Build | Clean (exit 0), ~30 nullable warnings |
| Tests | 17/17 passing, 2s |

## Pre-existing documents

These live in the repo root and predate this review. They are **not** superseded
wholesale — `IMPROVEMENTS.md` independently identifies several real issues — but
two of its proposed fixes are incorrect. See `GE-57` and `GE-58`.

- `IMPROVEMENTS.md`
- `GameEngine.Core_Review.md`
- `GameEngine.Editor_Review.md`

Consider moving them under `docs/archive/` so the root stays clean; left in place
for now since they're yours to relocate.
