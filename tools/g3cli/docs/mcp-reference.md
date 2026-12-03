# g3cli MCP Server Reference

`g3cli mcp` exposes every `g3cli` subcommand as a Model Context Protocol (MCP) tool over `stdio` using newline-delimited JSON-RPC 2.0.

---

## Protocol & Tool Schema

- **Transport:** `stdio` (newline-delimited JSON-RPC 2.0; diagnostic logs go to `stderr`).
- **Supported protocol versions:** `2025-06-18`, `2025-03-26`, `2024-11-05`.
- **Tool definitions & annotations:** Generated from the exact same parameter definitions as the CLI. Parameter names use `snake_case` with typed JSON schemas (`inputSchema`), and every tool emits MCP `2025-06-18` `annotations` (`readOnlyHint`, `destructiveHint`, `idempotentHint`, `openWorldHint: false`). Pure inspection tools (`measure`, `query2d`, `fidelity`, `quality`, `deviation`, `thickness`, `fit`, `geodesic`, `solid_boolean_diagnose`, `sheet_extend_diagnose`) carry `readOnlyHint: true` and `destructiveHint: false` for safe client auto-approval.
- **Tool results:** Every response returns the JSON result payload both in `structuredContent` and as formatted text. `isError` is `true` whenever `code != "ok"` (including `policy_refused` and `cancelled`).
- **Default agent policy:** `solid_boolean` defaults to `policy: "strict_agent"` over MCP (failing closed before writing output with `code: "policy_refused"` and structured `remediations[]` on `empty_after_rounding`, `solid_not_clean`, `thin_components_kept > 0`, or `inputs_with_winding_outside_zero_one`).
- **Timeouts & cancellation:** Start the server with `g3cli mcp --timeout-ms <ms>` for a cooperative limit on every call, and pass `timeout_ms` on `solid_boolean`, `solid_boolean_diagnose`, `wrap`, `passage_wrap`, `sheet_extend`, and `sheet_extend_diagnose` for a shorter one: the shorter of the two wins, and `timeout_ms: 0` adds no extra limit (a client cannot switch the operator's limit off). Cooperative mid-computation cancellation runs inside `SolidBooleanPipeline` (`solid_boolean` / `solid_boolean_diagnose`), `MeshAlphaWrap` (`wrap`), and `PassageWrap` (`passage_wrap`), while `sheet_extend` / `sheet_extend_diagnose` check the limit between steps only (file reads, before and after the extension, before the write) and do not stop a running extension; other tools do not declare `timeout_ms` or inspect the token.
- **Server arguments:** `g3cli mcp` accepts only `--timeout-ms <ms>` (or `--timeout-ms=<ms>`, given once). Any other argument is refused with `invalid_arguments` (exit `2`) before the server starts; older versions ignored extra arguments. Expired calls return `code: "cancelled"` (`isError: true`) cleanly without wedging subsequent requests.
- **File paths:** Relative paths resolve against the MCP server process's working directory.
- **Concurrency:** Requests are processed serially one after another. Long-running operations (such as solidification repairs or very large booleans) block subsequent calls until finished (or cancelled by `timeout_ms` on `solid_boolean` / `solid_boolean_diagnose` / `wrap` / `passage_wrap`).

---

## Client Setup

Build `g3cli` in Release first:

```bash
dotnet build tools/g3cli -c Release
```

### Claude Code

```bash
claude mcp add g3 -- dotnet /path/to/geometry3Sharp/tools/g3cli/bin/Release/net10.0/g3cli.dll mcp --timeout-ms 60000
```

### Generic JSON Client Config (`mcpServers`)

```json
{
  "mcpServers": {
    "g3": {
      "command": "dotnet",
      "args": ["/path/to/geometry3Sharp/tools/g3cli/bin/Release/net10.0/g3cli.dll", "mcp", "--timeout-ms", "60000"]
    }
  }
}
```

---

## Raw JSON-RPC Example

```bash
printf '%s\n' \
  '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}' \
  '{"jsonrpc":"2.0","method":"notifications/initialized"}' \
  '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"solid_boolean_diagnose","arguments":{"a":"a.stl","b":"b.stl","op":"union"}}}' \
  '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"solid_boolean","arguments":{"a":"a.stl","b":"b.stl","output":"u.stl","op":"union","verification":"standard"}}}' \
  | dotnet tools/g3cli/bin/Release/net10.0/g3cli.dll mcp --timeout-ms 60000
```

---

## Agent Workflow Tips

- **Diagnose first, then apply explicit remediations:** Call `solid_boolean_diagnose` (`readOnlyHint: true`) before running `solid_boolean`. On any refusal (`operation_failed`, `policy_refused`), inspect `remediations[]`: each item provides `action_id`, `risk`, `requires_intent_confirmation`, and a `parameter_delta` whose keys are `solid_boolean` arguments, with the full new values for the call made (see [Mesh Commands](mesh-commands.md#solid_boolean--solid_boolean_diagnose) for `input_roles` with 3+ inputs). For refused cutting sheets (`sheet_reason: "rim_inside_workpiece"`), inspect with `sheet_extend_diagnose` (`readOnlyHint: true`) and extend via `sheet_extend` or `sheet_extension: "stated_sheets"`.
- **Inline geometry where supported:** `mesh2d` accepts inline `--geometry` JSON, `polygon2d` accepts `--subject-geojson` / `--pattern-geojson` / `--return-geojson`, `slope` accepts `--toes-geojson`, `dgm_tin` accepts `--breaklines-geojson`, `passage_wrap` accepts inline `--pins` JSON, and `query3d` accepts inline JSON arrays for rays and points—avoiding temporary files for small inputs.
- **Always check `code` and `warnings`:** Commands such as `quad --pure-quads` (fallback to quad-dominant), `wrap` (`point_limit_reached`), and `slope` (`no_daylight`) return `code: "ok"` with diagnostic flags and warnings rather than failing.
- **Volume & moment gradients of a boolean:** the `boolean` tool takes `"volume_gradient": "grad.json"` (or `.csv`), or `"moments_gradient": "moments.json"` (with optional `"se3_pivot": "x,y,z"`) for volumetric moments ($V, M_1, M_2$, center of mass, inertia tensor) and per-mesh $SE(3)$ rigid-body pullbacks ([Mesh Commands](mesh-commands.md#volumetric-moments--se3-gradients---moments-gradient---se3-pivot)).
- **Skip expensive exact self-intersection scans when not needed:** Pass `"self_intersections": false` (`--no-self-intersections`) on `measure` for quick topology checks on very large meshes.

See the command references for full parameter and response details:
- [Mesh Commands](mesh-commands.md)
- [Analysis & Query Commands](analysis-commands.md)
- [2D, Terrain & Lattice Commands](2d-and-terrain.md)
