# World check: is the game's world like the real place?

`GameEngine.WorldCheck` finds, by itself, where a game world built from map data differs from the place it recreates. It ranks
what it finds by how much a driver would notice and says where each error came in. It knows nothing about any one game or town.

## The idea

The same things are measured up to four times, by the same code:

| Stage | What it is |
|---|---|
| source | the data the world was made from |
| package | what the game loads |
| capture | what the game draws, asked for from above or from a camera position |
| evidence | independent data about the real place |

Where the chain first breaks is the cause:

- **processing**: the package differs from its source.
- **drawing**: the game draws something else than its package says.
- **data**: package and source agree, independent evidence does not.
- **change**: they differ, but the evidence is from other years, so the place may have changed.
- **unclear**: evidence disagrees with other evidence, or is weaker than the source.

A layer that a quantity was taken from never counts as proof of realism for that quantity. The report keeps three separate tables
for realism, drawing and processing, and lists what it could not judge.

## Running it

```bash
dotnet build GameEngine.WorldCheck.Cli -c Release
worldcheck run check.json --out runs/today --quick        # about a minute for a town
worldcheck run check.json --out runs/today                # more captures and denser samples
worldcheck compare runs/monday/report.json runs/today/report.json --out runs/change
worldcheck test runs/today/report.json --limits limits.json --before runs/monday/report.json
worldcheck prove                                          # plants known errors in invented towns and counts what is found
```

(`worldcheck` is `GameEngine.WorldCheck.Cli/bin/Release/net10.0/worldcheck`.) Every command prints JSON on the standard output. `test` ends with code 1 when a limit is broken, 2 is a wrong
call or a missing file.

`check.json`:

```json
{
  "name": "My town",
  "package": "package/layers.json",
  "sources": "sources/layers.json",
  "references": ["reference/reference.json"],
  "area": [-3000, -3000, 3000, 3000],
  "named_areas": [{ "name": "Model street", "box": [100, 200, 500, 600] }],
  "capture_command": ["/path/to/game", "capture"],
  "capture_timeout_s": 1800, "seed": 1, "quick_tiles": 40, "full_tiles": 240
}
```

Named areas are captured whole in every run and get their own section, so progress there does not depend on which tiles were drawn.

`limits.json`. A limit fails only when the whole uncertainty range is below it, and also when nothing was measured:

```json
{ "limits": [{ "theme": "roads", "quantity": "width", "compared": "capture", "against": "package", "within_at_least": 0.95 }], "new_findings_at_most": 0 }
```

A run writes `report.html`, `report.json`, `heat.png`, `pictures/`, `questions.json` and, with `--table`, every single measurement in
`measurements.csv`. Captures are deleted afterwards unless `--keep-captures` is given.

## What a project file may do

`capture_command` is executed as it stands, with your rights, and paths in `check.json` and in layer files may lead outside their folder. Run only
project files you trust, as you would a makefile. The command is stopped after `capture_timeout_s` seconds (1800 unless set); processes it leaves behind are not. Pictures of another size
than asked for, or cut short, are left out with a note. Unknown flags, settings and checks end the call with code 2; a theme no check uses is noted in the report.

## Layer sets

Source, package and evidence all use one format: a JSON file with a list of layers. Coordinates are local metres from a stated origin, x east, y north,
z up. Headings and bearings are degrees clockwise from north. Nothing may lie further than 20,000 km from the origin or span more than 1,000 km, so
degrees must be projected first. A complete file with one layer of each kind:

```json
{
  "format": "world-check-layers", "version": 1, "name": "My town",
  "projection": "+proj=tmerc +lat_0=43.37 +lon_0=-80.99 +ellps=GRS80 +units=m", "datum": "NAD83(CSRS)", "height_datum": "CGVD2013",
  "layers": [
    { "id": "roads", "theme": "roads", "type": "lines", "file": "roads.geojson", "date": "2024", "accuracy_m": 1.5,
      "licence": "ODbL 1.0", "origin_family": "osm", "used_to_build": ["presence", "names"] },
    { "id": "ground", "theme": "terrain", "type": "raster", "file": "ground.u16.gz", "format": "u16", "width": 2001, "height": 2001, "spacing": 1,
      "west_x": -1000, "north_y": 1000, "scale": 0.01, "offset": -100, "nodata": 0, "date": "2024-07-15", "height_accuracy_m": 0.1,
      "origin_family": "lidar-2024", "used_to_build": false },
    { "id": "street-photos", "theme": "photos", "type": "photos", "file": "photos.geojson", "date": "2021-06-28", "used_to_build": false }
  ]
}
```

`file` is relative to this JSON file. Vectors are GeoJSON:

```json
{ "type": "FeatureCollection", "features": [
  { "type": "Feature", "geometry": { "type": "LineString", "coordinates": [[0, 0], [120, 4]] },
    "properties": { "name": "Main Street", "class": "residential", "width": 8.4, "lanes": 2, "surface": "asphalt", "bridge": false } } ] }
```

