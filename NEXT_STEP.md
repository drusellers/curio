# Next step: SQL SELECT binding and execution

## Goal

Bind the syntax-only SELECT AST to the existing relational executor and execute read queries against an explicitly opened connection. Keep parsing independent of storage; never reinterpret `sql parse` as execution.

## Contract to settle

- Catalog/table/alias resolution, column ambiguity, qualified references, and wildcard expansion.
- Projection aliases, join scopes, predicate typing/nulls, ORDER BY alias visibility, and LIMIT validation.
- Named typed parameter bindings, exact integer-range checks, missing/unused parameter policy, and no implicit coercion.
- Mapping parsed joins/order/filter/projection/limit to executor plans without unsupported semantic rewrites.
- Read-scope, budget, disposal, source-lineage, and repeated-plan lifetime contracts.
- A separate explicit database CLI execution surface; syntax inspection remains directory-free and read-only.

## Required evidence

- Parser-to-result tests across SELECT features, duplicates/nulls, parameters, temporal types, joins, ordering, and limits.
- Unknown/ambiguous names, duplicate aliases, missing parameters, type/range errors, and unsupported features fail clearly before row execution where possible.
- Source spans in binding diagnostics and observable bound plans.
- One-frame cache, early disposal/error cleanup, no logical writes, existing suites green, and documented examples.

## Deferred

INSERT/UPDATE/DELETE and CREATE/DROP TABLE execution, transactions, optimizer selection, aggregation, additional SQL syntax, external spilling, char/varchar semantics, and incremental index maintenance. Their basic syntax is documented in SQL.md; completed work/evidence belongs in HISTORY.md, not the roadmap.
