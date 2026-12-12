# SQL playground

Edit one SQL statement and inspect its **syntax tree, source spans, diagnostics, and packrat statistics** using the same C# parser as `mise cli sql parse`. **Explain SELECT** also shows the real binder's operator plan and result columns against a built-in demo schema—the same plan shape as CLI `--explain`.

> **No query execution or user-database access.** Parse checks syntax only, even for INSERT, DELETE, or DROP. Explain binds supported SELECT, including inner/left joins, against fixed empty demo tables; it never reads result rows. A plan is not evidence that a query ran, and parsing success is not proof of semantic validity. SQL text is not persisted.

CURIOPLAYGROUND

## Using the playground

Choose an example above or write your own. **Parse SQL** (Ctrl+Enter/⌘+Enter) inspects syntax without resolving names or types. Its default output is an expandable **Statement structure** tree with readable clause labels and excerpts from your SQL, not a JSON dump. Source spans and the complete serialized AST remain in the collapsed **Raw AST JSON** disclosure; parser counters are tucked into **Parser diagnostics**. **Explain SELECT** binds names/types and shows the operator tree, result columns (including nullability), and expandable JSON with the same `{ plan, columns }` shape as CLI `--explain`. The operator tree starts expanded; click an operator's disclosure (or focus it with Tab and press Enter/Space) to hide or show its inputs. Branch connectors preserve join input order, and descriptions wrap rather than requiring horizontal scrolling. Leaf scans have no disclosure. Raw Plan JSON remains available underneath.

Parser counters remain parsing statistics, not query costs, row estimates, or execution timings.

Use “Focus error in editor” to jump to a syntax error or select a binding-error span, including EOF. Edited input clears stale ASTs/plans/errors and cancels pending work; late responses cannot replace newer results. Loading another example replaces the editor contents. No SQL is stored in local storage or put in a share URL. The default single-table SELECT example explains filtering, output-alias ordering, and a literal limit; the left-join example also binds, while the parameterized example requires values that this playground does not accept.

### Demo schema

The collapsible schema panel is generated from the same definitions the server binds against:

| Table | Columns |
| --- | --- |
| `people` | `id int64 NOT NULL`, `score int64 NULL`, `name text NULL` |
| `items` | `owner int64 NOT NULL`, `item text NOT NULL` |
| `events` | `id int64 NOT NULL`, `description text NULL`, `local datetime NULL`, `instant datetimez NULL`, `elapsed duration NULL` |

These are empty illustrative tables, not your database. Each Explain request creates an isolated temporary catalog using these fixed definitions, invokes `SqlSelectBinder.Bind` and `Explain()` without `Execute()`, disposes the connection, and removes the directory on success, binding failure, or cancellation. Query text is never written to the catalog. Temporary filesystem paths are replaced with `<demo>` in plans. Filesystem I/O is synchronous with cooperative cancellation checks between stages, not a hard real-time sandbox; process crashes can leave temporary directories.

Projection/wildcards/literals, INNER/LEFT joins, WHERE, ORDER BY, and literal LIMIT are explainable. Aliases, name/range/type checks, duplicate output-name rules, and predicate/null semantics match [SELECT execution](SQL-SELECT.md#single-table-execution). Ambiguous columns, duplicate source/output aliases, invalid ON scope, and non-SELECT statements return clear binding errors; nothing is silently ignored or executed. The [C# binder and CLI support typed parameters](SQL-SELECT.md#typed-parameter-bindings), but this playground accepts SQL text only: referenced parameters report missing bindings. Adding browser parameter inputs is separate work. No sample rows or fabricated query results are shown. The separate [CLI INSERT](SQL-INSERT.md), [CLI UPDATE](SQL-UPDATE.md), [CLI DELETE](SQL-DELETE.md), [CLI CREATE TABLE](SQL-CREATE-TABLE.md), and [CLI DROP TABLE](SQL-DROP-TABLE.md) commands can write only to an explicitly named database; this site's Parse/Explain routes still never execute mutations, and demo Explain rejects mutations before creating a demo catalog.

## Diagnostics and request limits

The local docs server accepts raw UTF-8 `text/plain` at `POST /api/sql/parse` and `POST /api/sql/explain`, with an Origin matching its own loopback listener. Parse success contains `success`, `ast`, and `statistics`. Explain success additionally contains `schema: "demo"` and `explanation: { plan, columns }`. Binding failures include `kind: "binding"`, UTF-16 `offset`/`length`, and one-based `line`/`column`; a valid AST remains available. Syntax failures include expectations but no AST/plan.

Both endpoints share a two-slot admission limit with no queue, a two-second cooperative body-read/parse/bind deadline, a 256 KiB UTF-8 request limit, and a 65,536 UTF-16-unit input limit. Parser/AST and binder/engine budgets also apply. Responses are not cached; source text is not put into URLs or server logs. Same-origin checks, Host/port validation, no CORS, and the playground's restrictive CSP apply to both operations. `GET /assets/sql-demo-schema.json` serves only fixed schema metadata, never a database selector.

| HTTP status | Meaning |
| --- | --- |
| 200 | Syntax accepted, or demo SELECT bound—not a query execution. |
| 400 | Syntax mismatch (with location/expectations), or invalid UTF-8. |
| 403 | Missing/foreign origin, foreign Host, or cross-site fetch. |
| 408 | Cooperative request deadline expired. |
| 413 | Request byte/UTF-16 size limit exceeded. |
| 415 | Unsupported content type. |
| 422 | Binding error, unsupported explain feature, or parser/AST resource limit. |
| 429 | Both shared playground slots are busy. |
| 503 | Isolated demo catalog unavailable; no host filesystem details are returned. |

A disconnected browser cancels work where possible and releases its slot; it need not receive a response. There is no SQL execution endpoint, user-database connection/path argument, telemetry service, or arbitrary filesystem access. Normal page browsing, schema metadata retrieval, and Parse do not create a demo catalog.

AST spans and error columns count UTF-16 units, not graphemes or UTF-8 bytes. “Requests” counts parser-node evaluations, not HTTP requests; memo hits avoid repeating node work.

Without JavaScript, use `mise cli sql parse "SELECT id FROM people"`; CLI Explain is `<directory> sql execute "SELECT id FROM people" --explain` against a database you explicitly open. Statement reference pages need no JavaScript. Review [SELECT](SQL-SELECT.md), [INSERT](SQL-INSERT.md), [UPDATE](SQL-UPDATE.md), [DELETE](SQL-DELETE.md), [CREATE TABLE](SQL-CREATE-TABLE.md), [DROP TABLE](SQL-DROP-TABLE.md), shared [lexical rules](SQL.md#expressions-and-lexical-rules), and [resource limits](SQL.md#ast-spans-and-limits).
