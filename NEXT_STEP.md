# Next step: SELECT COUNT aggregates

## Active track and goal

Follow [FEATURES.md](FEATURES.md): add COUNT(*) and COUNT(column) as a small end-to-end SQL feature Dru can execute through the CLI. Advanced durability is paused in [DURABILITY-ROADMAP.md](DURABILITY-ROADMAP.md); v3 migration/in-place WAL are not prerequisites and must not resume automatically.

## Contract to settle before implementation

- Global aggregates over existing FROM/WHERE input: COUNT(*) counts rows; COUNT(column) counts non-NULL values. Return one non-null int64 result per aggregate, including zero for empty input, with checked overflow.
- Initially require explicit output aliases. Define output ordering/metadata and aggregate-result lineage without inventing a physical record ID.
- Bind column names/types and reject invalid arity, COUNT(), nested aggregates, aggregate/nonaggregate mixtures and aggregates in WHERE/ON before pulling rows. Preserve existing parameter validation and SELECT behavior.
- Define ORDER BY/LIMIT interaction with the single aggregate result using existing binding/budget/lifetime contracts; do not silently rewrite input limits or skip validation.
- Preserve parser/engine independence. Add a real aggregate operator and typed binding, not a CLI-only row-count shortcut.

## Scope and evidence

Deliver parser/AST, engine operator, binder, CLI execution/Explain, statement docs, runnable examples and docs playground Parse/demo-schema Explain parity. Browser endpoints remain non-executing and never open user databases. Test empty/all-NULL/mixed inputs, WHERE, existing joined input semantics, multiple counts, aliases, parameters, errors, resource lifetime, one-frame cache and unchanged database bytes for SELECT. Run focused and full Debug/Release checks.

GROUP BY/HAVING, SUM/AVG/MIN/MAX, aggregate DISTINCT, expression arguments beyond columns, nested/window aggregates and new persisted types are later slices. Keep current storage/recovery guarantees and ordinary-write behavior unchanged. This file selects the next task; COUNT is not implemented by the roadmap change itself.
