# Targeted Mesh Regression Benchmark

A fixed panel for `MeshAlphaWrap`, `MeshRobustRepair`, and `ExactMeshBoolean` through the public `g3cli`. The panel exercises changes in geometry and topology near thresholds, reproduces exact-contact and export cases, and complements the larger [repair](../MeshRepairBenchmark/README.md) and [Boolean](../BooleanComparison/README.md) corpora.

## Procedural panel

| Area | Coverage | Checks |
|---|---|---|
| Wrap | Open sheet, cavities, narrow bores and gaps, thin wall, small separate part, slivers and edge contact | Clean solid, bore and gap probes. |
| Repair | Missing faces, seams, duplicates, winding, degeneracies, T-junctions, non-manifold contacts, cavities and clean inputs | Clean result, component count, signed volume and sampled surface distance to a known reference where defined. |
| Boolean | Disjoint, contained, identical, touching, coplanar, epsilon overlap, thin cut, rescaled, far from the origin and rational intersections | Analytical volume and emptiness, occupancy probes and bounds on box-arrangement cells, Safe Rounding diagnostics and selected binary STL round trips. |
| Import and pipeline | Nested GLB instancing with a reflection, repaired cutter and equivalent Boolean trees | World bounds, orientation, components, volume and sampled geometric agreement. |

Run from the repository root with .NET 10 and Python 3.12:

```sh
dotnet build tools/g3cli/g3cli.csproj -c Release
suite=benchmarks/TargetedMeshRegression
cli="$PWD/tools/g3cli/bin/Release/net10.0/g3cli.dll"
work="$(mktemp -d)"
fixtures="$work/fixtures"
runtime="$(command -v dotnet)"

python -m unittest discover -s "$suite"
python "$suite/generate.py" "$fixtures"
python "$suite/g3_run.py" --dotnet "$runtime" --cli "$cli" --fixtures "$fixtures" --output "$work/baseline"
python "$suite/g3_run.py" --dotnet "$runtime" --cli "$cli" --fixtures "$fixtures" --output "$work/sweep" --only wrap --sweep --timeout 12
```

Use repeated `--case` options to select fixture IDs and repeated `--job CASE CONFIG` options to retry specific wrap configurations. For example, add `--job W02-open-box alpha-D200 --timeout 45` to the sweep command. Exit status identifies runner errors. Read `results.json` for operation refusals, timeouts and discrepancies. `contact_topology` records contact geometry that warrants checking the Boolean-specific diagnostics alongside the general mesh check.

## Fixed external inputs

The [corpus manifest](corpus-sources.json) records the SHA-256, source location and ID of each ABC input. The inputs are fetched at runtime on a GitHub-hosted runner only; `fetch_extended.py` refuses to run elsewhere. The generator is the source of all procedural fixtures.

| Source | Coverage and reference |
|---|---|
| ABC | Six STEP solids with bores, thin plates, fillets, splines, planar controls and small faces. Open Cascade (through CadQuery) tessellates each independently at two resolutions and supplies the B-rep volume reference at runtime. |

The manually dispatched [Targeted ABC mesh benchmark](../../.github/workflows/targeted-mesh-abc.yml) uses CadQuery 2.7.0 on a GitHub-hosted runner. It publishes only JSON result rows as a workflow artifact; ABC fetches, derived meshes and ABC result rows are not committed and are excluded from PR-tier tests. Source attribution and licenses are in the [source ledger](../../docs/sources/tools-and-verification.md#targeted-mesh-regression-benchmark).

## First observations

The [recorded case results](results/baseline.csv) hold the procedural panel only, from the public CLI at library commit `864cd5f98a70781b4c80bb0c214daa2f6b72bbb7`. The commands above reproduce the panel. Timings are observations from one shared Linux machine.

- `B13-far-origin` lost its 0.5-wide X extent on binary STL export and reimport, after the OBJ intersection preserved the expected volume of 0.375.

For the longer checks, retry the timed wrap configurations at 45 seconds with `--job`.
