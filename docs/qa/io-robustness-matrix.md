# Reader and writer robustness matrix

Back to [QA Hub](README.md)

Date: 2026-11-29 (master 1570c2c4). Task: for every mesh reader and writer in `io/`, which hostile or damaged inputs are
tested, which are not, and which hazards (allocation from a header count, a silently wrong mesh, culture dependence,
non-finite output) are real. Form after [scale-position-matrix.md](scale-position-matrix.md).

## 1. How this was made (read before trusting a cell)

- **Tests**: read `ReaderFuzzTests` (blind seeded mutations), `ReaderFuzzReplayTests` + `tools/ReaderFuzzPilot` (systematic
  replay of truncations, replaced bytes, extreme aligned words, extreme number tokens), `DecimalCommaTests`,
  `NonFiniteCoordinatesTests`, `TextWriterRoundTripTests`, `MeshFormatFramesTests`, `STLReaderDoubleTests`,
  `SerializationRoundTripTests`, `PointCloudIoTests`.
- **Probes**: every cell marked **P** was run on 2026-11-29 with a throw-away console program (bytes built in the program,
  net10.0, master head, `StandardMeshReader` / `StandardMeshWriter`, cultures de-DE, fr-FR, ar-SA, tr-TR). Cells marked **R** are
  from reading the code only. **n/p** = not probed (covered by the fuzzers only, or out of scope of this pass). The probe program is not
  committed; the repros of section 4 are small enough to rebuild in a test.
