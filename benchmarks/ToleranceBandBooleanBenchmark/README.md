# ToleranceBandBoolean Dual Benchmark

Measures `ToleranceBandBoolean` (`mesh_ops/ToleranceBandBoolean.cs`) in both input modes against:
- a single **nominal exact Boolean** (`ExactMeshPartition` on the nominal shapes alone, reporting `Caller / Nominal` and `Mitered / Nominal` overhead ratios),
- **200× exact Monte Carlo** (`ExactMeshBoolean` / `ExactMeshPartition`, 100 uniform + 100 extreme corners), and
- **reference `[V_min, V_max]` ranges** (reporting `CertifiedWidth / RefRangeWidth` tightness for both Caller-supplied and conservative `9/8`-padded `FromNominal` modes; exits non-zero on any volume violation or unclean rounding).

Three procedural CAD assemblies are benchmarked:
1. **`SuiteA_(AUB)\C`**: Box $A$, 24-gon Cylinder $B$, Box $C$ ($\tau = 0.12$). Because the expression is monotone (`+A, +B, -C`), the reference range is computed by evaluating pairwise exact Booleans directly on the extreme explicit envelopes $(A^- \cup B^-) \setminus C^+$ and $(A^+ \cup B^+) \setminus C^-$ (`1.0000×` for Caller verifies equivalence to pairwise exact Booleans on the same envelopes by construction, not an independent closed-form formula).
2. **`SuiteB_(A\B)U(B&C)`**: 3 overlapping Boxes with mixed-polarity repeated operand $B$ ($\tau = 0.15$). Independent analytic range via exact 3D coordinate-slab summation for both free surface-profile variations and coupled 6-face axis-aligned box extrema ($2^6 = 64$ multilinear corners), comparing Supervaluation vs. Kleene $K_3$.
3. **`SuiteC_PegInHole`**: Transition-fit interference `(P ∩ H) \ B` with Box housing ($\tau_H = 0.05$), 32-gon Bore ($\tau_B = 0.10$), and 32-gon Peg ($\tau_P = 0.10$). Independent closed-form analytic range via regular 32-gon annular prism formula.

## Command

```bash
dotnet run --project benchmarks/ToleranceBandBooleanBenchmark -c Release -m:1 -p:BuildInParallel=false --disable-build-servers
```

## Measured Baseline (Pre-`#2080`, with Conservative `9/8` `FromNominal` Padding)

Recorded on the 2-vCPU Linux VM (`net10.0`, Release, median of 5 runs for nominal & caller-supplied envelopes, median of 3 runs for end-to-end mitered offset, single warmup run excluded):

| Suite | Nominal Exact Partition | Caller-Supplied (vs. nom) | End-to-End Mitered (`FromNominal` 9/8, pre-`#2080`, vs. nom) | 200× Exact MC | Speedup vs. 200× MC (Caller / Miter) | Tightness (Caller / Miter) | Violations (C / M) |
|---|---:|---:|---:|---:|---:|---:|---:|
| `SuiteA_(AUB)\C` | 25.5 ms | 62.4 ms (`2.4×` nom, 240 tris) | 1234.5 ms (`48.3×` nom, `off=1055`, `part=197`, 2192 tris) | 1604.0 ms | 25.7× / 1.30× | **1.0000×** / 1.1255× | 0 / 0 |
| `SuiteB_(A\B)U(B&C)` | 2.4 ms | 6.7 ms (`2.8×` nom, 72 tris) | 224.0 ms (`91.8×` nom, `off=195`, `part=16`, 720 tris) | 500.5 ms | 74.2× / 2.23× | **1.0000×** / 1.1251× (`K3=1.3285×`) | 0 / 0 |
| `SuiteC_PegInHole` | 11.9 ms | 61.4 ms (`5.2×` nom, 536 tris) | 2235.4 ms (`188.2×` nom, `off=2030`, `part=205`, 4532 tris) | 2404.4 ms | 39.1× / 1.08× | **1.0000×** / 1.1679× | 0 / 0 |

- Certified vs. reference vs. 200× MC volume intervals (`RoundingClean = True` on all runs, `0 / 600` violations, exit code `0`):
  - `SuiteA`: ExtremeEnv `[360.0975, 488.4818]` | Caller `[360.0975, 488.4818]` (`1.0000×`) | Miter(9/8) `[352.7481, 497.2393]` (`1.1255×`) | 200× MC `[368.7321, 477.5389]`
  - `SuiteB`: Analytic SurfaceProfile `[568.8030, 708.0570]` & 6-FaceBox `[568.8030, 708.0570]` | Caller SV `[568.8030, 708.0570]` (`1.0000×`) | Miter(9/8) `[560.7370, 717.4139]` (`1.1251×`) | Kleene $K_3$ `1.3285×` | 200× MC `[587.1000, 686.7000]`
  - `SuiteC`: Analytic `[0.0000, 56.9178]` | Caller `[0.0000, 56.9178]` (`1.0000×`) | Miter(9/8) `[0.0000, 66.4727]` (`1.1679×`) | 200× MC `[0.0000, 56.9178]`
- See [docs/design/TOLERANCE_BAND_BOOLEAN.md](../../docs/design/TOLERANCE_BAND_BOOLEAN.md) for the conservative `9/8` padding rationale and `#2080` follow-up context.
