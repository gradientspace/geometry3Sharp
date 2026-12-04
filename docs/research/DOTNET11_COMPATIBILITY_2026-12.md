# .NET 11 compatibility probe (2026-12-04)

The .NET 11 migration plan is open. This investigation on master `da7678c6` found a difference in an exact-point
approximation and in the inputs of an exact-mesh filter. It does **not** establish that a Boolean result is wrong.
No runtime support, library fix, or CI change is claimed by this note.

Microsoft documents that [.NET 11 BigInteger-to-floating-point conversions are correctly rounded](https://learn.microsoft.com/en-us/dotnet/core/compatibility/core-libraries/11/decimal-biginteger-floating-point-conversions): .NET 10 truncates discarded bits toward zero, while .NET 11 rounds to the nearest representable result, ties to even. The .NET 11 conversion is more accurate for the integer. Microsoft also documents the separate [Math.Round with digits change](https://learn.microsoft.com/en-us/dotnet/core/compatibility/core-libraries/11/math-round-digits).

The owner’s initial preference (2026-12-04) is not to force .NET 11 back to the less accurate conversion solely to make
runtime results identical. The scope of cross-runtime determinism and any implementation change remain to be decided;
the current checks have not been relaxed. A fix must still preserve the documented error bounds, safety of the filters,
and API compatibility.

## Cross-runtime measurement

The **same net10.0 harness assembly** was run serially on Linux x64 under .NET 10.0.15 and .NET 11.0.0. The .NET 11
host used `--roll-forward Major` and reported its runtime as `.NET 11.0.0`. This measures runtime behavior, not a
separately compiled net11.0 library. `DeterminismHarness compare` reported 240 matching traces and six differing traces:

| Trace | Differences | Interpretation |
|---|---:|---|
| `kernel.exactpoint` | 1,250 of 33,522 values | Includes the runtime-dependent `ApproxVector3d` output reproduced below. |
| `ledger.biginteger` | 1,090 of 27,902 values | This ledger records raw `BigInteger` conversions. |
| `probe.bigint-double` | 1,056 of 2,476 values | The observed conversion rule changes from truncation to nearest-even. |
| `probe.cast-range` | 22 of 150 values | Raw out-of-range conversion probe; impact on library results is not established by this measurement. |
| `probe.round-remainder` | 366 of 26,635 values | Raw `Math.Round` with digits changed; impact on individual operations is not established here. |
| `probe.hash-seeded` | 135 of 142 values | By design, seeded hashes differ across processes; this is not evidence of a regression. |

The harness's `probe.bigint-double` classified all 1,238 sampled values under .NET 10 as truncation and all 1,238
under .NET 11 as nearest-even; the two rules differ for 528 sampled values. No conclusion about all possible inputs
follows from that sample.

## Exact-point and plane examples

For `ExactPoint3.Create(11290058456295659, 1, 1, 3)`, both runtimes return `0x432abd7fb7da9b47` for
`ToVector3d().x`. `ApproxVector3d().x` returns that value on .NET 10 and `0x432abd7fb7da9b48` on .NET 11. The
approximation is used by `ExactMeshArrangement` filters; this demonstrates a difference in approximation bits, not by
itself an incorrect Boolean result. The public approximation has a relative-error bound rather than a promise to be the
correctly rounded quotient. In this example the .NET 10 approximation happens to match the correctly rounded quotient, while the .NET 11 approximation differs by one ULP: improving an intermediate conversion does not necessarily improve every subsequent ratio.

An independent review identified a second concrete input with exactly representable triangle coordinates:
`(0,0,0)`, `(2^27+1,0,0)`, `(0,2^27+3,0)`. Its z normal is `2^54+2^29+3`. On .NET 10 both the fixed-width plane
conversion and the `BigInteger` conversion produce `2^54+2^29`; on .NET 11 the fixed-width conversion still produces
that value, while the `BigInteger` conversion produces `2^54+2^29+4`. On the measured build the existing
`ExactPlanesFixedWidthTests.ToDouble_SameAsBigIntegerConversion` fails on .NET 11. The mismatch
invalidates that same-bits assumption; it does not by itself prove a wrong filter decision or Boolean output.

## Reproduction

Build `tools/DeterminismHarness` for net10.0, then run its output with the .NET 10 host and with the .NET 11 host:

```sh
dotnet10 build tools/DeterminismHarness -c Release -f net10.0
dotnet10 tools/DeterminismHarness/bin/Release/net10.0/DeterminismHarness.dll run --serial --out /tmp/trace10
dotnet11 --roll-forward Major tools/DeterminismHarness/bin/Release/net10.0/DeterminismHarness.dll run --serial --out /tmp/trace11
dotnet11 --roll-forward Major tools/DeterminismHarness/bin/Release/net10.0/DeterminismHarness.dll compare /tmp/trace10 /tmp/trace11
```

Here `dotnet10` and `dotnet11` denote hosts with only their respective major runtime installed. `compare` returns a
nonzero status when traces differ, including the seeded hash probe. A net10.0 test assembly can also be run on an
isolated .NET 11 host with `DOTNET_ROLL_FORWARD=Major dotnet11 test ... --no-build`.

For the exact-point example, a small program referencing the library can print the two bit patterns:

```csharp
var p = ExactPoint3.Create(new BigInteger(11290058456295659L), BigInteger.One, BigInteger.One, new BigInteger(3));
Console.WriteLine($"exact:  0x{BitConverter.DoubleToInt64Bits(p.ToVector3d().x):x16}");
Console.WriteLine($"approx: 0x{BitConverter.DoubleToInt64Bits(p.ApproxVector3d().x):x16}");
```

## Tooling and next steps

SDK 11.0.100 built the analyzer project and the `net10.0` and `netstandard2.0` library targets with analyzers enabled.
Stryker.NET 5.0.0's CLI started on .NET 11; this does not establish that a mutation run works. A single-test Coverlet
probe produced a report with zero covered lines under **both** .NET 10 and .NET 11, despite the test passing; the test
host also reported that `/run/user/1000` was missing. Coverage compatibility therefore remains unverified in this
environment. The full test suite and the remaining SDK 11 project builds have not been validated.

Revisit the fixed-width and BigInteger plane paths and their error bounds, and decide which differences in raw runtime
probes and intermediate approximations are acceptable separately from the contract for observable results. Then design
and review the migration and its tests before adding a .NET 11 CI leg. A net11.0 package target remains optional and
requires the benchmark and decision described in the [migration plan](../plans/platform-dotnet-11-migration.md).
