# SQL and user-facing features roadmap

**Active track.** Build things Dru can try through SQL and the CLI on the existing supported v2 engine. Advanced durability is not a prerequisite: its complete resume plan lives in [DURABILITY-ROADMAP.md](DURABILITY-ROADMAP.md). [NEXT_STEP.md](NEXT_STEP.md) selects exactly one current feature slice; the ordering below is a proposal, not permission to implement everything at once.

Everything listed here is future work, not supported syntax. Completed capabilities/evidence belong in statement references and [HISTORY.md](HISTORY.md), not this roadmap.

## 1. First slice — COUNT

Make SELECT useful for answering questions about data:

- COUNT(*) and COUNT(column), with explicit aliases, existing FROM/WHERE binding and typed int64 results.
- COUNT(*) counts input rows; COUNT(column) ignores NULL; an empty global aggregate returns one row containing zero.
- Define aggregate binding/type/nullability, mixed aggregate/nonaggregate rejection, overflow and aggregate-result lineage before coding. Do not invent a physical row ID for an aggregate result.
- Explain the aggregate operator; add CLI examples and docs playground Parse/demo-schema Explain support without browser execution or user-database access.
- Keep GROUP BY/HAVING, aggregate DISTINCT, nested aggregates and window functions out of this first slice.

This is the recommended starting feature, not an already implemented function.

## 2. More useful summaries

- SUM, MIN and MAX, with explicit input/result types, NULL/empty-input semantics and overflow behavior.
- GROUP BY, bounded group state, deterministic output contract and grouped-column binding rules.
- HAVING after grouping; distinguish it from WHERE before grouping.
- AVG only after choosing a compatible result-type/precision contract: the engine currently has no general floating-point/decimal scalar. Do not silently truncate averages or invent a persisted type.

## 3. Everyday expressions and filtering

- Arithmetic expressions, precedence, NULL propagation, type rules and division/overflow behavior.
- IN, BETWEEN and LIKE, with explicit three-valued semantics and escape/case rules.
- Small scalar-function slices such as COALESCE, text length/casing and temporal helpers; validate function names/arity/types at bind time.
- SELECT DISTINCT with bounded state, existing value-comparison semantics and explicit lineage/output-order rules.

## 4. Composing queries

- UNION ALL, then UNION with explicit result type/name compatibility and bounded duplicate handling.
- Uncorrelated subqueries, then EXISTS/correlation only when their execution/binding budgets are understood.
- Common table expressions after reusable query-source binding exists.
- Additional join kinds when explicitly scoped; keep plans and NULL semantics observable.

## 5. Making SQL nicer to use

- An interactive SQL CLI/REPL: multiline input, readable tables, useful errors and explicit database/transaction state.
- Script/file execution and batch boundaries with clear stop-on-error, transaction and partial-effect policies. Do not silently change ordinary writes into transactions.
- Better sample datasets and runnable CLI walkthroughs for each feature.
- Expand docs playground examples and Explain as syntax ships. Real browser query execution would require a separately approved isolated execution/security contract; it is not included by default.

## 6. Schema/index features to scope separately

- SQL CREATE/DROP INDEX over existing engine APIs, followed by explicit unique/composite-index contracts.
- PRIMARY KEY/UNIQUE/CHECK/DEFAULT and later foreign keys, with whole-batch validation and explicit failure/transaction behavior.
- ALTER TABLE and schema changes only with format/compatibility and existing-data validation contracts.
- char(n)/varchar(n) remain **Dru-deferred candidates**, not aliases or approved implementation work. Decide length units, padding/truncation, Unicode, encoding and migration before adopting them.

## Definition of a feature slice

Deliver a vertical slice: syntax/AST → engine operator → binder → CLI execution/Explain → tests → statement documentation/examples. Preserve parser/engine independence and deterministic bounded execution. Include invalid/unsupported syntax, empty/NULL/boundary cases, resource lifetime and unchanged-data evidence for read-only queries. Run relevant checks and the full suite when practical.

Keep existing storage/recovery guarantees and limitations honest. Fix a concrete correctness issue if a feature exposes one, but do not resume v3 migration, in-place WAL, Windows durability or hardware certification merely because they remain on the parked roadmap.
