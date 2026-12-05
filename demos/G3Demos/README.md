# geometry3Sharp browser demos (G3Demos)

Interactive demos that run the real library in the browser: a standalone Blazor WebAssembly app that references
`geometry3Sharp_netstandard.csproj` (its `netstandard2.0` build) and `addons/geometry3Sharp.Clipper2` and draws with three.js.
They are dogfooding: the library used the way a customer would use it, with the result checks a customer would run shown next to every result. The
findings are in [docs/research/DOGFOODING_DEMOS_2026-11.md](../../docs/research/DOGFOODING_DEMOS_2026-11.md).

| Demo | Library entry | Inputs & knobs | Checks shown |
|---|---|---|---|
| Exact Boolean | `SolidBooleanPipeline`, `ExactMeshBoolean`, `ExactMeshImprint`, lazy `ExactMesh` chain | box, bored flange, spur gear, L-bracket, trefoil knot, pocket/keyway cutters, or **uploaded mesh**; N-ary chain bores; overlap, fine gap `10^-k`, rotation, near-coplanar tilt `10^-k` rad, scale `2^k`, `TargetFraction` | status and error, `Report` (clean, contacts, rounding volume, route, stage times), imprinted curve count, result checks, analytic volume, inclusion-exclusion, bit-identity under `2^k` |
| Robust repair | `MeshRobustRepair` (defaults) | sphere, box, torus, bored flange, thin-rib housing, spur gear, housing+bolt assembly, or **uploaded mesh**; unwelded soup, flipped faces, holes, jitter, top-plate crack gap `10^-k`, duplicates, overlapping shell, crossing fins | before and after checks, red boundary edges, `ResultPath` and reasons, volume IoU, functional bore-clearance and multi-body checks |
| Remeshing | `Remesher`, `RemeshQualityPass`, `Reducer` (`MaxDeviation`) | coarse box, twisted bar, sphere, torus, flange, gear, L-bracket, genus-2, corrugated torus, twisted gear, or **uploaded mesh**; isotropic remesh or certified simplification, target edge / fraction, guards, crease angle, `RemeshQualityPass`, scale `2^k` | result checks, inverted triangles, minimum quality, slivers, max vertex distance, `RemeshQualityPass` angle lift, guard counters, time |
| Alpha wrap | `MeshAlphaWrap`, `PassageWrap` | sphere with holes, open curved sheet, torus & trefoil+outlier point clouds, thin plate, two cubes with gap, assembly, bored block, 2-bore flange (`PassageWrap` with 2 orthogonal pins), or **uploaded mesh/point cloud** | status, used alpha/offset, coarsening, estimated vs actual triangles, result checks, input points inside, min/max distance vs offset, shells & nested shells, certified pin clearances |
| Contouring & TPMS | `TpmsLattice`, `MeshOffset`, `AdaptiveDualContouring`, `ContourLoftStack`, `DualContouring`, `MarchingCubes` | TPMS in box/sphere/torus/flange/uploaded mesh (`TwoLevelSheet`, `Enclosure`); `MeshOffset` on box/L-bracket/flange/torus/uploaded mesh; CSG drilled sphere adaptive DC; 1-to-2 branching `ContourLoftStack`; box/sphere DC & MC | status, volume fraction, wall thickness, band certificate, octree cluster reduction, analytic reference volumes, result checks |
| Quad remesh | `QuadRemesher`, `CrossField`, `DPolyMesh` | torus, sphere, sharp box, L-bracket, spur gear, twisted bar, or **uploaded mesh**; target edge, `PureQuads`, `PreserveCreases`, `SizeAdaptation`, `CurvatureAlignment`, CrossField overlay | `PolyMeshMetrics` (quad share, face mix, irregular vertices, Euler characteristic, manifoldness, 95% corner deviation & aspect), `PureQuadStatus`, true quad wireframes, `.obj` quad export |
| Geodesics | `PolyhedralGeodesicDistance`, `MeshGeodesicDistance`, `IntrinsicTriangulation`, `MeshGeodesicPath`, `MeshGeodesicBezier` | torus, wavy saddle sheet, genus-2, L-bracket, sphere, or **uploaded mesh**; exact MMP vs heat vs intrinsic-refined heat, source/target sliders, isolines, shortest path & geodesic Bezier curve | reached vertices, max distance, heat vs exact error, path length >= Euclidean chord, intrinsic refinement insertions |
| Tet mesh | `MeshTetrahedralization`, `TetMeshMarkers`, `TetMeshWriter` | box, sphere, flange, L-bracket, torus, or **uploaded mesh**; `RelativeAlpha`, `TargetEdgeLength`, `GradingFactor`, `CreaseAngleDegrees`, interactive cutaway slice | `TetMeshQuality.NotValidReason` (exact validity), degenerate tet count (0), min/max dihedral angle, tets below 10 deg, total volume, `.msh` (Gmsh 4.1) export |
| Analysis | `MeshWallThickness`, `MeshCurvature`, `MeshDeviation`, `PrimitiveFit3` | thin-rib housing, flange, torus, gear, L-bracket, sphere, corrugated torus, twisted gear, or **uploaded mesh**; wall thickness (Ray / SDF / InscribedSphere), Mean & Gaussian curvature, signed deviation + certified Hausdorff, RANSAC primitive fit | thickness min/median/p5/p95, Gauss-Bonnet Euler check, certified Hausdorff `[lower, upper]`, RANSAC inlier share & RMS error, per-vertex heatmaps |
| UV Atlas | `UVAtlasGenerator`, `MeshDiscCut`, `BoundaryFirstFlattening`, `ConeFlattening` | torus, sphere, L-bracket, genus-2, flange, corrugated torus, twisted gear, or **uploaded mesh**; Auto / Charts / Cones / SingleChart, distortion limits, 3D checkerboard + red seams or 2D packed chart layout | exact overlap & inversion count (0), chart/cone count, packing coverage, seam length, mean area & conformal distortion |
| 2D & Clipper2 | `QualityMesh2`, `ConstrainedDelaunayMesh2`, `Clipper2Polygons` | plate with 3 holes + divider, 10-tooth gear profile + bore, L-plate with narrow slot, Norway island coastline, Clipper2 parcel/footprint union + setback offset + difference | min triangle angle vs target, Steiner point count, constraint recovery, Clipper2 polygon/hole counts and free area |
| Terrain & CSF | `TerrainSlopeDesign`, `TerrainGridTin`, `ClothSimulationFilter` | procedural hilly terrain with cut/fill pad (and UTM `LocalFrame` toggle), error-certified DGM-to-TIN with breakline, synthetic LiDAR point cloud with building/canopy outliers | cut/fill/net volumes, catch lines, `UsedMinFeatureSize`, TIN surface error <= `Epsilon`, CSF ground classification accuracy |
| Tolerance bands | `ToleranceBandBoolean`, `ToleranceSolid.FromNominal` | pin in a hole, bolt in a bracket bore, stacked blocks, crossing bars, or **uploaded mesh** (closed, polyhedral; paired with a box); Union / Intersection / Difference, +/- tolerance | certain / possible / uncertain-band regions, volume intervals, and for Intersection a fit verdict (certainly clear / certainly collides / undecided) |
| Terrain offset | `TerrainOffset` | hill, ridge with a valley, terraced slope, bowl with a pit, rough terrain (sum of sines), or **uploaded mesh** (used as a height field); signed distance (negative = below), grid resolution | success or error, terrain vs offset triangle count, min / max distance from the offset to the terrain |
| Certified remesh | `CertifiedRemesher` | sphere, torus, ellipsoid, rounded box, cube, knife-edge wedge (not certifiable on purpose), or **uploaded closed mesh**; maximum ball radius, `MaxSamples` | certificate status with its meaning, violations, input vs result triangles, max distance result to input, input and result side by side |
| Deformation | `ArapMeshDeformer`, `BiharmonicMeshDeformer` | subdivided bar, remeshed cylinder, torus, or **uploaded mesh**; bend, twist, and stretch handle motions | solver convergence/iterations/energy, mesh cleanliness, volume preservation ratio |

