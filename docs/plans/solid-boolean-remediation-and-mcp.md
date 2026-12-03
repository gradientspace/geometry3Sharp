# Plan: Agent-Native Remediation Contracts in `SolidBooleanPipeline` + `g3cli` / MCP (Phase 1 — 5A–5C)

- **Umbrella study:** [EXACT_BOOLEAN_NEXT_PHASE_2026-11.md](../research/EXACT_BOOLEAN_NEXT_PHASE_2026-11.md) (Area 5)
- **Kind:** Phase 1 — ready to start (no pre-implementation spike needed)
- **Tier:** M (pure C# pipeline diagnostics/contracts + `tools/g3cli` CLI/MCP adapter; zero exact-kernel changes)
- **Plan status:** Stage 5A + 5B merged (#1923: `SolidBooleanPipeline` hygiene, `Diagnose()`, typed `SolidBooleanRemediation` contract); Stage 5C (`g3cli` / MCP `solid_boolean`, `solid_boolean_diagnose`, `sheet_extend`, `sheet_extend_diagnose`, MCP `2025-06-18` tool annotations, `strict_agent` default on MCP, `--timeout-ms` / `timeout_ms`) PR open (2026-11-30, Berlin).

## Current state

- `SolidBooleanPipeline` (`mesh_ops/SolidBooleanPipeline.cs`) has rich refusal/reporting primitives (`PipelineStatus`, `SolidBooleanResultKind`, `Route`, `InputsWithWindingOutsideZeroOne`, `RoundingRemoved`, `Verification`) and `MeshSheetExtension` (`mesh_ops/MeshSheetExtension.cs`) already implements a non-mutating `Diagnose()` with 3D witnesses and first-order volume uncertainty `U`.
- **Gap 1 (corrected 2026-11-29):** `g3cli mcp` already exposes about 30 commands as tools (checked with `tools/list`: `measure`, `repair`, `boolean`, `resolve`, `remesh`, `simplify`, `uv`, `convert`, `wrap`, `geodesic`, `tetmesh`, `quad`, …, 30 in all) and negotiates protocol `2025-06-18` (`McpServer.ProtocolVersions`). The real gap is narrower: **`SolidBooleanPipeline` and `MeshSheetExtension` are not exposed** (the `boolean` tool is the raw `ExactMeshBoolean` command), and the tools carry no `annotations`.
- **Gap 2:** `SolidBooleanPipeline` has no fast pre-flight `Diagnose()`, no structured per-input openness/orientation metrics (`Audit F5`), `Report.Clean` is exactly `NotCleanReason == ""` (`Audit F7`; decided 2026-11-29: unchanged), `ConfigureBoolean` can accidentally switch off `SafeRounding` / `CountInsideOutCells` (`Audit F6`), and refusals/warnings return human prose strings rather than typed, machine-actionable remediation descriptors.
- **Gap 3:** `tools/g3cli/McpServer.cs` runs serially over stdio without a `timeout_ms` cancellation guard, emits no tool `annotations` (`readOnlyHint`, `idempotentHint`; the protocol version `2025-06-18` itself is already negotiated), and lacks a hard fail-closed policy gate for MCP agents (which otherwise ignore soft advisory warnings inside `code: "ok"` responses).

## Since this plan was written

- **`SheetExtension` (#1753, merged 2026-11-29):** `SolidBooleanPipeline.SheetExtension` (`SheetExtensionModes`, default `Off`; report: `SheetExtensions`, `SheetExtensionMilliseconds`) continues the rim of a refused sheet up to the workpiece with `MeshSheetExtension`. It is a pipeline option that the `solid_boolean` tool must expose (see the parameter list below).
- **`Verification` v2 (PR #1760, open, about to merge):** `SolidBooleanPipeline.VerificationModes` gets `ExactQuantities`, `TopologyPreservation`, `InputIntentGuard` and the preset `Standard` (= `NoInventedSurface | RoundingVolume | ExactQuantities | TopologyPreservation`). **Stage 5C:** once #1760 merges, the CLI `verification` option must expose them as `exact_quantities`, `topology_preservation`, `input_intent_guard` and `standard` (the names are checked against #1760's enum; there is no enum value called `strict`, and `strict_agent` is the separate MCP policy below), next to the existing `none`, `no_invented_surface`, `rounding_volume`. The `solid_boolean` parameter list below shows the old value set.
- **Draft #1763 `ThickenOpenSheet`:** a further option for open sheets, not merged; the tool surface follows what is merged when 5C starts.
- **A `sheet_extend` tool exposes the parked #1704** (a frame-dependent outer-edge test in the sheet-extension path): exposing it publishes that behaviour to agents, so #1704 is decided first or the tool states the limit in its refusal text.
- **Decided by the owner 2026-11-29 (#1774):** **F7:** `Report.Clean` stays exactly `NotCleanReason == ""` (it is not rewritten to be false on every failed run; a failed run is read from `Status` and the typed remediations). **F6:** lock only `CountInsideOutCells = !AllowInsideOutInputs` after `ConfigureBoolean`; `SafeRounding` stays configurable. **Coordinate-magnitude refusal:** applies only where the later path provably fails, not as a blanket range check (see Stage 5A). Nothing in Stage 5A is waiting for an owner decision any more; the rest of 5A (`Diagnose()`, the typed contract) is additive.

## Goal

1. **Layer 1 (`mesh_ops/SolidBooleanPipeline.cs`, pure C#, zero JSON/MCP deps):** Fix the Audit F5 contract wart and apply the decided F6 lock (F7 is closed by the owner's decision: `Clean` stays as it is), add fast $O(V+T)$ `Diagnose()` + `SolidBooleanInputDiagnosis`, and emit deterministic, strongly-typed `SolidBooleanRemediation` options useful equally to CAD UI dialogs, batch C# pipelines, and AI agents.
2. **Layer 2 (`tools/g3cli/`):** Expose `solid_boolean`, `sheet_extend`, and read-only `solid_boolean_diagnose` / `sheet_extend_diagnose` tools in CLI and MCP, with `policy: "strict_agent"` (default on MCP, opt-in on CLI), `timeout_ms` cancellation, and MCP `2025-06-18` tool annotations.

## Scope

- **Stage 5A (Pipeline hygiene + `Diagnose()`):**
  - `mesh_ops/SolidBooleanPipeline.cs`:
    - **Decided 2026-11-29 (owner), F7:** `Report.Clean` stays exactly `NotCleanReason == ""`; it is not changed to be `false` whenever `Status != PipelineStatus.Success`. The failed-run state is carried by `Status`, `Report.Remediations` and `Report.InputDiagnostics` (Audit F7 is closed by this decision).
    - **Decided 2026-11-29 (owner), F6:** lock only `CountInsideOutCells = !AllowInsideOutInputs` after `ConfigureBoolean`; `SafeRounding` stays configurable (not locked to `true`).
    - **Decided 2026-11-29 (owner): the refusal applies only where the later path provably fails.** Validate exact coordinate magnitudes upfront as `InvalidInput` with vertex witness (coordinate-magnitude refusal) only for the inputs where the later path provably fails (the `MeshRoundingRepair` range `|x| == 0 || 2^-200 <= |x| <= 2^200`, no subnormals, is the starting point; the PR proves, per condition, that the run would fail, and does not refuse inputs that succeed today).
    - Add `SolidBooleanInputDiagnosis` and non-mutating `SolidBooleanPipeline.Diagnose()` ($O(V+T)$ welded-edge scan: openness, boundary edge/loop count, boundary length ratio, orientation flips, signed volume, thickness, 3D `WitnessPoint`).
- **Stage 5B (Typed `SolidBooleanRemediation` contract):**
  - `mesh_ops/SolidBooleanPipeline.cs`: add `RemediationRiskClass` (`GeometryPreserving`, `BoundedGeometryChange`, `IntentDependent`, `InspectOnly`) and `SolidBooleanRemediation` (`ActionId`, `Risk`, `RequiresIntentConfirmation`, `TargetInput`, `ParameterDelta`, `Assumption`, `Metrics`, `HasWitnessPoint`, `WitnessPoint`), populated deterministically on every refusal and every actionable warning (`InputsWithWindingOutsideZeroOne`, `EmptyAfterRounding`, `SolidWithContacts`, reduction `StopReason != TargetReached`).
- **Stage 5C (`g3cli` + MCP tools & hardening):**
  - `tools/g3cli/SolidBooleanCommand.cs` (new): `solid_boolean`, `solid_boolean_diagnose`, `sheet_extend`, `sheet_extend_diagnose` (shared core implementation, `--diagnose-only` flag in CLI, separate read-only tools in MCP so `readOnlyHint: true` enables auto-approval).
  - `tools/g3cli/McpServer.cs`: emit MCP `2025-06-18` tool `annotations` (`readOnlyHint`, `destructiveHint`, `idempotentHint`, `openWorldHint: false`), server-level `--timeout-ms` default + per-tool `timeout_ms` wired to `CancellationTokenSource`, and updated `initialize` instructions.
  - `tools/g3cli/docs/mesh-commands.md`, `tools/g3cli/docs/mcp-reference.md`.
- **Tests:**
  - `tests/geometry3Sharp.Tests/SolidBooleanRemediationTests.cs` (covers every status/warning mapping, `Diagnose()` accuracy & invariance, `ParameterDelta` schema parity test verifying every emitted key maps to a real pipeline/CLI parameter, determinism, reuse).
  - `tests/g3cli.Tests/G3CliSolidBooleanMcpTests.cs` (JSON-RPC end-to-end tests: diagnose → refuse → explicit retry → verified `Solid`; `strict_agent` blocking on `EmptyAfterRounding` & winding-2 cavity; `timeout_ms` clean cancellation; `tools/list` annotations).

## Non-goals

- **No silent "auto-magic" healing or automatic intent guessing** (`InputRepair = Refuse`, `Orientation = Refuse`, `AllowInsideOutInputs = false` stay the defaults).
- No JSON/MCP dependencies inside `mesh_ops/`.
- No stateful in-memory `ExactMesh` handle server in `g3cli mcp` (stays stateless file-based).
- No changes to `ExactMeshArrangement` / `ExactMeshBoolean` exact arithmetic.

## Interface

- `SolidBooleanPipeline`:
  - `public bool Diagnose()` (populates `Report.InputDiagnostics`, `Report.Remediations`, sets `Status` without running the boolean or modifying inputs)
  - `SolidBooleanReport.InputDiagnostics` (`List<SolidBooleanInputDiagnosis>`)
  - `SolidBooleanReport.Remediations` (`List<SolidBooleanRemediation>`)
- `g3cli` / MCP tools:
  - `solid_boolean`: `a`, `b`, `more`, `output`, `op` (`union|intersection|difference`), `input_roles`, `policy` (`default|strict_agent`), `verification` (`none|no_invented_surface|rounding_volume|standard`), `timeout_ms`, `max_pieces`, plus 1-to-1 `SolidBooleanPipeline` parameters matching `ParameterDelta` keys (`input_repair`, `orientation`, `allow_inside_out_inputs`, `input_grid`, `automatic_steps`, `min_thickness`, `thin_inputs`, `separate_self_contacts`, `target_triangle_count`, `target_fraction`, `max_deviation`, `pair_contacts_mode`, `sheet_extension` (`SheetExtension`, #1753)).
  - `solid_boolean_diagnose` (`readOnlyHint: true`): same input args without `output`; runs `Diagnose()` only.
  - `sheet_extend` & `sheet_extend_diagnose` (`readOnlyHint: true`): wraps `MeshSheetExtension.Compute()` / `Diagnose()`, returning `runs[]`, `u_relative_to_workpiece`, `max_depth_relative`, `witness_point`, `status`.
- **`strict_agent` policy contract:** returns `code: "policy_refused"` and MCP `isError: true` (with structured `remediations[]`) whenever `ResultKind` is `EmptyAfterRounding` or `SolidNotClean`, `ThinComponentsKept > 0`, or `InputsWithWindingOutsideZeroOne` is non-empty.

## Look before you build

1. Library: `mesh_ops/SolidBooleanPipeline.cs`, `mesh_ops/MeshSheetExtension.cs`, `tools/g3cli/McpServer.cs`, `tools/g3cli/Commands.cs`, `tools/g3cli/CommandSpec.cs`.
2. Audit & prior art: [SOLID_BOOLEAN_PIPELINE_AUDIT_2026-11.md](../research/SOLID_BOOLEAN_PIPELINE_AUDIT_2026-11.md) (F1–F7), [SHEET_EXTENSION.md](../design/SHEET_EXTENSION.md), [EXACT_BOOLEAN_NEXT_PHASE_2026-11.md](../research/EXACT_BOOLEAN_NEXT_PHASE_2026-11.md) §2.

## Steps (one PR, clean commits per stage 5A / 5B / 5C)

1. **5A:** Fix Audit F5, apply the decided F6 lock (only `CountInsideOutCells`) and keep `Clean` as decided for F7 (see "Since this plan was written"), and implement `SolidBooleanInputDiagnosis` + `Diagnose()`; verify existing `SolidBooleanPipelineTests` stay green (update any test that previously asserted `Clean == true` on a failed run, with explicit note).
2. **5B:** Implement `SolidBooleanRemediation` emission table across all statuses/warnings, with a reflection/schema parity test guaranteeing every `ParameterDelta` key is a valid pipeline/CLI option.
3. **5C:** Implement `SolidBooleanCommand.cs` (`solid_boolean`, `solid_boolean_diagnose`, `sheet_extend`, `sheet_extend_diagnose`), MCP `2025-06-18` annotations, `timeout_ms` cancellation, and `strict_agent` policy.
4. Add unit, invariance, determinism, reuse, and JSON-RPC end-to-end tests; update `tools/g3cli/docs/` and run `python3 tools/check_docs.py`.

## Acceptance

- Every `PipelineStatus != Success` yields at least one structured `SolidBooleanRemediation` (or explicit `InspectOnly` witness) with no prose parsing needed; `Report.Clean` is unchanged (decided F7: exactly `NotCleanReason == ""`).
- `Diagnose()` runs in `< 20 ms` on a 100k-triangle procedural mesh and correctly classifies closed, open-hole, open-sheet, flipped, inside-out, and out-of-range inputs across `Similarity.All()`.
- End-to-end MCP JSON-RPC tests verify: (a) open cutting sheet refused → `sheet_extend_diagnose` returns `u_relative` → `sheet_extend` → `solid_boolean` succeeds; (b) outward cavity wall blocked by `strict_agent` → `orient_by_nesting` remediation produces exact hollow volume; (c) `timeout_ms` cleanly returns `code: "cancelled"` without wedging subsequent MCP requests.
- `python3 tools/check_docs.py`, full local CI, `dotnet pack` API validation, and independent review green.

## Sources and licences

Internal `SolidBooleanPipeline`, `MeshSheetExtension`, `g3cli`; MCP 2025-06-18 specification; no external code ports.

## Budget and stop rule

1–2 M sessions (or split 5A+5B library PR and 5C `g3cli`/MCP PR if diff exceeds one-pass review size). Never weaken `Refuse` defaults to make a test pass.