| Key of a layer | Meaning |
|---|---|
| `id`, `theme`, `type`, `file` | type: `lines`, `polygons`, `points`, `photos`, `raster`. Themes: `roads`, `road_surface`, `paint`, `buildings`, `trees`, `water`, `terrain` (bare ground), `surface_height` (roofs and trees too), `canopy` (height of trees), `poles`, `signs`, `barriers`, `airfield`, `parking`, `sidewalks`, `areas`, `places`, `image`, `intensity`, `landcover`, `photos` |
| `date` | when the place looked like this, not when it was downloaded: a day, a year or `from/to` |
| `accuracy_m`, `height_accuracy_m` | one standard deviation |
| `used_to_build` | `true`, `false` or the list of quantities the game took from it: `presence`, `position`, `width`, `size`, `rotation`, `height`, `roof`, `class`, `surface`, `lanes`, `level`, `names` |
| `origin_family` | where it really comes from; two layers of one family are not independent |
| `licence`, `note` | free text |
| `coverage` | list of rings `[[x, y], ...]` in which it is complete; leave it out if that is everywhere |
| `complete`, `complete_above_m2` | `false`, or the size from which on a missing feature means something |
| rasters | `format` (`u8`, `u16`, `i16`, `f32`, `rgb8`, `png`), `width`, `height`, `spacing`, `west_x` and `north_y` of the **centre** of the first sample, `scale` and `offset` (value = raw * scale + offset), `nodata` (raw), `classes` (raw value to class number). Raw files are little-endian, row 0 in the north, column 0 in the west, optionally gzipped (`.gz`) |

| Properties of a feature | All optional |
|---|---|
| roads | `name`, `class`, `width`, `lanes`, `surface`, `bridge` |
| buildings | `kind`, `height`, `eave`, `roof` (`flat`, `gable`, `hip`, `shed`), `ridge` (bearing), `ridge_off`, `base`, and `parts`: a list of `{outline, height, eave, roof, ridge, ridge_off}` with the outline as polygon rings, for roofs at different heights |
| trees, poles, water | `height` and `crown`; `height` and `kind`; `level` |
| photos (points) | `file`, `heading` and `hfov` are needed, `z`, `pitch`, `roll`, `date` are not. `mask` is a list of polygons over the camera's own car, as shares of width and height from the top left |
| any | `date`, `estimated` (list of quantities set by rule), `from` (the family it was taken from) |

Photos must be undistorted. Leave out what is not known instead of guessing, and keep faces, plates and private names out.

## What a game must offer

A command that draws without a window. The checker starts `capture_command` and adds `--requests requests.json --out DIR`, in the folder of the program.
The end code must be 0. `requests.json`:

```json
{
  "format": "world-check-requests", "version": 1,
  "requests": [
    { "id": "t0001", "kind": "top", "center": [64, -192], "size_m": 128, "pixels": 1024, "hide": [7, 13] },
    { "id": "photo-street-photos-0", "kind": "view", "position": [20, 35, "ground+1.6"], "heading": 90, "pitch": 1, "roll": 0, "hfov": 60, "pixels": [1280, 720], "hide": [13] }
  ]
}
```

- `top`: a square seen from straight above without perspective, north up. The middle of pixel (column, row), counted from the top left, lies at
  `x = center_x - size_m / 2 + (column + 0.5) * size_m / pixels`, `y = center_y + size_m / 2 - (row + 0.5) * size_m / pixels`.
- `view`: a pinhole camera with square pixels, its axis in the middle of the picture. `position` is `[x, y, z]`, or `"ground+1.6"` in place of z for metres above the
  game's ground. `heading` is clockwise from north, `pitch` up, `roll` clockwise as seen by the camera, `hfov` the horizontal field of view, all in degrees.
- `hide` lists class numbers not to draw, so that a road can be seen under trees. `local_time` (ISO 8601) may ask for a time of day. Ignore other keys.

For every request the game writes these files, drawn as in play at its best quality, without the player's vehicle or menus:

| File | Content |
|---|---|
| `ID.class.png` | 8-bit grey, the class number of the surface in front, no smoothing or blending, in exactly the size asked for |
| `ID.height.f32` (top) | z of that surface, 32-bit little-endian floats, row 0 at the top, NaN where nothing is drawn |
| `ID.depth.f32` (view) | metres along the camera's axis, same layout |
| `ID.object.u32` | `(class << 24) \| (index + 1)`, the index being the feature's place in its package layer from 0; 0 where there is none |
| `ID.color.png` | the picture itself |
| `ID.json` | `{ "request": {...}, "build": "...", "package": "...", "quality": "..." }` |

`.f32` and `.u32` may be gzipped. Write what exists; `class` and `height` matter most. A request that cannot be served gets only `ID.json` with an `error`, never a guess.
Classes: 0 none, 1 ground, 2 road, 3 paint, 4 kerb or sidewalk, 5 parking, 6 building, 7 tree, 8 water, 9 pole, 10 sign, 11 barrier, 12 airfield, 13 other.
Without a capture command the checker still compares package, sources and evidence.

## What it measures