### Norway coastline quality mesh

The **2D Meshing → Norway island coastline** example meshes a northern Norwegian island outline from the
[Natural Earth 1:10m land polygons, version 5.1.1](https://www.naturalearthdata.com/downloads/10m-physical-vectors/10m-land/).
Natural Earth places its vector data in the [public domain](https://www.naturalearthdata.com/about/terms-of-use/).
The demo downloads the versioned shapefile on selection from Natural Earth's CORS-enabled repository, checks its
SHA-256, and extracts the 360-point island outline in memory. It drops the repeated closing coordinate, rounds to nine
decimal places, and applies an approximate equirectangular projection centered at 68.6° N, scaled to demo units.
A network connection is required the first time the scenario is selected in a browser session. The source URL and checksum
are in `Demos/NorwayCoast.cs`. This example is for demonstration, not navigation or surveying.

At the default 25° target the outline produces 957 triangles and 675 vertices. Its smallest triangle is 21.87°, but the
single below-target triangle is `InputAngleExemptedTriangles`: it spans the 49.90° input corner at point 92, not a Steiner-limit
failure. The same classification holds at 30° and 33°; the demo shows the raw minimum and the exempted count separately.

### Client-side local upload & export (zero license issues)

Built-in inputs are procedural C# under the repository's Boost Software License 1.0. The optional Norway coastline example fetches public-domain data as described above; no external mesh files are committed.
For real-world examples, the [Smithsonian Open Access 3D collection](https://3d.si.edu/collections/openaccesshighlights) includes detailed scans marked CC0. Check the rights statement on the individual model, download a supported mesh format, and select it with the local uploader. Smithsonian describes its CC0 release in its [Open Access FAQ](https://www.si.edu/openaccess/faq).
In addition, the **Local mesh (in-browser)** uploader parses `.obj`, `.stl`, `.off`, `.ply`, `.3mf`, `.glb`, `.gltf`, `.xyz`, and `.g3mesh`
files purely in WebAssembly memory via `StandardMeshReader`'s `Stream` overload (with a 25 MB limit, optional recentering for UTM/large
coordinates, and automatic pausing of `run on change` above 25k triangles). Nothing is uploaded to a server or stored in the repository.
Results can be exported back to disk as `.obj`, `.stl`, `.glb`, quad `.obj` (`PolyMeshIO.WriteOBJ`), or Gmsh 4.1 `.msh` (`TetMeshWriter`).

Result checks (`Demos/Core.cs`, `MeshCheck`): closed (boundary edges and `ExactMeshBoolean.IsWindingClosed`), manifold
vertices, finite coordinates, components, `MeshRobustRepair.NotCleanReasons`, volume and area. A failure or refusal is
shown with its status and error, never hidden; a success whose result does not pass the checks is shown in red.

Circles and curves in procedural generators use exact rational arithmetic (`Shapes.Circle`), not `Math.Sin` / `Math.Cos`,
whose bits differ between native .NET and the browser: native and browser runs get the same input bits.

## Published demo

https://harmengrossedeters.github.io/geometry3Sharp/ (GitHub Pages, owner OK 2026-11-25). `.github/workflows/pages.yml`
publishes it on every master change of the demos (or of the workflow), once a day (03:17 UTC, so library changes reach the
page within a day without an AOT build per library merge), and on demand:

- an AOT publish (`-p:RunAOTCompilation=true`, the `wasm-tools` workload): about 4 minutes, the operations run about 2x native instead of about 10x;
- the browser check below on the published files, before the upload (the job fails on a console error);
- the base path set to `/<repository>/`, a `404.html` copy of the page (any deep link opens the app) and `.nojekyll`.

## Build and run

```
dotnet build demos/G3Demos -c Release
dotnet publish demos/G3Demos -c Release -o <dir>
```

Serve `<dir>/wwwroot` with any static file server (the page works from any sub path) and open it. three.js 0.170.0 (MIT)
is loaded at runtime from `cdn.jsdelivr.net` through the import map in `wwwroot/index.html`, pinned by sha384 integrity
hashes of the npm package's files; it is not in the repository. CI builds the demo (`dotnet build`, linux job), so a library
change that breaks it shows there; the browser check below stays local.
`dotnet run --project demos/G3Demos` serves it locally too.

## Browser check

`e2e/smoke.mjs` loads the published app in headless Chromium (Playwright), runs every demo tab, tests client-side OBJ upload,
saves a screenshot per demo and fails on any console error, page error or failed request. The CDN requests of the
import map are answered from a local copy of the same three.js version, so it needs no network:

```
npm pack three@0.170.0 && tar xzf three-0.170.0.tgz          # in a scratch folder, never committed
NODE_PATH=$(npm root -g) node demos/G3Demos/e2e/smoke.mjs <dir>/wwwroot <scratch>/package <screenshot dir>
```

The result-line parser of the smoke check has its own unit test (node 22, no browser):

```
node --test demos/G3Demos/e2e/probe-result.test.mjs
```

With three more arguments it also runs cases of `e2e/cases.json` in WebAssembly (JS interop into `Probe.RunCase`, the
code path of the UI) and writes one line per case: `... <cases.json> <name regex> <out.txt>`.

## Layout

- `Demos/`: the demo logic in plain C# (no UI): `Core.cs`, `ComplexShapes.cs`, `MeshUpload.cs`, `Probe.cs`, and the 16 `*Demo.cs` modules.
- `Pages/DemoPage.razor`: the parameter panel, local upload/export, viewer clip plane, canvas, and status panel.
- `wwwroot/js/viewer.js`: the thin three.js layer (meshes, vertex colors, UV checkerboard, clipping plane, point clouds, file download).
- `e2e/`: the browser check and the case list.

The library project excludes `demos/**` from its compile items (`geometry3Sharp_netstandard.csproj`), as it does for
`tests/`, `benchmarks/` and `tools/`; nothing else in the library or its package changes.
