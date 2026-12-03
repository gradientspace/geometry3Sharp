# File Formats & I/O

`geometry3Sharp` supports standard triangle mesh formats through `StandardMeshReader` and `StandardMeshWriter`, plus specialized readers and writers for point clouds, quad/polygon meshes, tetrahedral meshes, height grids (DGM/DTM), and 2D vector geometry.

---

## Triangle Mesh & Point Cloud Formats

- **Namespace & classes:** `g3.StandardMeshReader`, `g3.StandardMeshWriter`, `ReadOptions`, `WriteOptions`
- **Error handling:** `WriteMesh` returns `IOWriteResult` (`IOCode` + message) without throwing; `StandardMeshReader.ReadMesh` returns `null` on read failure (and throws if a file reads cleanly but contains no mesh).
- **Non-finite coordinates:** by default (`ReadOptions.AllowNonFiniteCoordinates = false`), NaN or infinite vertex coordinates (including text values overflowing `double`) fail with `IOCode.FileParsingError` on every .NET runtime. Set `AllowNonFiniteCoordinates = true` to accept them.
- **Example:** [MeshIOExample.cs](../examples/MeshIOExample.cs)

```csharp
using g3;

DMesh3 mesh = StandardMeshReader.ReadMesh("scan.glb");
if (mesh != null) {
    IOWriteResult res = StandardMeshWriter.WriteMesh("scan.3mf", mesh, WriteOptions.Defaults);
    if (res.code != IOCode.Ok)
        Console.WriteLine(res.message);
}
```

### Supported Formats

