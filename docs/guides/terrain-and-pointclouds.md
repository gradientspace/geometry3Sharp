# Terrain Engineering & Point Cloud Processing

This guide covers height grids (DGM/DTM) and error-certified TIN generation (`HeightGrid`, `TerrainGridTin`), certified slope design (`TerrainSlopeDesign`), cut/fill cell volumes (`TerrainCellVolumes`, `TerrainVolumeDifference`), terrain safety lines and dual contouring, LiDAR ground filtering (`ClothSimulationFilter`), and point cloud normal estimation and surface reconstruction (`PointCloudNormals`, `PointCloudSurface`).

---

## Height Grids (DGM / DTM) & Certified TINs

- **Namespace & classes:** `g3.HeightGrid`, `g3.HeightGridReader`, `g3.HeightGridWriter`, `gs.TerrainGridTin`, `gs.TerrainBreakline`
- **Example:** [TerrainToolsExample.cs](../examples/TerrainToolsExample.cs); the chain DGM, TIN, volumes, crests, safety line: [TerrainPipelineExample.cs](../examples/TerrainPipelineExample.cs)
- **Input / mutability:** Reads regular-lattice XYZ ASCII and ESRI ASCII Grid (`.asc`) rasters with no-data gaps (status codes instead of exceptions).
- **Guarantees & limits:**
  - `HeightGrid.BuildMesh` builds the full 2-triangles-per-cell grid TIN.
  - `TerrainGridTin` produces a drastically lighter TIN with a **certified exact vertical error**: the exact maximum distance between the TIN and the grid surface is at most `Epsilon` (reported in `SurfaceError`, including output world-coordinate rounding).
  - Breaklines (`TerrainBreakline`) are preserved as edge chains using either grid heights or surveyed input `z` heights (`TerrainBreaklineHeights`, `BreaklineError`); no-data cells are omitted.
- **CLI:** `g3cli dgm`, `g3cli dgm_tin` ([g3cli README](../../tools/g3cli/README.md)).
- **Further reading:** [TERRAIN_DGM_TO_TIN.md](../design/TERRAIN_DGM_TO_TIN.md)

---

## Certified Slope Design (`TerrainSlopeDesign`)

