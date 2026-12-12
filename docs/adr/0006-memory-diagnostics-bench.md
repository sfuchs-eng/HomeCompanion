# ADR-0006: MCP Memory Diagnostics Bench

**Date:** 2026-12-12

## Context

HomeCompanion memory usage can grow over time. Manual `dotnet-dump` collection and SSH/SCP transfer are slow and difficult to correlate with application startup and uptime.

The diagnostics pipeline needs:

- lightweight current process and GC metrics;
- managed heap object counts and retained bytes;
- startup and 48-hour baseline snapshots;
- on-demand present snapshots;
- authenticated access through the existing production MCP endpoint.

## Decision

Add a public `IMcpMemoryDiagnosticsService` contract in `HomeCompanion.Core.Mcp` and implement it in the local server project.

The local implementation:

- captures lightweight process/GC status without forcing garbage collection;
- captures startup and 48-hour managed heap dumps with `dotnet-dump`;
- parses `dumpheap -stat` into ordered type/count/byte entries;
- persists snapshot summaries and raw dumps under the configured storage directory;
- serializes snapshot captures so dumps do not overlap.

The MCP endpoint exposes tools for present status, snapshot listing, snapshot retrieval, present capture, and raw dump metadata. Authenticated routes serve raw dump and summary payloads.

## Alternatives considered

- **Reflection-only object counting:** rejected because it cannot cover unmanaged/runtime objects or retained references.
- **MCP base64 dump transfer:** rejected because full dumps are large and JSON-RPC payloads are unsuitable for bulk transfer.
- **Frequent heap dumps:** rejected because dump collection pauses process work and causes disk growth.
- **dotnet-gcdump as the only format:** deferred. It is useful for managed-only heap comparisons, but does not replace full core dump analysis.
- **Public-process-shell implementation:** rejected. Local process discovery and dump tooling remain in the private host project behind the public diagnostics contract.

## Consequences

- Dump collection can temporarily pause or slow the production process.
- Raw dumps and heap summaries remain sensitive and require the MCP bearer token.
- Startup and 48-hour captures provide comparable baselines; on-demand captures add diagnostics without SSH/SCP.
- A failed dump can still preserve the current process/GC status.

## Guardrails

- Raw dump operations use UTC timestamps and `TimeProvider`.
- No forced GC collection is used for lightweight status capture.
- The public/server project depends on an abstraction, not local shell or process APIs.
- Snapshot capture is serialized and bounded by the configured capture timeout.