| Format | Read | Write | Key features & defaults |
|---|---|---|---|
| `.obj` | yes | yes | Materials (`.mtl`), face groups, UVs, vertex colors extension |
| `.stl` | yes | yes | ASCII (read as `double`) and binary (`WriteOptions.bWriteBinary`, `float32`) |
| `.off` | yes | yes | Fan-triangulates polygons; fewer faces than declared, or a face with a missing or out-of-range vertex index, is `FileParsingError` (a bad face line is named by its line number) |
| `.g3mesh` | yes | yes | Packed binary `DMesh3` (`gSerialization`); validates counts and topology on restore, rejects non-finite coordinates (unless `AllowNonFiniteCoordinates`) |
| `.xyz` | yes | yes | ASCII point cloud (`x y z` or `x y z nx ny nz`), vertex-only `DMesh3` |
| `.ply` | yes | yes | ASCII & binary (LE/BE read, LE write); normals, colors, UVs, point sets |
| `.3mf` | yes | yes | Core spec; build items, components, transforms; converts to mm by default |
| `.glb` / `.gltf` | yes | yes | glTF 2.0; node transforms applied, primitives as face groups, normals/colors/UVs; on an error nothing is appended to the builder (#1786); indices must be unsigned integer accessors |

### Precision, Units & Large Coordinates (UTM)

- **float32 output at UTM-sized coordinates:** binary STL (`WriteOptions.bWriteBinary`) casts every vertex to `float32`, and many glTF/GLB and 3MF consumers read positions as `float32`. A `float32` has 24 mantissa bits, so at 5,000,000 m the spacing is 0.5 m and a vertex moves by up to 0.25 m. Recentre before writing (translate by the bounding-box center), keep the offset, and add it back after reading; `MeshIOExample.Float32RoundTrip` ([source](../examples/MeshIOExample.cs)) shows the error with and without. `GLTFWriter` and PLY need no manual step (see below).
- **STL (`STLWriter` / `STLReader`):** ASCII STL is written with `RealPrecisionDigits` decimals (`MeshIOUtil.FormatFixed`: the exact decimal value rounded to the nearest, an exact tie to even, as `F` on .NET 10 and as 1.0.324 wrote there; the same text on .NET Framework, whose `F` kept 15 significant digits, #1826) and `STLReader` parses its vertices as `double` (correctly rounded, invariant culture), and its welding strategies compare them in `double`, so an ASCII round trip keeps the precision also at UTM coordinates (#1803; before, ASCII was read as `float32` too). For ASCII files of other tools this means: two copies of a vertex written with different digits that round to the same `float32` are two points now (only the tolerant weld, within `WeldTolerance`, joins them), and a coordinate beyond the `float32` range is finite. Binary STL stays `float32` by the format; recentre before writing it, as above.
- **OFF and the OBJ attributes (`OFFWriter`, `OBJWriter`, `SimpleQuadMesh.WriteOBJ`):** OFF positions are written with `RealPrecisionDigits` decimals (15 by default), OBJ colours with 8 and normals and UVs with 10, as the exact decimal value rounded to the nearest (an exact tie to even, as `F` on .NET 10), the same text on every framework (#1826; .NET Framework's `F` format kept only 15 significant digits, so at UTM coordinates the last digits were lost). An OFF coordinate reads back exactly where the decimals give 17 significant digits (`abs(x) >= 10` with 15). `SimpleQuadMesh.WriteOBJ` writes positions as `OBJWriter` does (the shortest exact text, invariant culture; before, the current culture's decimal separator).
- **PLY (`PLYReader` / `PLYWriter`):** positions are written as `double` unless `WriteOptions.RealPrecisionDigits <= 7`. Face-less `.ply` files load as vertex-only `DMesh3` point sets, which `MeshAlphaWrap(mesh)` accepts directly.
- **glTF / GLB (`GLTFReader` / `GLTFWriter`):** glTF stores `float32` vertex positions. To preserve precision at large coordinates (such as UTM), `GLTFWriter` writes vertices relative to each mesh's bounding-box center and stores the center in the node translation. `GLTFReader` applies the node transform in `double`. Coordinates are not axis-converted (glTF is Y-up in meters). Materials, Draco, and meshopt are not supported.
- **3MF (`ThreeMFReader` / `ThreeMFWriter`):** `ThreeMFReader.ConvertToMillimeters` is `true` by default. `ThreeMFWriter` writes coordinates unscaled in its configured `Unit` (millimeter by default). The package is byte-reproducible (output change, owner 2026-11-22): every zip entry carries the fixed time 1980-01-01 00:00:00 instead of the time of the write, so two writes of the same meshes with the same options give the same bytes on one runtime and operating system.
- **XYZ (`XYZReader` / `XYZWriter`):** reads `x y z` or `x y z nx ny nz` per line into a vertex-only `DMesh3`; `XYZWriter` writes round-trip exact decimal values.

---

## Specialized Geometry Formats

| Domain | Classes | Formats | Notes |
|---|---|---|---|
| Quad / polygon meshes | `g3.PolyMeshIO` | `.obj`, `.ply` (ASCII & binary) | Preserves whole quads and n-gons (`DPolyMesh`); used by `QuadRemesher` |
| Tetrahedral meshes | `gs.TetMeshWriter` | `.mesh` (Medit), `.msh` (Gmsh 4.1 / 2.2), `.vtk` (legacy ASCII) | Writers only (no readers); exports boundary patch markers & region refs |
| Height grids (DGM / DTM) | `g3.HeightGridReader`, `g3.HeightGridWriter` | `.xyz` (regular lattice), `.asc` (ESRI ASCII Grid) | Status-based error reporting, no-data gaps; feeds `TerrainGridTin` |
| 2D vector export | `g3.SVGWriter` | `.svg` | Exports 2D curves, polygons, and polylines |
| Triangle 2D meshes (CLI) | `g3cli mesh2d` | `.poly`, `.node`, `.ele` | Exchange format for 2D constrained/quality meshing ([g3cli README](../../tools/g3cli/README.md)) |

### Further Reading

- [Getting Started](getting-started.md) — `DMesh3` basics and project setup.
- [Terrain & Point Clouds](terrain-and-pointclouds.md) — `HeightGrid`, `TerrainGridTin`, and point cloud reconstruction.
- [2D & Tetrahedral Meshing](meshing-2d-and-tet.md) — `TetMeshWriter`, `TetMeshMarkers`, and `QualityMesh2`.
