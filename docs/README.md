# Documentation Hub

Welcome to the documentation for **geometry3Sharp** (`HarmenGrosseDeters/geometry3Sharp`). Use the sections below to jump straight to the right page for your task.

---

## For Library Users

| Document | Purpose |
|---|---|
| [../README.md](../README.md) | Overview, quickstart, build targets, file formats, and feature summary |
| [OPERATIONS.md](OPERATIONS.md) | Master task-to-class index linking all topic guides and compiled examples |
| [guides/getting-started.md](guides/getting-started.md) | Project file (`geometry3Sharp_netstandard.csproj`), targets, `g3` vs. `gs`, `DMesh3` conventions |
| [examples/](examples/) | Compiled, test-verified C# examples (`DocExamplesTests.cs`) for the main operations |
| [UPSTREAM_CHANGES.md](UPSTREAM_CHANGES.md) | Categorized behavioral changes and bug fixes compared to upstream `geometry3Sharp 1.0.324` |
| [guides/upstream-history-and-tutorials.md](guides/upstream-history-and-tutorials.md) | Original Gradientspace tutorials, Unity interop (`G3_USING_UNITY`), and upstream credits |
| [../addons/geometry3Sharp.Clipper2/README.md](../addons/geometry3Sharp.Clipper2/README.md) | Optional `geometry3Sharp.Clipper2` package for robust 2D polygon booleans, offsets, and Minkowski sums |

## For CLI & MCP Users

| Document | Purpose |
|---|---|
| [../tools/g3cli/README.md](../tools/g3cli/README.md) | Headless CLI (`g3cli`) entry guide, JSON/exit codes, and domain command docs (`tools/g3cli/docs/`) |
| [../tools/g3cli/docs/mcp-reference.md](../tools/g3cli/docs/mcp-reference.md) | MCP server (`g3cli mcp`) stdio protocol, client configuration, and agent workflow tips |

## For Contributors & Coding Agents

| Document | Purpose |
|---|---|
| [../CLAUDE.md](../CLAUDE.md) | Binding project rules, doc routing, local CI commands, test time limits, and review/merge gates |
| [../AGENTS.md](../AGENTS.md) | Compact summary of rules and restricted / clean-room areas for all coding agents |
| [AGENT_WORKFLOW.md](AGENT_WORKFLOW.md) | Tiered workflow (S/M/L), task briefs, independent review, and cost controls |
| [REVIEW_CHECKLIST.md](REVIEW_CHECKLIST.md) | Fault-class review checklist and diff triggers (`tools/review_triggers.py`) |
| [qa/README.md](qa/README.md) | Modular QA strategy, test tiers, mutation testing, coverage, fuzzing, and local SDK setup ([QA.md](QA.md)) |
| [ROBUSTNESS_SWEEP.md](ROBUSTNESS_SWEEP.md) | Upstream robustness sweep findings (linked to `RobustnessSweepTests`) |
| [sources/README.md](sources/README.md) | Domain catalogs of academic papers and permissive third-party sources ([SOURCES.md](SOURCES.md)) |
| [../tools/README.md](../tools/README.md) | Index of analyzers, predicate compiler, fuzzers, verification pilots, and CI scripts |
| [../benchmarks/README.md](../benchmarks/README.md) | Index of all performance, quality, and acceptance benchmarks |

## Architecture, Performance, Research & Archive

| Directory / Document | Purpose |
|---|---|
| [design/README.md](design/README.md) | Categorized catalog of algorithm specifications, error-bound derivations, and design studies |
| [perf/README.md](perf/README.md) | Measured performance analyses, profiling reports, and scaling studies |
| [research/README.md](research/README.md) | Prior-art surveys, comparative studies (e.g. Geogram, plane-based kernels), and research reports |
| [ISSUE_CASE_FINDINGS.md](ISSUE_CASE_FINDINGS.md) | Hard cases reproduced from external geometry-library issue trackers |
| [archive/README.md](archive/README.md) | Historical records including English translations of the October 2026 upstream audit and predicate inventory |

## Planning & Status

| Document | Purpose |
|---|---|
| [OPEN_TOPICS.md](OPEN_TOPICS.md) | Single-board overview of all currently open items, owner decisions, and documented limits |
| [ROADMAP.md](ROADMAP.md) | Project direction, milestones, active work index, and session coordination rules |
| [roadmap/](roadmap/) | Detailed domain roadmaps (`exact-boolean`, `alpha-wrap-and-repair`, `meshing2d`, `terrain`, `parameterization-geodesics`, `platform`, `research`, `sources-surveys`, `hotspots`, `history`) |
