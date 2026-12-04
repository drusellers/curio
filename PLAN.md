# Implementation roadmap

## Active direction — SQL and user-facing features

[FEATURES.md](FEATURES.md) is the active roadmap: ship small vertical slices of SQL syntax, execution, CLI usability and examples Dru can try. The recommended first slice is COUNT(*) / COUNT(column); [NEXT_STEP.md](NEXT_STEP.md) defines its implementation contract. Listed syntax is future work until its slice ships.

## Paused direction — Durability and storage evolution

[DURABILITY-ROADMAP.md](DURABILITY-ROADMAP.md) preserves the exact slotted-v3 conversion/preflight resume point, adoption/recovery work, in-place WAL, platform evidence and certification backlog. It links all existing tested contracts and historical evidence. This track is paused, not discarded or completed; it is **not a gate for feature development**.

Existing v2 storage, bounded transaction recovery and their documented limitations remain the supported baseline. Candidate v3/registry formats remain inactive. Fix concrete correctness regressions, but do not automatically resume advanced storage work after a feature finishes.

## Other deferred engine optimization

- Optimize duplicate-key ancestry/path discovery and add safe index free-page reuse.
- Formal occupancy/min-fill bounds and external-sort bulk-build improvements.
- Hash/index-assisted joins, external spilling and top-N/order-aware optimization with visible plans, budgets and resource lifetime.
- Planner selection and performance benchmarks with observable read/write costs.

User-visible unique/composite indexes and SQL/schema extensions are candidates in FEATURES.md; integrity/recovery-specific evaluation is retained in DURABILITY-ROADMAP.md. Neither backlog is permission for opportunistic scope expansion.

## Scope and roadmap maintenance

Exactly one active task belongs in NEXT_STEP.md. Both track roadmaps contain future work only; record completed behavior in reference guides and decisions/evidence in HISTORY.md. Explicit direction from Dru changes tracks; do not silently return to a paused track.

Replication, sharding, distributed operation, cost-based production optimization, broad SQL compatibility and compatibility with other database formats remain outside near-term scope. char/varchar remain explicitly deferred candidates until separately scoped.