| Check | Quantities |
|---|---|
| roads | presence, sideways offset, width, smooth road bed, surface, lanes, drawn height, dark joints |
| junctions | paved area, number of arms, lines painted across side roads |
| paint | centre lines that stray from where the lanes meet, centre lines missing against evidence |
| buildings | presence, position, rotation, size, height, roof kind, roof rise, ridge direction, kind, roof shape of large buildings point by point |
| trees | cover (share of the ground under crowns seen from straight above), height, wires stored as trees |
| parking | vehicles on flat paved lots stored as bushes |
| water, terrain, poles, signs | presence, size, height, position |
| seams | things lined up along the map grid, steps in rasters; needs no evidence |
| views | skyline against photos, after estimating and removing the photo's own pose error |

Constant offsets between maps are measured first. Single places are judged without them when they are within twice the map's stated accuracy, but
the scores still contain them, and a map the game took its positions from is never moved. When two maps of different origin show the same offset,
the report says that the whole game lies elsewhere: either its map is shifted, or the data uses another datum. Nothing converts datums here.
State `datum` and `height_datum` in every set, and convert first: in Canada, for example, positions from GPS and web maps (ITRF, WGS84) and
from survey data (NAD83(CSRS)) differ by one to two metres. Sets in different projections are refused. If one move would
bring many places right, the report says so once. If the same mistake occurs often, it is one pattern with a count.
A map that misses many buildings which height data shows standing is not used as proof of absence.

## How far to trust it

`worldcheck prove` answers this for invented towns (drawn with this library's own renderer, so it cannot show mistakes that renderer and checker share; the tests
add a capture painted by other means, hand-computed camera numbers, an outside reviewer's own errors, and single real streets of one Canadian town moved by 2.5 and 4 m on real lidar; no real photo is among them), per kind of error: how many planted errors were found, with the right cause, how far the measured
size was off, and how often an untouched place raised an alarm. `GameEngine.WorldCheck.Tests` keeps those numbers from slipping. Real places are messier than
invented ones, so treat the result as a best case, and look at the pictures before acting on a single place.

Roads mapped far from the real one are looked for up to about 20 m to both sides. A shift of more than 6 m counts as certain only if a stretch nearby
shows the same one; alone it is reported as unclear. That rule rests on one real town, where 4 of 8 such shifts were yards or paths and all four of these stood alone. Two
neighbouring stretches can both be wrong, so a bed that was found beside the stored line gets at most 0.85 confidence, 0.5 beyond 7 m, and the finding says so.
A bed read on the stored line itself keeps its full confidence and can be wrong as well: in the Stratford test one such reading had 0.93.

On real ground the road check is weaker than in invented towns. In half a kilometre of Stratford, Ontario, eleven stretches of street had a bed the lidar
shows clearly. Moved by 2.5 and 4 m, 40 of 44 were read, 37 of them right to a metre; two were off by more than six metres, on the neighbouring ground.
In a small town without kerbs only 6 of 45 stretches could be read at all. A road without a finding there was not measured, not proven right;
the sample size next to each score says how many were.

Do not rely on numbers from street photos yet. In the first try on real ones, 533 phone photos with positions from a public photo service, the camera
places were off by a metre or more, differently from street to street. Neither lining up each photo alone nor joining neighbouring photos helped: utility poles
that were kept out of the fit lined up no better afterwards, and with joined photos worse. The skyline scores are only as good as the camera poses, so use
such photos as picture pairs for a reader.

Known limits, found by an outside reviewer on invented towns:

- Many buildings that were changed against their source are reported as unclear and not as a processing error.
- A whole map that is turned or has the wrong scale gives many single findings and no statement about the map as a whole. Only a shift is recognised.
- A gable roof stored as a hip roof is not found.
- An outline 1.3 times too large also raises false findings about the roof on it.
- The rule that a bed beside the line must not belong to another street is tested on one invented case only and unproven on real ground.

It cannot judge colours, materials, textures, signs' wording, or anything the evidence does not show. Confidence is the chance that the error is
larger than the tolerance, given the stated accuracy of the evidence; if that accuracy is wrong, so is the confidence.

## Pictures for a reader

`questions.json` holds picture files with a question and allowed answers. A person or any AI agent may write `answers.json`
(`[{"id": "...", "answer": "...", "confidence": 0.8, "note": "...", "by": "..."}]`) and pass it with `--answers`. The answers appear in their own section and never change a score. The tool itself calls no service.

## Hooking it into the MCP server

The library has no user interface and keeps no global state. Three thin tools are enough:

| Tool | Call | Returns |
|---|---|---|
| `check_world` (`config`, `quick`, `only`, `out`) | `CheckRun.Run(CheckConfig.Load(config), new RunOptions { ... })` | `RunSummary`: totals, shifts, patterns, ten worst places, gaps, file paths |
| `world_findings` (`report`, `theme`, `cause`, `near`, `limit`) | `Report.Load(report).Findings` filtered | findings with position, sizes, evidence, reason and picture path |
| `compare_world_checks` (`before`, `after`) | `Comparison.Of(Report.Load(before), Report.Load(after))` | fixed, new, worse, not measured again |

A run takes about a minute, so the server should report progress from `RunOptions.Progress` and allow only one at a time. Serialise with `Report.JsonOptions`.