- **Namespace & classes:** `gs.TerrainSlopeDesign`, `SlopeToe`, `SlopeSpec`, `SlopePiece`, `SlopeRamp`, `CatchLine`, `TargetHeightLine`
- **Input / mutability:** Takes toe lines (`SlopeToe`) and a terrain `DMesh3` height field; generates slope surface, catch lines, target-height bench lines, volumes/areas, and composite terrain.
- **Guarantees & limits:**
  - **Never steeper than specified:** Every output triangle is verified exactly against its slope and supporting toe. Any uncertifiable design fails with `SlopeViolation` (`StatusKinds.NotCertified`) rather than returning an invalid slope.
  - **Tolerance-certified composite:** Composite stays within `Tolerance` (required; no library default) of the theoretical cut/fill clamp (`max(S_fill, min(T, S_cut))`), except for catch-point step shifts of up to `2 * UsedMinFeatureSize`; where cut and fill slopes meet at a toe crossing (`Directions.Auto`) the shift can be larger by the snap of the two catch points onto each other (up to the larger of `UsedMinFeatureSize` and 1e-4 of the toes' size). The shift is measured per composite and included in `CatchLine.ProvenUncertainty`.
  - **Catch-line accuracy:** Reports both local `CatchLine.Uncertainty` and certified `CatchLine.ProvenUncertainty` (checked against `RequiredCatchLineAccuracy`), plus `CatchLineBandWithoutLine` where slope and terrain approach within the uncertainty band away from the catch line.
  - **Determinism:** Independent of toe-piece ordering; single-threaded; bit-identical under power-of-two scaling.
- **Example:** [TerrainSlopeExample.cs](../examples/TerrainSlopeExample.cs)
- **Further reading:** [TERRAIN.md](../design/TERRAIN.md), [TERRAIN_RAMPS.md](../design/TERRAIN_RAMPS.md)

```csharp
using g3;
using gs;

var design = new TerrainSlopeDesign {
    Toes = { SlopeToe.Constant(toePoints, closed: true, SlopeToe.Sides.Outside, SlopeSpec.Ratio(1.5)) },
    Terrain = tin,
    Tolerance = 0.05,        // required accuracy in meters
    BuildComposite = true
};
design.Compute();            // check Status (NoDaylight returns false with a partial result)
if (design.Status != TerrainSlopeDesign.Statuses.Success
    && design.Status != TerrainSlopeDesign.Statuses.NoDaylight)
    Console.WriteLine($"{design.Status} ({design.StatusKind}): {design.Message}");
```

### Key Options & UTM Local Frame

- **Slope directions & specs:** Cut, fill, or mixed `Directions.Auto`. Specify slopes via `SlopeSpec.Ratio(n)` (`1:n`), `Percent`, `Degrees`, or `Rise` (open toes use `Left`/`Right` sides with lateral limits; closed toes use `Inside`/`Outside`).
- **Bench levels & ramps:** `TargetHeights` extracts level lines (`TargetHeightLines`); `Ramps` cuts access ramps into cut slopes (`SlopeRamp`, cut-only in phase R1).
- **Composite modes:** `CompositeKinds.Full` (default) outputs the entire modified terrain; `CompositeKinds.Replacement` outputs only the replaced patch along with `ReplacedTerrainTriangles` and `CompositeTerrainVertices`.
- **UTM coordinates & `LocalFrame`:** Because output vertices round to world coordinates, `UsedMinFeatureSize` scales with coordinate magnitude (~1.5 cm at UTM with default `SlopeMargin`, micrometers near origin). Enable `LocalFrame = true` to compute in a local origin near the toes (`UsedOrigin`); all outputs are returned in that local frame (add `UsedOrigin` to XY to map back to world coordinates, noting half-ULP rounding is outside exact checks). While `Compute()` runs with `LocalFrame = true`, `Terrain` is translated in place and restored bit-for-bit on return (do not share that `Terrain` across concurrent threads).
- **Fan-direction cap (`MaxFanDirections`, default `512`):** Rejects excessively tight `Tolerance` values requiring too many cone facets per corner (`InvalidInput`, naming a valid `Tolerance`).

### Status Reference

| Status | `StatusKind` | Meaning & action |
|---|---|---|
| `Success` | `None` | Complete, certified result |
| `NoDaylight` | `None` | Slope did not reach terrain everywhere (`IsComplete = false`); partial result kept (`EndReasons.FootprintBoundary`, `HeightLimit`). Extend terrain or set `HeightLimit` |
| `InvalidInput`, `NotHeightField` | `InvalidInput` | Invalid toe/slope/parameter (`ToeProblems`) or non-height-field terrain under slope |
| `ToeSteeperThanSlope`, `ToeUndercut`, `ToeOvertopped`, `RampNotOnWall` | `GeometricallyInfeasible` / `UnsupportedByMethod` | No surface meets the spec (`ToeProblems` / `RampProblems` name offending segments) |
| `NotImplemented` | `UnsupportedByMethod` | Varying slope along one segment, non-cut ramp, or unsupported ramp turn |
| `SlopeViolation`, `CatchLineAccuracyNotReached` | `NotCertified` | Could not certify within `Tolerance` or `RequiredCatchLineAccuracy`; widen `Tolerance` or enable `LocalFrame` at UTM |
| `Cancelled` | `Cancelled` | `CancelF` returned `true`; no result |
| `CompositeFailed`, `Failed` | `Internal` | Internal failure (`CompositeFailed` still keeps `SlopeSurface` and `CatchLines`) |

---

## Cut/Fill Cell Volumes, Terrain Tools & LiDAR Ground Filtering

| Task | Classes | Notes |
|---|---|---|
| Cut/fill volumes per regular XY lattice cell | `gs.TerrainCellVolumes`, `gs.TerrainVolumeDifference` | Exact up to rounding; cell sums match whole-footprint `TerrainVolumeDifference`; reports outside-lattice remainder; deterministic |
| 3D blocks: cut/fill per cell and elevation band | `gs.TerrainCellVolumes.BandBoundaries`, `BlockCutVolume`, `BlockFillVolume` | See [3D blocks](#3d-blocks-elevation-bands); exact up to rounding; bands add up to the 2D cell volumes; CLI `cell_volumes --bands` |
| Terrain dual contouring & safety lines | `gs.TerrainDualContouring`, `gs.TerrainSafetyLines` | Deterministic overlap removal; bounded safety-line certification (`MaxCertifySteps`, `MaxSourcePoints`, `MaxRefinedTriangles`); what `Success` means per mode: see [Safety lines: what Success means](#safety-lines-what-success-means) |
| LiDAR ground classification | `gs.ClothSimulationFilter` | Separates ground vs. non-ground points from 3D point clouds (Zhang et al. 2016) |

- **Example:** [TerrainToolsExample.cs](../examples/TerrainToolsExample.cs) (`CellCutFillVolumes`, `CellBlockVolumes`)

### 3D blocks (elevation bands)

Set `BandBoundaries` on a `TerrainCellVolumes` before `Compute()` to split every cell column by elevation: boundaries `b0 < b1 < ... < bm` give the bands `[b_k, b_k+1]`; in absolute z, not relative to any local origin; the ends may be `double.NegativeInfinity` / `double.PositiveInfinity` (`{ -inf, +inf }` is one band over all heights).

- **Result:** `BlockCutVolume` / `BlockFillVolume`, index `band * NX * NY + i + NX * j` for the cell `(i, j)`; `BandCount` bands. A block holds the volume of the part of the column between the surfaces whose z lies in the band: cut where `After` is below `Before`, fill where it is above. Heights outside `[b0, bm]` are not counted; with infinite ends the bands add up to `CutVolume` / `FillVolume` of the cell (relative 1e-12 in the tests).
- **Exactness:** the overlay polygons are additionally split at the lines where either surface crosses a band boundary, so the clamped thickness is linear on every part and is integrated exactly like the 2D case. Without `BandBoundaries` nothing changes (the 2D outputs are bit for bit the same, with or without bands).
- **Failure:** `Compute()` returns `false` for fewer than two boundaries, a NaN, boundaries that are not strictly increasing, or more than `MaxCells` (2^20) blocks (bands times cells).
- **Limits:** a thickness below 1e-10 times the larger of 1 and the largest bounds extent counts as zero (as in 2D; for an extent below 1 the tolerance is 1e-10, not scaled with the extent); volumes only (no per-block areas); the cost grows with the bands that a polygon touches, not with the number of bands.
- **CLI:** `g3cli cell_volumes before after --cell-size 10 --bands -inf,100,110,inf --blocks_output blocks.csv` ([2D & Terrain](../../tools/g3cli/docs/2d-and-terrain.md#cell_volumes--tpms)).
- **Example:** `TerrainToolsExample.CellBlockVolumes()`.

### Safety lines: what Success means

`TerrainSafetyLines.Status == Success` means that the lines were drawn; what they guarantee depends on the mode (#1833):

- **Horizontal:** the line's vertices lie on `SafetyDistance`, and the line is at most `Tolerance` inside it (chords of arcs; up to the rounding of the coordinates; proven for any set of sources, points, crest polylines or several crests, #2037). It is not bounded outside: across the inner side of a crest corner the chords lie farther out, on the safe side (eg 0.09 at the default `Tolerance` of 0.01 on a right-angled corner at 8 m; it grows with the edge length near the sources).
- **Guaranteed:** the lines lie on the safe side (`MinLineDistance >= SafetyDistance`, the straight 3D distance, exact; a run with a line inside it is `NotCertified`, also with `RequireCertified` false, and keeps the lines for inspection). That they lie at most `ExcessTolerance` beyond it holds only if `Certified` is true: with `RequireCertified` false (the default) an uncertified result is still `Success`, with `MaxExcess` possibly infinite. Check `Certified`, or set `RequireCertified` to get `NotCertified` instead. The certificate doubles `SteinerPoints` until it holds (up to `MaxSteinerPoints`); its time grows quickly on large steep terrain. To bound it, set `MaxCertifyRelaxations` (no budget by default; about 6e-8 s per relaxation): a pass, the first one included, is not made when the work of the passes so far plus the most it can do would exceed it, and the result stays uncertified (`CertifyBudgetExhausted`; `NotCertified` with `RequireCertified`, the budget named in `Error`): at the points reached, or, if even the first pass would exceed it, with no excess bound at all (`MaxExcess` +infinity, `UsedSteinerPoints` 0; #2068). A pass at S points can make up to 9 T (1 + S)^2 relaxations for the T triangles of the certificate within its reach of the sources; to certify within a budget, raise it to at least what the passes up to the points needed can make. The certificate runs its shortest paths on a well-shaped triangulation of the terrain's own triangles near the sources (the same surface: the bound is the same distance), not on the refined terrain, whose triangles are slivers on steep terrain (#2068; where whole terrain triangles would give more triangles than the refined terrain, eg a few very large ones or long thin ones, it runs on the refined terrain). Where it ends uncertified on that triangulation and the budget did not stop it, the certificate runs again on the refined terrain, under the same budget (the work of both counts): at a tight `ExcessTolerance` the refined terrain, finer near the sources, can certify where the coarser triangulation does not. Its result is reported if it is certified or better (fewer uncertified segments, or as many and a lower `MaxExcess`); otherwise, and if the budget does not allow its first pass, the first result stays (`CertifyBudgetExhausted` when the budget stopped the second run). The 40 m ramps of slope 30 and 100 at 5 m (`benchmarks/TerrainSafetySlope`) are certified in 1.8 s (3 points, 7.6e6 relaxations) and 11.7 s (6 points, 1.0e8), against 12.8 s and 143 s on the refined terrain. The terrain is refined near the sources longest edge first: on the ramps of that benchmark 15 to 40 % fewer triangles than before, with a larger first percentile of their smallest angles.
- **Failures:** `Error` names the cause of a failed `Compute()` (null after a success). A null terrain or a source vertex id that is not a vertex of the terrain is `InvalidInput`; a `SteinerPoints` whose certificate graph would exceed `MaxCertifySteps` nodes is `TooLarge` (it threw before, #1786).
- **Units:** `Tolerance` (0.01) and `ExcessTolerance` (0.2) are absolute lengths in the terrain's units (1 cm and 20 cm for metres), not relative to `SafetyDistance`: set them for other units or scales. Or opt in with `TolerancesRelativeToSafetyDistance = true`: then they are `SafetyDistance / 500` and `SafetyDistance / 25` (the defaults at a `SafetyDistance` of 5), the two fields are not read, and the lines scale with the input (bit for bit at power-of-two scales). `UsedTolerance` and `UsedExcessTolerance` give the values of the last run.
- **AlongSurface:** no distance guarantee. The heat method overestimates the distance, so the line can lie inside `SafetyDistance` (on a rough 1 m grid at 12 m: up to 0.61 m at 74 of 210 points). `MeasureAlongSurface = true` measures it: `MinLineGeodesic` (the smallest distance of a line point, by `PolyhedralGeodesicDistance` on the band, refined and not remeshed, with the source points inserted) and `LinePointsBelowSafetyDistance`, valid only when `AlongSurfaceMeasured` is true (false if the measurement failed). A measurement, not a certificate (0.2 s of a 1.5 s run on an 81 x 81 grid); for a certified safe side use Guaranteed.
- **`DistanceGuaranteed`** says it in one flag after a successful `Compute()`: `true` for Horizontal, for Guaranteed only if `Certified`, and always `false` for AlongSurface (a `MeasureAlongSurface` measurement is not a certificate, so it does not set it); `false` after a `Compute()` that returned false. With no lines (sources off the terrain, a distance beyond it) it is `true` in Horizontal and, as `Certified`, in Guaranteed: there is nothing that could be wrong.

### Refusals of the ground filter and the terrain offset

- **`ClothSimulationFilter.Compute()`** returns `false` for no points, no finite point, a cloth larger than `MaxCells`, a cancel, or an invalid option: `ClothResolution` not finite and positive, `TimeStep` zero or not finite (it is used squared, so a negative step is the positive one), `ClassThreshold` not finite and non-negative, `SlopeStep` or `SlopeStepDown` NaN (before #1786 these gave `true` with a meaningless classification). A `false` leaves no output of an earlier run (`IsGround` and `ClothHeight` null, `ClothOrigin` zero, `Iterations` 0). `Error` says why (it names the invalid option); a null `Points` or `CancelF` is refused there too.
- **Units of the ground filter.** The defaults of `ClothResolution` (1), `ClassThreshold` (0.5), `SlopeStep` (1.5) and `SlopeStepDown` (20) are absolute lengths in the units of the points, chosen for metres and an airborne cloud of about one point per square metre. For another unit or point spacing, scale all four with the cloud (for millimetres, multiply them by 1000). Or opt in with `LengthsInPointSpacings = true`: then the four are multiples of the point spacing estimated from the cloud (`PointSpacing`, the median distance to the 6th nearest point as in `PointCloudNormals.Spacing`), so the defaults give a cloth at the spacing of the points and the classification scales with the cloud. A cloud of fewer than 7 different finite points is then refused.
- **`TerrainOffset.Compute()`** also returns `false` for a null terrain and for a `|Distance|` below 2^-40 of the largest terrain coordinate (rounded down to a power of two): below it the stepping cannot advance (#1786). A small `Distance` under a high relief, eg 1e-5 under 3000 m, is computed (it returned `false` before). `TerrainOffset.Error` says why `Compute()` returned `false`.

---

## Point Cloud Processing

Read and write point sets via `StandardMeshReader` / `StandardMeshWriter` using `.xyz` (`x y z` or `x y z nx ny nz`) or face-less `.ply` (loads as a vertex-only `DMesh3`).

- **Example:** [PointCloudExample.cs](../examples/PointCloudExample.cs)
- **Further reading:** [POINT_CLOUD_RECONSTRUCTION.md](../design/POINT_CLOUD_RECONSTRUCTION.md)

### 1. Alpha Wrapping Point Clouds (`MeshAlphaWrap`)

`new MeshAlphaWrap(points)` (or a vertex-only `DMesh3`) produces a closed, oriented, 2-manifold, self-intersection-free shell enclosing every point. It is not a detail reconstruction: noise below `Alpha` is smoothed over and gaps narrower than an `Alpha` ball are bridged.

- **Rule of thumb:** Choose `Alpha >= 2.5 * samplingSpacing` and `>= 4 * noiseSigma` to track the surface cleanly without spawning interior layers or cavities.

### 2. Outward Normal Estimation (`PointCloudNormals`)

- **Namespace & class:** `gs.PointCloudNormals`
- **How it works** (an implementation note, not a guarantee: the method may change): Computes unoriented axes via 16-nearest-neighbor PCA, then resolves outward sign using two probe points at `1.5 * (Alpha + Offset)` against an alpha wrap of the cloud (`Alpha` auto-selected from spacing/noise and widened up to 3× if a hole leaks inside). The contract is the diagnostics and statuses below.
- **Diagnostics:** Reports `Confident[i]`, `ConfidentFraction`, `Spacing`, `NoiseSigma`, `DegenerateCount`, and `Status` (`AlphaBelowCondition`, `AmbiguousOrientation` for open sheets/thin walls, `DegenerateInput`, `WrapFailed`). Exact duplicate points are merged.

### 3. Detailed Surface Reconstruction (`PointCloudSurface`)

- **Namespace & class:** `gs.PointCloudSurface`
- **How it works:** Estimates outward normals with `PointCloudNormals`, extracts the `0.5` iso-surface of the density-weighted fast winding number via `MarchingCubes` (`CubeSize` default `spacing / 2.5`) near the points, and seamlessly switches to the alpha wrap's signed distance across holes/gaps (`HoleFactor = 1.5` spacings) so holes close watertight.
- **Filtering & limits:** Removes small noise bubbles below `MinComponentAreaFraction` (`ComponentsRemoved`, `RemovedAreaFraction`). Returns `Success` for a single closed manifold component covering the points (`DataDropped` if `> MaxUncoveredFraction = 1%` of points sit farther than `CoverFactor = 4` spacings away). Memory scales at ~50 bytes per band node (`MaxGridNodes = 20_000_000`, ~1 GB).
