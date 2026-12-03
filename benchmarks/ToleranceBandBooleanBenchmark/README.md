# ToleranceBandBoolean Dual Benchmark

Measures `ToleranceBandBoolean` (`mesh_ops/ToleranceBandBoolean.cs`) in both input modes against:
- a single **nominal exact Boolean** (`ExactMeshPartition` on the nominal shapes alone, reporting `Caller / Nominal` and `Mitered / Nominal` overhead ratios),
- **200× exact Monte Carlo** (`ExactMeshBoolean` / `ExactMeshPartition`, 100 uniform + 100 extreme corners), and
- **true analytic `[V_min, V_max]`** (reporting `CertifiedWidth / TrueRangeWidth` tightness).

Three procedural CAD assemblies are benchmarked:
1. **`SuiteA_(AUB)\C`**: Box $A$, 24-gon Cylinder $B$, Box $C$ ($\tau = 0.12$). Analytic range via monotone worst-case realizations $(A^- \cup B^-) \setminus C^+$ and $(A^+ \cup B^+) \setminus C^-$.
2. **`SuiteB_(A\B)U(B&C)`**: 3 overlapping Boxes with mixed-polarity repeated operand $B$ ($\tau = 0.15$). Analytic range via exact 3D coordinate-slab summation for both free surface-profile variations and coupled 6-face axis-aligned box extrema ($2^6 = 64$ multilinear corners), comparing Supervaluation vs. Kleene $K_3$.
3. **`SuiteC_PegInHole`**: Transition-fit interference `(P ∩ H) \ B` with Box housing ($\tau_H = 0.05$), 32-gon Bore ($\tau_B = 0.10$), and 32-gon Peg ($\tau_P = 0.10$). Analytic range via closed-form regular 32-gon annular prism formula.

## Command

```bash
dotnet run --project benchmarks/ToleranceBandBooleanBenchmark -c Release -m:1 -p:BuildInParallel=false --disable-build-servers
```

## Measured Baseline (Pre-`#2080`)

Recorded on the shared 2-vCPU Linux VM (`net10.0`, Release, median of 5 runs for nominal & caller-supplied envelopes, median of 3 runs for end-to-end mitered offset, single warmup run excluded):

| Suite | Nominal Exact Partition | Caller-Supplied (vs. nom) | End-to-End Mitered (`FromNominal`, pre-`#2080`, vs. nom) | 200× Exact MC | Speedup vs. 200× MC (Caller / Miter) | Analytic Tightness (`Cert / True`) | Violations (C / M) |
|---|---:|---:|---:|---:|---:|---:|---:|
| `SuiteA_(AUB)\C` | 89.5 ms | 304.0 ms (`3.4×` nom, 240 tris) | 4780.0 ms (`53.4×` nom, `off=4283`, `part=563`, 2062 tris) | 8648.0 ms | 28.4× / 1.81× | **1.0000×** | 0 / 0 |
| `SuiteB_(A\B)U(B&C)` | 16.0 ms | 43.6 ms (`2.7×` nom, 72 tris) | 776.0 ms (`48.5×` nom, `off=683`, `part=87`, 720 tris) | 2096.5 ms | 48.1× / 2.70× | **1.0000×** (`K3=1.3285×`) | 0 / 0 |
| `SuiteC_PegInHole` | 44.2 ms | 228.7 ms (`5.2×` nom, 536 tris) | 14486.0 ms (`328.0×` nom, `off=12765`, `part=1466`, 4688 tris) | 11056.4 ms | 48.3× / 0.76× | **1.0000×** | 0 / 0 |

- Certified vs. analytic vs. 200× MC volume intervals (`RoundingClean = True` on all runs, `0 / 600` violations):
  - `SuiteA`: Analytic `[360.0975, 488.4818]` | Caller & Miter `[360.0975, 488.4818]` (`1.0000×`) | 200× MC `[368.7321, 477.5389]`
  - `SuiteB`: Analytic SurfaceProfile `[568.8030, 708.0570]` & 6-FaceBox `[568.8030, 708.0570]` | Supervaluation `[568.8030, 708.0570]` (`1.0000×`) | Kleene $K_3$ `1.3285×` (`width=185.0010` vs. `139.2540`) | 200× MC `[587.1000, 686.7000]`
  - `SuiteC`: Analytic `[0.0000, 56.9178]` | Caller & Miter `[0.0000, 56.9178]` (`1.0000×`) | 200× MC `[0.0000, 56.9178]`
- See [docs/design/TOLERANCE_BAND_BOOLEAN.md](../../docs/design/TOLERANCE_BAND_BOOLEAN.md) for the `#2080` triangle-bloat breakdown and re-run baseline plan.