- **Culture cells**: the first probe went through the default `StandardMeshWriter` / `StandardMeshReader`, which switch the thread to the invariant culture themselves (`WriteInvariantCulture`, `ReadInvariantCulture`), so it proved the switch, not the format classes. `WriterCultureTests` (PR #1876) repeats it with the switch off for the 9 formats obj, off, stl, ply, xyz, 3mf, glb, gltf and g3mesh, with normals, colors and UVs: it holds. Not covered: `SVGWriter`, `HeightGridWriter`, the `PolyMeshIO` writers and the Triangle writers (`TriangleWriters_AreCultureIndependent` covers the last).
- Cell language: **Y** = tested by a named test or fuzz target; **P-ok** = probed, behaves; **gap** = no test and (if probed) a
  hazard; **-** = not applicable.

What the fuzzers cover (so a cell does not repeat it):

| Layer | Mutators / inputs | Culture | Options |
|---|---|---|---|
| `ReaderFuzzTests` (150 cases per format, fixed seeds) | random bytes, truncation, duplicated slice, int32 word at a random place, inserted noise, header number (first 512 bytes) to an extreme count, text: any number token to 27 extreme tokens | forced to `InvariantCulture` | `ReadOptions.Defaults` only |
| `ReaderFuzzReplayTests` (targets stl obj off ply 3mf glb g3mesh minijson esri xyz poly node ele) | every truncation, 4 replaced bytes per position, 5 extreme words at every aligned position in the first 256 bytes, text only: every number to 20 extreme tokens | forced to `InvariantCulture` | defaults |
| Both | check: documented exception types only, bounded time, allocation `<= 64 MB + 4000 x input` (net10 only), `Ok` means valid structure and (second test) finite coordinates, size bounded by the input | - | - |

Consequences used below: **binary containers are not number-mutated** (`ReplayMutations` mutates number tokens only when the seed
is text; the glTF JSON inside a GLB and the XML inside a 3MF zip are not text to it), words are mutated only in the **first 256
bytes** (replay) or at random (150 cases), **no fuzz run uses a non-invariant culture**, and **no fuzz run uses a non-default
`ReadOptions`** (`AllowNonFiniteCoordinates`, `CustomFlags`, STL `Strategy`).

## 2. Readers

Columns: **Fuzz** = fuzz target / mutators; **Trunc** = truncated input; **Counts** = huge counts or sizes in the header, allocation before validation;
**Numbers** = NaN / inf / overflow; **Index** = out-of-range or negative indices; **Enc** = BOM / CRLF / lone CR / decimal comma;
**Leaks** = exception types outside the documented ones; **Gap** = what is missing.

| Reader | Fuzz | Trunc | Counts | Numbers | Index | Enc | Leaks | Gap |
|---|---|---|---|---|---|---|---|---|
| OBJ (`OBJReader`, `io/OBJReader.cs`) | `obj` + `poly-obj`: all mutators, replay | text: truncated line is a bad line (P-ok) | no preallocation from a count (R) | NaN / 1e999 -> FileParsingError (P-ok, `NonFiniteCoordinatesTests`) | 0, > count, negative-relative, int.MaxValue: face dropped, `Ok` (P); relative `-1 -2 -3` accepted (P-ok) | BOM, CRLF, lone CR, comma: read or bad line (P-ok); `\` continuation: not supported (P) | none (fuzz) | **H1, H5 fixed (#1869, #1871, 2026-11-29)**: an unreadable `v` / `vn` / `vt` / `f` line, a short `v` / `vn` / `f` line, and a face with index 0, beyond the count, int.MaxValue or a relative index before the first vertex are `FileParsingError` naming the line, no mesh in the builder (`ReaderDamagedFileTests`). Still tolerated: a short `vt`, a face with a repeated index (a collapsed quad `f 1 2 3 3` is common data) |
| OBJ materials (`.mtl`, `OBJReader.ReadMaterials`) | none | n/p | n/p | `MTL_BadValue_SkipsOnlyThatLine` | `usemtl` of an unknown material: warning (R) | n/p | n/p | no fuzz target for the MTL parser; it reads files next to the OBJ by name (path handling: see H9) |
| STL ASCII (`STLReader`, 1.0.324 class) **Y** (`STLRobustnessTests`: variants that read correctly) | `stl` text: all mutators, replay | truncated mid-facet: `Ok`, fewer triangles (P); no `endsolid`: `Ok` (P) | none (R) | NaN -> FileParsingError (P-ok); comma -> GenericReaderError (P, `DecimalCommaTests`) | - | BOM, CRLF, UPPERCASE: read (P-ok) | FormatException is turned into GenericReaderError by `StandardMeshReader` (documented) | **H2** `vertex 1 2` reads z = 0; vertices are grouped by three, not by facet: 7 vertex lines give 2 triangles, `Ok` (P) |
| STL binary (`STLReader.Read(BinaryReader)`) **Y** (`STLRobustnessTests`: variants that read correctly) | `stl` binary: all mutators, replay (count at byte 80 is in the replay window) | cut by 25 or 50 bytes: `Ok`, 3 of 4 triangles (P) | count int.MaxValue on a 4-triangle file: `Ok`, 4 triangles, no allocation (P); count -5: `Ok`, empty mesh (P) | NaN -> FileParsingError (P-ok) | - | - | none | **H3** header count is never compared with the file length: a truncated file is `Ok` |
| OFF (`OFFReader`, 1.0.324 class) | `off`: all mutators, replay | 2 of 4 faces: FileParsingError (fixed, #1871); 2 of 4 vertices: FileParsingError (P-ok) | counts 2e9 / negative: no allocation; FileParsingError / empty `Ok` (P-ok) | NaN -> FileParsingError (P-ok); `3.0` face count: FormatException -> GenericReaderError (R) | vertex index 4 of 4, -1, a short face line: FileParsingError naming the line (fixed, #1871) | BOM, CRLF, lone CR: read (P-ok) | none | **H4 fixed (#1871)**: truncated or invalid faces are `FileParsingError`; `Peek() >= 0` (a NUL line is a bad vertex line, not the end of the file); vertices and triangles go to the builder only after the whole file has been read |
| PLY ASCII (`PLYReader`) | `ply`, `ply-points`, `poly-ply` text: all mutators, replay; `PLYFormatTests` | fewer vertices / faces than declared: FileParsingError (P-ok) | 2147483647 vertices / faces / list length: FileParsingError at the end of data, no allocation (P-ok) | NaN, comma: FileParsingError (P-ok) | face index 9 of 4, -1, fewer than 3 vertices: FileParsingError naming the face (fixed, #1871) | n/p | EndOfStreamException is turned into FileParsingError (P) | **H5 fixed (#1871)**: a failed read leaves no mesh in the builder (the vertices and faces are read first, then given to the builder); dropped faces are errors |
| PLY binary | `ply`, `ply-points`, `poly-ply` binary: bytes, truncation, words (first 256 bytes) | EndOfStream -> FileParsingError (P-ok) | list count int.MaxValue with short data: FileParsingError (P-ok) | n/p | as ASCII (R) | big-endian: n/p | none | big-endian and `double` / `uchar` property variants are not in the fuzz seeds, but the readable variants are covered by `OFFPLYRobustnessTests` (every byte order, count and index type, double positions, extra properties and elements) |
| XYZ points (`XYZReader`) | `xyz`, `xyz-points` (blind); `xyz` replay is the **height grid**, not the point reader | n/p | none (R) | NaN -> FileParsingError (R) | - | n/p | none | the point reader is only in the blind fuzz (150 cases); no replay target |
| 3MF (`ThreeMFReader`) | `3mf`: bytes, truncation, words; the zip container deflates the XML | zip errors -> FileParsingError (R) | `MaxElements = 50e6` counts parsed elements (R, zip-bomb guard) | NaN / inf -> FileParsingError (`NonFiniteCoordinatesTests`) | triangle index outside the vertices: FileParsingError (R, line 339) | - | none (fuzz) | **gap**: XML numbers and attributes are not mutated (the XML is inside the zip); no hostile zip (many entries, huge declared size, zip64) beyond what a byte flip yields |
| GLB / glTF (`GLTFReader`, `MiniJson`) | `glb`: bytes, truncation, words in the first 256 bytes; `minijson` text target | truncated chunk: FileParsingError (R, line 215) | **H6** `new double[count * components]` before the bufferView is checked: count 1e8 allocates 2.3 GB, `Ok` is refused only afterwards (P); count 2^31-1 and sparse count 2^31-1 end as OverflowException -> FileParsingError (P) | NaN token in JSON: FileParsingError (P) | accessor out of range: FormatException -> FileParsingError (P-ok) | - | OutOfMemoryException is caught as a generic error (R) | **gap**: the JSON in a GLB is never number-mutated (not text to the replay), so no fuzz run reaches `count`; depth 200000: FileParsingError (P-ok, `MaxDepth = 256`) |
| g3mesh (`BinaryG3Reader`, `gSerialization`) | `g3mesh`: bytes, truncation, words in the first 256 bytes | EndOfStream (P-ok, `SerializationRoundTripTests`) | `read_count` bounds counts by the stream length, chunked read for non-seekable streams (R, #1615 class fixed); the `List<int>` / `List<float>` / curve / polygon `Restore` loops are bounded by EOF (R) | NaN -> FileParsingError (P-ok) | `check_buffers` / `check_rebuilt` validate edges and triangles (R) | version 1 / 2 (R) | none | the counts of the arrays after the first 256 bytes (triangles, edges, ref counts) are hit only by the 150 random words; nMeshes (first int) is a loop bound only (R) |
| Polygon meshes (`PolyMeshIO.ReadOBJ`, `ReadPLY`) | `poly-obj`, `poly-ply` blind; no replay target | as OBJ / PLY | as OBJ / PLY | `requireFinite` run | `PolyMeshReport` index check in the fuzz | n/p | none | no replay target |
| Triangle files (`.poly` `.node` `.ele`) | `poly`, `node`, `ele` blind and replay | n/p | n/p | n/p | n/p | `TriangleWriters_AreCultureIndependent` covers the writers | none (fuzz) | n/p |
| Height grids (`HeightGridReader`: ESRI ASCII, XYZ) | `esri`, `xyz` blind and replay: `Ok` bounded by `64 x characters` (R) | n/p | `nodes` bound checked by the fuzz | `Ok` with an infinite height is a failure (fuzz) | - | n/p | none | n/p |
| `PolygonFont2d.ReadFont` | `font` blind | n/p | #1615 fixed (allocation from sizes in the file) | n/p | n/p | - | none | no replay target |

## 3. Writers

Columns: **Round trip** = `read(write(m)) == m`, bit for bit where the format allows; **Culture** = output under de-DE / fr-FR /
ar-SA / tr-TR (probed with positions; normals, colors, UVs not probed); **Non-finite** = a NaN or infinite vertex; **Gap**.

| Writer | Round trip | Culture | Non-finite | Gap |
|---|---|---|---|---|
| OBJ (`OBJWriter`, 1.0.324 class) | bit for bit over `Similarity.All()` (`MeshFormatFramesTests`, `TextWriterRoundTripTests`); normals / UVs with `F8` / `F10` (#1826, PR #1865) | positions bit for bit under 4 cultures (P-ok); the test only checks `FormatDouble` (`FormatDouble_UsesInvariantCulture`) | **WriterError** naming the vertex, nothing written (#1873: `MeshIOUtil.CheckFinite`, `WriterNonFiniteTests` over every format and axis; `StandardMeshWriter` leaves no file) | no writer test under a non-invariant culture; an empty mesh is written `Ok`, then read as GarbageDataError (P) |
| OFF (`OFFWriter`, 1.0.324 class) | not in `MeshFormatFramesTests` (OBJ, PLY, 3MF, g3mesh only); `IOFixesTests` has a decimal-point and a writer-format case, no bit-for-bit round trip | positions bit for bit under 4 cultures (P-ok); `F15` loses digits on .NET Framework (#1826) | **WriterError** naming the vertex, nothing written (#1873: `MeshIOUtil.CheckFinite`, `WriterNonFiniteTests` over every format and axis; `StandardMeshWriter` leaves no file) | no round-trip test over `Similarity.All()` |
| STL ASCII (`STLWriter`, 1.0.324 class) | exact (`STLReaderDoubleTests`, `FormatFixed`) | positions bit for bit under 4 cultures (P-ok) | **WriterError** naming the vertex, nothing written (#1873: `MeshIOUtil.CheckFinite`, `WriterNonFiniteTests` over every format and axis; `StandardMeshWriter` leaves no file) | - |
| STL binary | float32 by format (`Binary_RoundTrip_IsTheFloatRounded...`); a coordinate of 1.2e6 rounds to 0.125 (P) | - | **WriterError** naming the vertex, nothing written (#1873: `MeshIOUtil.CheckFinite`, `WriterNonFiniteTests` over every format and axis; `StandardMeshWriter` leaves no file); a position beyond float range in a float format is refused too | - |
| PLY ASCII / binary (`PLYWriter`) | bit for bit (`MeshFormatFramesTests`, `PLYFormatTests`) | bit for bit under 4 cultures (P-ok) | **WriterError** naming the vertex, nothing written (#1873: `MeshIOUtil.CheckFinite`, `WriterNonFiniteTests` over every format and axis; `StandardMeshWriter` leaves no file); a position beyond float range in a float format is refused too | - |
| XYZ (`XYZWriter`) | `PointCloudIoTests` | bit for bit under 4 cultures (P-ok) | **WriterError** "vertex N is not finite" (P) - the only writer that checks | empty mesh: written `Ok`, read as GarbageDataError (P) |
| 3MF (`ThreeMFWriter`) | bit for bit (`MeshFormatFramesTests`) | bit for bit under 4 cultures (P-ok) | **WriterError** naming the vertex, nothing written (#1873: `MeshIOUtil.CheckFinite`, `WriterNonFiniteTests` over every format and axis; `StandardMeshWriter` leaves no file) | - |
| GLB (`GLTFWriter`) | within float of the model size (`Gltf_RoundTrip_PositionsWithinFloatOfTheModelSize`); float32 by format: z = 0 returns as 0.008 at x = 1.2e6 (P) | positions as float32, same under 4 cultures (P-ok) | **WriterError** naming the vertex, nothing written (#1873: `MeshIOUtil.CheckFinite`, `WriterNonFiniteTests` over every format and axis; `StandardMeshWriter` leaves no file); a position beyond float range in a float format is refused too | (worst case of it) |
| g3mesh (`BinaryG3Writer`) | bit for bit with live ids (`SerializationRoundTripTests`, `MeshFormatFramesTests`) | binary, no culture | **WriterError** naming the vertex, nothing written (#1873: `MeshIOUtil.CheckFinite`, `WriterNonFiniteTests` over every format and axis; `StandardMeshWriter` leaves no file) | - |
| Gaps in vertex ids (deleted vertex) | all formats compact and read back with the same count (P-ok) | - | - | no test that the triangle order and ids after compaction are stable |
| SVG (`SVGWriter`), `HeightGridWriter`, `PolyMeshIO` writers, Triangle writers | `TriangleWriters_AreCultureIndependent`, `PolyMeshIO` round trips | `SVGWriter` sets `InvariantCulture` on the thread and restores it (R) | n/p | not probed |

## 4. Hazards, ranked

Rank = chance a real user hits it x damage. File:line on master 1570c2c4.

| # | Hazard | Where | Failure path (repro bytes) | Class |
|---|---|---|---|---|
| H1 | **FIXED (#1869): OBJ: an unparseable or short `v` line is skipped, every later vertex index shifts**, faces then point at other vertices; status `Ok` | `io/OBJReader.cs:404-418`, catch at `:493`; pinned by `DecimalCommaTests.OBJ_BadValueLaterInLine_SkipsWholeLine` | `v 1,5 0 0 / v 1 0 0 / v 0 1 0 / v 0 0 1 / f 2 3 4 / f 1 2 3` -> V=3, T=1: the face `1 2 3` now uses the old vertices 2 3 4, `f 2 3 4` is dropped; `Ok` (P) | silently wrong mesh |
| H2 | **ASCII STL: `vertex 1 2` reads z = 0 and vertices are grouped by three regardless of facets** | `io/STLReader.cs:275-277` (`tokens.Length > n ? Parse : 0`), `:284` | `vertex 1 2` in the first facet -> `Ok`, V=5, T=4 with other facets regrouped; a facet with 7 vertex lines -> T=2 (P) | silently wrong mesh; fixed in #1908 (#1870) |
| H3 | **Binary STL: the header count is not compared with the file length**, a truncated file is `Ok` | `io/STLReader.cs:185`, `:199-202` (`break` on a short read) | a 4-triangle file cut by 50 or 25 bytes -> `Ok`, T=3; count 2 of 4 -> T=2 (P) | silently wrong mesh (a half-downloaded file); fixed in #1908 (#1870) |
| H4 | **FIXED (#1871): OFF: fewer faces than declared, or a face with an out-of-range index, is only a warning**; counts of vertices are an error, of faces are not; `Peek() > 0` ends the read at a NUL character | `io/OFFReader.cs:91`, `:119`, `:147-151`, `:156` | `OFF 4 4 0` + 4 vertices + 2 faces -> `Ok`, T=2 (P); index 4 of 4 -> that face silently missing (P) | silently wrong mesh |
| H5 | **FIXED (#1871): PLY / OBJ / OFF drop faces with invalid indices and return `Ok`** (warnings only); a failed PLY read leaves the partial mesh in the builder | `io/PLYReader.cs:339`, `io/OBJReader.cs:231-232`, `:247` | PLY `3 0 1 9` with 4 vertices -> `Ok`, T=0 (P); `nv huge` -> FileParsingError but `meshes=1` (P) | silently wrong mesh, inconsistent builder |
| H6 | **GLB: allocation from the accessor `count` and the sparse `count` before the bufferView is checked** | `io/GLTFReader.cs:421`, `:429`, `:432` | one 400-byte GLB with `count: 100000000` allocates 2.3 GB, then is refused; up to `count` = 7e8 (17 GB) the allocation succeeds or throws OutOfMemory (caught as a generic error). Same class as #1615. No fuzz run reaches it (JSON inside a binary container is not number-mutated) | unbounded allocation; fixed in #1906 (#1872) |
| H7 | **Writers accept NaN / infinity**: OBJ, OFF, STL, PLY, 3MF, g3mesh write the value (the default reader then refuses the file); **GLB writes invalid JSON** (`"min":[NaN,...]`) | `io/GLTFWriter.cs:144-146` (`f2s`), other writers: no check; `io/XYZReader.cs` (the XYZ writer) is the model: `WriterError` | `m` with vertex (NaN, 0, 0): `StandardMeshWriter.WriteMesh(...glb)` returns `Ok`, the file cannot be read by any glTF reader (P) | success reported for an unusable file; **fixed (#1873)**: every writer checks before writing (`MeshIOUtil.CheckFinite`), `WriterNonFiniteTests` |
| H8 | **A fuzz blind spot is also a hazard**: the number mutators skip binary containers, run under `InvariantCulture`, and use default options | `tests/.../ReaderFuzzTests.cs:239`, `tools/ReaderFuzzPilot/ReplayMutations.cs:57-58` | H6 was found by a probe, not by the fuzzers | test design |
| H9 | `OBJReader` read `mtllib` files by the name in the OBJ, also `../x` and absolute names, and put pieces of them in warnings | `io/OBJReader.cs` `FindMTLFile` | probed: `mtllib ../other/secret.mtl` and an absolute path were opened, the first token of each line went into a warning (#1884). Fixed in #1892: only files inside the OBJ's directory | read of a file outside the directory, information leak |
| H10 | **STL: a binary file with no control character or double null in its first 500 characters is read as ASCII**, `Ok`, no triangle (#1897; synthetic input only: a real count has a null, floats have bytes below 0x20) | `io/StandardMeshReader.cs:376`, `Util.IsBinaryStream` | `solid` header, count 0x20202020, triangles of bytes >= 0x20 (P) | silently wrong mesh, low; fixed in #1908 (#1897) |
| H11 | **`SimpleQuadMesh.WriteOBJ` never wrote the per-vertex UVs**: it cleared its UV flag when the mesh had its UV buffer, which is the per-vertex buffer (#1868) | `mesh/SimpleQuadMesh.cs` `WriteOBJ` | a mesh with UVs and `bPerVertexUVs` gave no `vt` line and a face without UV indices; found by #1865's review, fixed with `SimpleQuadMeshUvTests` | data lost on write |

Not hazards (probed, behave): culture (the writers and readers of the 9 formats above, with the culture switch of `StandardMeshWriter` / `StandardMeshReader` turned off, under de-DE / ar-SA / tr-TR; `WriterCultureTests`), BOM / CRLF / lone CR in OBJ, OFF, STL ASCII, deep JSON nesting (`MiniJson.MaxDepth`), counts in PLY and OFF headers (no
preallocation), g3mesh counts (`read_count`), the 3MF element limit.

## 5. Issues filed from this audit

Filed with a repro built in the test, no committed files: #1869 (H1, OBJ vertex shift), #1870 (H2 + H3, STL), #1871 (H4 + H5, OFF / PLY / OBJ dropped faces, partial builder), #1872 (H6, GLB allocation), #1873 (H7, writers and non-finite values), #1884 (H9, `mtllib` path, fixed in #1892), #1897 (H10, STL binary detection), #1868 (H11, SimpleQuadMesh UVs). H8 is the fuzz blind spot (step 2); H9 was not probed. Output and default changes of the 1.0.324
classes (STLReader, STLWriter, OBJWriter, OFFWriter) are the owner's decision; the issues propose a fix and name the compatible
variant (a reader option that is off by default, or an error only where today's result is already wrong).

## 6. Proposed tests (step 2, one PR per format, tests only)

Ordered by hazard rank and by how much a test adds over the existing fuzzers:

1. **glTF / GLB** (H6, the biggest fuzz blind spot): a GLB generator in the test; cases: accessor `count` 1e7 / 1e8 / int.MaxValue, sparse
   `count`, `byteOffset` near `long` limits, chunk lengths, `MiniJson` numbers; plus a fuzz mutator that number-mutates the JSON chunk. The
   allocation assertion fails on today's code (file the test with the issue).
2. **Writers, non-finite and culture** (H7; the non-finite theory is `WriterNonFiniteTests`, #1873; the culture round trip is open): one theory over all writers (NaN, +inf, -inf in each coordinate; the result is a `WriterError` or
   a file the reader accepts), and a round-trip theory under de-DE / ar-SA for every text writer including normals, colors, UVs.
3. **STL** (H2, H3): truncated binary file, header count against the file length, short `vertex` lines, regrouped vertices, `Strategy` variants.
4. **OBJ** (H1, H5): the index-shift case, relative indices, `v` with 2 / 3 / 4 / 6 / 7 tokens, `f` with `v//vn` forms and out-of-range
   `vt` / `vn`, line continuation, material file errors.
5. **OFF / PLY** (H4, H5): truncated faces, NUL, big-endian PLY, `double` and `uchar` properties, the partial-mesh builder state after an error.

Each test takes at most 5 s, uses fixed seeds, builds its bytes in the test and writes no file besides a temp directory.
