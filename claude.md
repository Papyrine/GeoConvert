# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

GeoConvert converts maps between geospatial formats (GeoJSON, TopoJSON, Shapefile, FlatGeobuf, KML/KMZ,
GPX, WKT, WKB, CSV) and renders a bounding box to PNG (raster) or SVG (vector). It ships as a library
plus a `geoconvert` .NET tool. **Hard constraint: no third-party dependencies** — only the .NET BCL plus Microsoft-authored
out-of-band packages (currently `System.IO.Hashing` for CRC32, which dispatches to PCLMULQDQ / PMULL —
several × faster than the slicing-by-8 table approach for the PNG IDAT chunk). Adding a NuGet
reference for geo/raster/serialization work is a design violation; the right move is to hand-roll it
(see below).

## Commands

Run from the repo root.

- Build (Debug): `dotnet build src/GeoConvert.slnx` — warnings are errors (`TreatWarningsAsErrors`).
- Build + pack (Release): `dotnet build src --configuration Release` — produces nupkgs in `nugets/`.
  Release packaging requires `src/icon.png` to exist (else NU5019).
- Run all tests: build, then run the TUnit **executable** directly:
  `src/Tests/bin/Debug/net11.0/Tests.exe` (Tests target `net11.0`). Do **not** use `dotnet test` — the
  SDK rejects TUnit's Microsoft.Testing.Platform under the VSTest path `dotnet test` uses.
  Check that path against `Tests.csproj`'s `TargetFramework` before trusting it. A build does **not**
  delete `bin/Debug/<old-tfm>/` output left behind when the target framework moves, and the stale
  `Tests.exe` in there still runs — silently executing whatever code it was last built from, while the
  solution build reports success without touching it. If a run looks impossible (a brand-new test that
  cannot fail, a test count that hasn't moved), check the exe's timestamp before debugging the code.
- Run one test (or a group): `... Tests.exe --treenode-filter "/*/*/RoundTripTests/Roundtrip_kml"`
  (`/<asm>/<namespace>/<class>/<method>`, `*` wildcards allowed).
- Run the CLI: `dotnet run --project src/GeoConvert.Cli -- input.geojson output.kml`
  (PNG: `... -- world.geojson map.png --bbox minX,minY,maxX,maxY --size WxH`).
- Coverage: run the test exe with `--coverage --coverage-output-format cobertura --coverage-output
  unit.cobertura.xml --results-directory TestResults`, then gate with
  `pwsh src/coverage-check.ps1 -Report TestResults/unit.cobertura.xml`. The shipped source is kept at
  **100% line coverage** (the gate, and CI, fail below that). `coverage-check.ps1` scopes to the four
  shipped projects — `GeoConvert`, `GeoConvert.Cli`, `GeoConvert.Skia`, `GeoConvert.ImageSharp` — and
  ignores everything else under `src/` (the test project, the sample web app, the WinForms app), which
  the profiler would otherwise instrument too. The gate is on **lines only**; branch coverage sits in the
  90s and is not enforced. CI runs Coverlet rather than the Microsoft profiler (which instruments nothing
  on the CI runner) — see `.github/workflows/build.yml` for the exact invocation. Reproduce it locally with
  `coverlet src/Tests/bin/Debug/net11.0 --target dotnet --targetargs "src/Tests/bin/Debug/net11.0/Tests.dll
  --results-directory TestResults" --format cobertura --output TestResults/unit.cobertura.xml --include
  "[GeoConvert*]*" --exclude-assemblies-without-sources None`. The `--include` filter is what keeps the
  report — and the module table Coverlet prints — to the shipped assemblies instead of burying them under
  TUnit/Verify/Microsoft.Testing rows. Keep `--results-directory` relative when running from Git Bash: an
  absolute `C:/...` path inside the quoted `--targetargs` gets mangled into `C;C:\Program Files\Git\...`,
  the test host rejects it and prints its help, no tests run, and Coverlet reports 0% rather than an
  argument error. The workflow's coverlet step names the Tests output folder explicitly, so it must move
  with `Tests.csproj`'s `TargetFramework` (forgetting it is what broke the first net11 CI run).
- Benchmarks (BenchmarkDotNet, requires Release):
  `dotnet run -c Release --project src/Benchmarks -- --filter '*'` (add `--job Dry` for a fast smoke
  run). `ConvertBenchmarks` measures read/write per stream format; `RenderBenchmarks` measures PNG
  rasterization.

## Verify snapshots

Snapshot tests use Verify. A mismatch writes `*.received.txt` next to the `*.verified.txt` baseline and
fails. To accept new/changed output, review the diff then replace the `.verified.txt` with the
`.received.txt` contents. `.verified.*` files are committed; `.received.*` are gitignored.

## MarkdownSnippets

`readme.md` code blocks between `<!-- snippet: Name -->` / `<!-- endSnippet -->` are generated from
`#region Name` blocks in `src/Tests/Snippets.cs`. Building the Tests project rewrites the readme in place;
`ValidateContent` fails the build if a snippet block is stale. Edit the C# region, not the readme block.

## Architecture

Hub-and-spoke around one in-memory model:

- **Model** (`src/GeoConvert/`): `FeatureCollection` → `Feature` (`Geometry` + scalar `Properties` +
  optional `Id`) → `Geometry` subtypes (`Point`, `LineString`, `Polygon`, `MultiPoint`,
  `MultiLineString`, `MultiPolygon`, `GeometryCollection`) built from `Position` (X=lon, Y=lat, optional
  Z/M). `Polygon.Rings[0]` is the exterior ring; the rest are holes. Multi\* types hold the singular
  geometry objects. All coordinates are assumed WGS84. `FeatureCollection` is **recursive**: optional
  `Name`, layer-level `Properties`, direct `Features`, and `Children` sub-layers. Its
  `IEnumerable<Feature>` enumerator and `Count` walk the whole tree depth-first, so single-layer
  codecs flatten a layered input transparently via their existing `foreach (var feature in
  collection)` — they need no special handling. Layer-aware codecs (KML, KMZ, TopoJSON, GPX,
  Shapefile-as-directory) walk `Children` explicitly. When adding a codec, decide upfront whether it
  is layer-aware; if not, the recursive enumerator does the right thing for free.
- **Facade** (`GeoConverter.cs`): the entry point. `DetectFormat` maps a file extension to `GeoFormat`;
  `Read`/`Write` work by `GeoFormat` (stream or path) and `Convert` chains them. Every format flows
  through `FeatureCollection`, so adding a format = adding one codec + wiring it into the four
  `GeoConverter` switch sites and `DetectFormat`.
- **Codecs** (`src/GeoConvert/Formats/`): one static class per format with `Read(Stream)` /
  `Write(Stream, FeatureCollection)` (plus `*String`/`*Bytes` helpers). Exceptions: `Shapefile` is
  path-based (it spans `.shp`/`.shx`/`.dbf`/`.prj`); `MapRenderer` (in `Render/MapRenderer.cs`) is
  write-only and renders via `RenderOptions` to either PNG (`RenderPng`, raster) or SVG (`RenderSvg`,
  vector). Both share one pass written against `IRenderSurface` (`Canvas` for PNG, `SvgSurface` for
  SVG), so projection, per-layer styling, stroke autoscaling and label placement are identical across
  the two; only the primitive sink and final encode differ. SVG labels are native `<text>` (glyph
  shapes are viewer-dependent, but placement/collision matches PNG, which sizes from the stroke font).
- **Simplification** (`Simplifier.cs`): two entry points for lossy vertex reduction. `Simplify` thins
  each ring/line independently (Douglas–Peucker or Visvalingam — see `LineSimplifier` for the
  algorithms); `SimplifyTopology` does a junction-detection pass across the entire collection first,
  splits each ring at its junctions, and simplifies each shared arc once so adjacent polygons that
  share a border stay seamlessly joined (no hairline gaps / alpha-stacked overlaps along internal
  borders). Pick `SimplifyTopology` for topologically consistent datasets — Natural Earth admin
  layers, contour pairs; the plain one for standalone geometries. CLI: `--simplify-topology` is a
  modifier on `--simplify`. The web sample world map is built this way (see `GeoConvert.Web.csproj`).
- **Hand-rolled internals** (`src/GeoConvert/Internal/`) exist because of the no-dependency rule:
  `FlatBufferBuilder`/`FlatBufferTable` (FlatGeobuf's FlatBuffers wire format), `Dbf` (dBASE attribute
  table), `WktParser`, `CsvParser`, `Png` (encoder, uses BCL `ZLibStream` + `System.IO.Hashing.Crc32`),
  `Canvas` (software rasterizer with antialiased even-odd polygon fill, thick-line strokes and disc
  fills, all via fractional-coverage blending; the polygon fill accumulates coverage from four vertical
  sub-scanlines per row plus analytic horizontal coverage at the span ends, so diagonal/curved fill
  edges come out smooth rather than stair-stepped — fully-interior pixels still hit exactly coverage 1.0
  and reuse the opaque whole-pixel / SIMD translucent-span fast paths, so only edge pixels pay the
  per-pixel blend; sub-pixel-width strokes are coverage-compensated — the geometric radius can't drop
  below 0.5px so a sub-1px line is drawn as a 1px band with its alpha faded by the requested width but
  never below 50% (the `subPixelAlphaFloor`), rendering as a visible-but-thin hairline rather than
  either a solid stroke or nothing, which is what keeps `StrokeAutoScale`'s thinned-down borders both
  visible on a sparse map and from blacking out a dense one; the fade is continuous at width 1 so any
  width ≥ 1 is byte-identical to before), `Ring` (orientation), `Scalars`/`JsonValue`
  (property type inference). Prefer extending these over taking a dependency.

Format codec conventions: a writer must **not** close a caller-provided `Stream` (wrap with
`leaveOpen: true`). Errors are surfaced as `GeoConvertException`.

### Known per-format limits (encoded in the codecs and tested)

Every recursive-descent reader caps nesting at `Nesting.MaxDepth` (64, matching `JsonDocument`'s
default — which is what already protects GeoJSON/TopoJSON for free) and throws `GeoConvertException`
past it: WKT and the WKT cell of a CSV (`GEOMETRYCOLLECTION`), WKB (`GeometryCollection`), KML
(`<MultiGeometry>`, and `<Folder>`/`<Document>` containers), FlatGeobuf (geometry `parts`). Without
the cap a hostile input recursed until the stack overflowed, which kills the process and **cannot be
caught**. FlatGeobuf is the sharpest case: `FlatBufferTable.GetTableElement` adds a *signed* offset,
so a crafted part can point back at its own parent and cycle forever rather than merely nest deeply.
Thread the depth counter through any new recursive reader.

Shapefile holds one geometry category per file (mixed throws) and is 2D. FlatGeobuf is written without
the spatial index (`index_node_size=0`) and is 2D; indexed files are read by skipping the index. GPX
has no area type, so a polygon is written as a track (one segment per ring), a multi polygon flattens
its rings into one track, and a geometry collection writes each member in turn (so areas read back as
lines). WKT/WKB carry geometry only (attributes dropped). PNG is write-only and needs an extent
(defaults to the data bounds; when the multi-collection overload is used, bounds default to the
*union* of every input). For layered inputs the renderer walks the tree depth-first (parent layer
first, then `Children`) so child layers paint *over* their parent under source-over blending; the
multi-collection `RenderPng(IReadOnlyList<FeatureCollection>, ...)` overload extends this: each
collection in the list is rendered as a top-level layer in order (first under, last on top), so
independent files can be stacked without having to merge them into a single tree. Per-layer colors
come from `RenderOptions.LayerStyle`, a `Func<FeatureCollection, LayerStyle?>` whose returned
`LayerStyle` overrides any subset of stroke/fill/strokeWidth/pointRadius (null properties inherit
from `RenderOptions`). `RenderOptions.Projection` selects the layout — `Auto` (default; picks
`Lambert` when both bounds spans sit under 90° lon / 60° lat, else `PlateCarree`; never picks
`WebMercator` because that's a layout choice, not a distortion-minimisation one), `PlateCarree`
(linear lon/lat), `WebMercator` (latitude clamped to ±85.0511°), or `Lambert` (Lambert Conformal Conic
with standard parallels auto-picked at 1/6 and 5/6 of the data's latitude range; degenerates on
equator-symmetric bounds and silently falls back to `PlateCarree` there). The CLI exposes this as
`--projection auto|plate-carree|web-mercator|lambert` (with `equirectangular`, `mercator`, `lcc`, and
`lambert-conformal-conic` as accepted aliases). `RenderOptions.StrokeAutoScale` (default **on**) makes
stroke widths zoom-aware: a multiplier derived from the implicit zoom (`log2(canvas/bbox/256
× 360)`) scales by `2^(1/3)` per zoom level (stroke halves for every three levels below, doubles for
every three above) with country-scale (zoom 10) as the multiplier-of-1 anchor, clamped to [0.25, 6].
So the same
scene rendered at a tighter bbox or larger canvas gets proportionally thicker borders, and a thumbnail
or world view gets proportionally thinner ones — keeping strokes roughly proportional to output pixel
density. This (with the rasterizer's sub-pixel coverage compensation, below) is what stops a
low-resolution render of a dense map (thousands of tiny polygons) from collapsing to a solid black
mass. Set `StrokeAutoScale = false` for a fixed pixel `StrokeWidth` regardless of scale. The `2^(1/3)`
ramp is deliberately steeper than the tile-map ~1.15×/level convention because a *static* render of
fixed data wants resolution-proportional strokes, not interactive-map persistence; it was loosened
from an earlier √2 (halve-every-two) ramp with a near-zero clamp, which thinned borders so hard that
sparse zoomed-out maps lost their outlines — the gentler ramp, the higher 0.25 lower clamp and the
rasterizer's coverage-fade floor together keep them visible. Label size is
intentionally NOT scaled — text stays at fixed pixel sizes across zooms (web-map convention). PNG also supports
optional feature labels: set
`RenderOptions.Label` (or `LayerStyle.Label` per layer) to a `Func<Feature, string?>` and the
renderer adds a label pass on top of geometry using a hand-rolled single-stroke vector font in
the Hershey idiom (`Internal/StrokeFont.cs`, printable ASCII for the base glyphs plus combining
marks for grave/acute/circumflex/tilde/diaeresis/ring/caron/cedilla — input is NFD-normalised
so precomposed forms like "Côte" or "São" render as the ASCII base with the accent stroked
above; ligatures that don't decompose to an ASCII base — ß, æ, ø, þ, Đ — and non-Latin scripts
still substitute as `?`; scales continuously via `Canvas.StrokeLine` rather than nearest-neighbour
upscaling, so no visible pixel blocks) and a greedy collision placer (`Internal/Labeller.cs`). `LabelSize` is
the cap height in pixels (default 14); stroke weight grows gently with size. Anchors are
polygon centroid (shoelace), line arclength midpoint, point itself; multi-* picks the largest
sub-piece by area/length; `GeometryCollection` recurses to the first child with a usable
anchor. Polygon/line labels sit centred on the anchor (it's the interior of the feature);
point labels walk Imhof's classical 8-position candidate ring around the dot (NE → NW → SE
→ SW → E → W → N → S, after Imhof 1962/Yoeli 1972) at `PointRadius + 2 px` clearance and
take the first slot that's on-canvas and clear of every placed bbox — so labels don't paint
on top of the point marker they describe. Off-canvas or fully-blocked labels still drop
silently (no candidate-offset search beyond the 8 ring positions, no rotation). Collision order defaults to "biggest feature first" (polygon area / line length;
points last), so on overlap the bigger feature's label wins; override with
`RenderOptions.LabelPriority` (or `LayerStyle.LabelPriority`) for any
`Func<Feature, double>` — typical patterns are reading a property like `POP_EST` or capturing
an external `Dictionary<string, double>` lookup in the closure. A halo ring traces the strokes (not a solid backdrop) at one pixel wider than the
foreground stroke — a semi-transparent white by default — set `LabelHalo = null` to skip. CLI
exposes `--label <property> --label-size <pixels> --label-color <#hex> --label-halo <#hex|none>`.

### Layer-aware codecs

KML/KMZ map `<Folder>` ↔ `FeatureCollection.Children` (recursive); the first `<Document>` under
`<kml>` populates the root layer. KMZ read promotes a multi-`.kml` archive to a root with one child
per document, but write always emits a single `doc.kml` (multi-doc packaging isn't reconstructed —
the layer info survives as folders inside that doc instead). TopoJSON maps each top-level `objects` entry to one
child layer keyed by `Name`; the dict is single-level, so grandchildren are flattened into their
parent on write, and duplicate names are disambiguated with `_1`/`_2` suffixes. GPX groups
`<wpt>`/`<rte>`/`<trk>` into children named `waypoints`/`routes`/`tracks` on read and routes them
back to those elements on write (so the wpt/rte/trk distinction round-trips, which type alone can't
carry — a route would otherwise read back as a track). Shapefile path-based API auto-detects
directories: read produces one child per `.shp`, write emits one `.shp` per child (plus `data.shp` if
the root has features); single-file `.shp` mode is unchanged.

## Project conventions (via the `ProjectDefaults` NuGet)

- Central Package Management (`src/Directory.Packages.props`); shared settings in
  `src/Directory.Build.props`.
- Strong-name signing against `src/key.snk` (committed). If regenerating, an `.snk` is a CryptoAPI
  private-key blob — `RSACryptoServiceProvider(2048).ExportCspBlob(true)` works where `sn.exe` may be
  access-denied.
- ProjectDefaults **overwrites the repo-root `.editorconfig`** and generates `*.DotSettings` on every
  build — edit code style there, not by hand. The library (and `GeoConvert.Skia` /
  `GeoConvert.ImageSharp`) multi-target `net10.0;net11.0`; the CLI (a `dotnet tool`), Tests and the
  sample/benchmark apps target `net11.0` only (the WinForms tests `net11.0-windows`). `global.json` pins
  the stable `11.0.100` SDK with `allowPrerelease: false` and `rollForward: latestFeature`.
- **Zstd GeoParquet reads exist only in the net11 build.** `GeoParquet.Decompress` guards its
  `ZstandardStream` branch behind `#if NET11_0_OR_GREATER` (the BCL only ships Zstd from .NET 11); the
  `#else` arm, compiled into the net10 library build, throws a `GeoConvertException` telling the caller a
  .NET 11 build is needed. Tests run on net11 only, so `GeoParquetInteropTests.Reads_parquet_net_zstd`
  asserts a successful read (it reads back a Parquet.Net Zstd file) and covers the decompression arm.
  The net10 `#else` rejection is **not** exercised by any test — Coverlet only measures the net11
  assemblies, and uncompiled lines are absent from the cobertura report rather than counted as missed,
  so the 100% gate says nothing about it. Leave the `#if` in place while net10 is a library target.
- `GeoConvert` exposes internals to the test project via `InternalsVisibleTo` (so helpers like the
  FlatBuffers builder are unit-testable and adversarial inputs can be crafted). Because Polyfill is a
  source package compiled into each assembly, the Tests project must **not** reference Polyfill itself —
  it consumes GeoConvert's copy through IVT; a second copy causes ambiguous-extension build errors.
  `GeoConvert.Skia` and `GeoConvert.ImageSharp` do the same, so the tests can drive their internal
  `SkiaSurface` / `ImageSharpSurface` directly: the surfaces' primitive guards (fully transparent fill,
  empty ring, sub-two-point chain) are unreachable through the renderer pipeline, which never emits any
  of them. All three sign with `src/key.snk`, so every IVT entry carries the same public key.
- Tests use TUnit + Verify.TUnit. `RoundTripTests` write→read→`Verify` the resulting
  GeoJSON (so the snapshot shows what each format preserves); `SerializeTests` snapshot raw output;
  shared fixtures are in `src/Tests/Sample.cs`.
