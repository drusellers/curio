# SQL playground

Edit one SQL statement and inspect its **syntax tree, exact source spans, diagnostics, and packrat statistics** using the same C# parser as `mise cli sql parse`.

> **Syntax only — no database.** Nothing is executed or saved, even INSERT, DELETE, or DROP. A successful parse does not resolve tables, validate types/ranges, bind parameters, or demonstrate a query result. Names in the examples are illustrations, not installed sample tables.

CURIOPLAYGROUND

## Using the playground

Choose an example above or write your own. Parse explicitly with the button or Ctrl+Enter/⌘+Enter. Use “Focus error in editor” to jump to a syntax error, including EOF. Edited input clears stale results; loading another example replaces the editor contents. No SQL is stored in local storage or put in a share URL.

The local docs server receives the SQL text over a same-origin POST and returns an AST or error. No remote service, database connection, or arbitrary file endpoint is involved. Input is limited to 65,536 UTF-16 code units and a 256 KiB UTF-8 body; parser/AST budgets also apply. At most two reads/parses run at once, with a two-second read/parse deadline. A timeout is cooperative between parser steps, not a hard process sandbox. Busy/limit/transport errors are shown separately from syntax diagnostics.

Review [SELECT](SQL-SELECT.md), [INSERT](SQL-INSERT.md), [UPDATE](SQL-UPDATE.md), [DELETE](SQL-DELETE.md), [CREATE TABLE](SQL-CREATE-TABLE.md), or [DROP TABLE](SQL-DROP-TABLE.md). Shared [lexical rules](SQL.md#expressions-and-lexical-rules) and [resource limits](SQL.md#ast-spans-and-limits) define the supported subset.

## Diagnostics and request limits

The internal `POST /api/sql/parse` accepts raw UTF-8 `text/plain` with an Origin matching the current loopback server. Successful responses contain `success`, `ast`, and `statistics`; failures contain `success: false` and a structured `error`. Responses are not cached, and source text is not put into URLs or server logs.

| HTTP status | Meaning |
| --- | --- |
| 200 | Syntax accepted; this is not a successful database operation. |
| 400 | Syntax mismatch (with location/expectations), or invalid UTF-8. |
| 403 | Missing/foreign origin, foreign Host, or cross-site fetch. |
| 408 | Cooperative read/parse deadline expired. |
| 413 | Request byte/UTF-16 size limit exceeded. |
| 415 | Unsupported content type. |
| 422 | Parser work/memo/depth or AST budget exceeded. |
| 429 | Both read/parse slots are busy. |

A disconnected browser cancels work where possible and releases its slot; it need not receive a response. There is no queue, database API, telemetry service, or arbitrary filesystem access behind this endpoint.

AST spans and error columns count UTF-16 units, not graphemes or UTF-8 bytes. “Requests” counts parser-node evaluation requests, not HTTP requests; memo hits avoid repeating node work. These are parsing statistics, not query costs or execution timings.

Without JavaScript, use `mise cli sql parse "SELECT id FROM people"`. The statement reference pages need no JavaScript. Browser requests are same-origin only; the server does not enable CORS. The new parser endpoint does not change the executable table/query CLI or its ownership rules.
