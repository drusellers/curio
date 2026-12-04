# SQL command reference

Curio parses a small SQL dialect using PEG/packrat. This reference separates each command's synopsis, clauses, output AST, examples, diagnostics, and compatibility notes, with shared lexical/resource rules below.

> **Parsing versus execution.** `sql parse` and the playground's Parse button only inspect syntax; parsing DROP TABLE never drops anything. The playground's Explain SELECT button binds against a fixed demo schema without executing the query. A separate `<directory> sql execute "..."` command now executes the [SELECT subset](SQL-SELECT.md#single-table-execution), with catalog/name/type/range checks. Typed named parameters are supported by the C# binder and CLI; INNER/LEFT joins and ORDER BY/LIMIT are also bound; INSERT VALUES executes only through the separate explicit `<directory> sql insert "..."` write surface with full prevalidation and non-transactional failure reporting. UPDATE executes through `<directory> sql update "..."`, with bounded target capture, whole-batch preflight, simultaneous assignments, and non-transactional effects reporting; unfiltered CLI execution requires `--all`. DELETE uses `<directory> sql delete "..."`, with bounded ID capture/preflight and the same explicit no-WHERE `--all` CLI guard and non-transactional effects reporting. CREATE TABLE executes only through `<directory> sql create "..."`, with full schema validation, SQL-nullable defaults, IF NOT EXISTS no-op semantics, and non-transactional catalog/heap effects reporting. DROP TABLE executes only through `<directory> sql drop "..."`, with identity checks, owned-file preflight, versioned ID retirement, stale-handle invalidation, and non-transactional effects reporting. Parse/docs routes never execute DDL.

[Open the SQL playground](SQL-PLAYGROUND.md) to edit examples, inspect ASTs and parser statistics, and locate errors. No user database is opened. INSERT/DELETE/DROP can be parsed but cannot be explained or executed there.

The explicit database `sql transaction` batch route wraps up to 64 write statements in a bounded isolated working copy with a whole-file redo commit decision. It does not add BEGIN/COMMIT/ROLLBACK grammar or make ordinary routes implicitly transactional. See [transaction and recovery limits](TRANSACTIONS.md).

## Supported statements

| Command | Reference and purpose |
| --- | --- |
| [SELECT](SQL-SELECT.md) | Read-query syntax: sources, inner/left joins, filtering, projection, ordering, and limits. |
| [INSERT](SQL-INSERT.md) | Optional target columns and one or more VALUES rows; explicit prevalidated non-transactional execution. |
| [UPDATE](SQL-UPDATE.md) | Simultaneous original-row assignments and optional WHERE; explicit bounded non-transactional execution. |
| [DELETE](SQL-DELETE.md) | One target table and optional WHERE; explicit bounded non-transactional deletion. |
| [CREATE TABLE](SQL-CREATE-TABLE.md) | Explicit schema creation; ordered types, nullable-by-default columns, and validated IF NOT EXISTS. |
| [DROP TABLE](SQL-DROP-TABLE.md) | Explicit identity-bound retirement/owned-file removal, with optional IF EXISTS. |

Each page documents only Curio's implemented grammar, not PostgreSQL feature parity. Syntax notation uses brackets for optional parts, braces for alternatives, and ellipses for repetition. Examples in SQL code blocks are single parseable statements; synopses are notation, not executable samples.

## Inspect syntax without a database

```sh
mise cli sql parse "SELECT id, name FROM people WHERE id = @id"
mise cli sql parse "INSERT INTO people (id, name) VALUES (1, 'Dru'), (2, @name)"
mise cli sql parse "UPDATE people SET name = @name WHERE id = @id"
mise cli sql parse "DELETE FROM people WHERE id = @id"
mise cli sql parse "CREATE TABLE people (id BIGINT NOT NULL, name TEXT NULL)"
mise cli sql parse "DROP TABLE IF EXISTS people"
```

Direct use is `curio sql parse "..."`. Quote one statement as one argument; there is no directory argument. Success prints `{ ast, statistics }` JSON. Polymorphic AST nodes have a `kind` discriminator; enum values are strings and integer spellings remain strings for precision. Syntax/resource/usage errors return 2 without partial JSON. Cancellation returns 1. Help is `mise cli sql --help`.

The [browser playground](SQL-PLAYGROUND.md) calls the same parser via a loopback, same-origin, bounded POST endpoint. Parse returns an AST or diagnostics; a separate Explain SELECT request uses the real binder to produce a demo-schema plan and result columns, never rows. The reference pages need no JavaScript.

## Expressions and lexical rules

Scalar expressions are unquoted column references, integer/string/NULL literals, and named `@identifier` parameters. Column paths have at most two parts (`alias.column`). The parser does not choose scalar types for parameters or resolve names.

### Integers and strings

Integer tokens are contiguous signed decimal spellings, including optional `+`/`-` and leading zeros. They retain their exact text, including out-of-int64 values, up to 128 digits. Floats, exponents, hex, arithmetic, and whitespace between sign/digits are unsupported. LIMIT uses unsigned decimal or a named parameter instead. Range/type conversion is deferred to binding.

Strings use single quotes and doubled-quote escaping (`'Dru''s'`). Backslash is literal, not an escape introducer. Strings can include newlines and valid surrogate pairs, but reject NUL and unpaired surrogate units. Comment punctuation and semicolons inside strings are ordinary content. No casts or typed temporal-literal syntax is implemented; typed temporal parameters can be supplied through the [SELECT binder/CLI](SQL-SELECT.md#typed-parameter-bindings).

NULL is a scalar syntax node, not a conversion or evaluated truth value. TRUE/FALSE are predicate constants only, not SELECT/VALUES scalar items or persisted boolean types.

### Predicates

Precedence is comparisons / IS [NOT] NULL, then NOT, then AND, then OR. Parentheses group predicates; AND/OR associate left. Comparison spellings are `=`, `!=`, `<>`, `<`, `<=`, `>`, `>=`; `!=` and `<>` map to the same AST operator. Null tests preserve negation separately.

No predicate is evaluated while parsing. See [relational null/comparison semantics](QUERIES.md#expressions-and-nulls) for the existing executor contract. Chained comparisons, bare scalar truth tests, IN/LIKE/BETWEEN, functions/arithmetic, subqueries, CASE, aggregates, and set operations are unsupported.

### Identifiers, keywords, and parameters

Keywords compare ordinally ignoring case. Identifiers preserve spelling and are 1..64 ASCII letters/digits/underscores, starting with a letter/underscore. The dialect reserves its structural/type words and common unsupported clause words, not the entire SQL-standard keyword catalog. Quoted identifiers and schema-qualified tables are unsupported; persistent naming rules are unchanged.

Named parameters use `@name`, with the same lexical identifier shape but permitting reserved words such as `@select`. Positional `?`/`$1` and `:name` forms are unsupported. Values/types are not supplied by the parser or playground. For SELECT, INSERT, UPDATE, and DELETE, the binder/CLI accepts up to 64 immutable typed values under bare case-insensitive names. Repeated references are allowed; duplicate supplied names and missing/unused bindings fail before row execution. See [typed parameter bindings](SQL-SELECT.md#typed-parameter-bindings).

### Whitespace, comments, and statement boundaries

Unicode whitespace separates tokens. `--` comments continue to CR/LF/EOF. `/* ... */` comments are non-nested and must close. Comment bodies are ignored UTF-16 code units, not decoded string values. Comments can separate tokens without changing node text.

One optional trailing semicolon is accepted, then trivia only. Empty input, multiple statements, and extra semicolons are rejected. This is not a script/batch parser or broad SQL compatibility.

## Grammar outline

```text
statement   <- trivia (select / insert / update / delete / create / drop) ';'? EOF
select      <- SELECT selectItem (',' selectItem)* FROM tableRef join* where? order? limit?
selectItem  <- '*' / identifier '.' '*' / scalar alias?
tableRef    <- identifier alias?
alias       <- AS identifier / identifier
join        <- (JOIN / INNER JOIN / LEFT OUTER? JOIN) tableRef ON predicate
where       <- WHERE predicate
order       <- ORDER BY orderTerm (',' orderTerm)*
orderTerm   <- column (ASC / DESC)? (NULLS (FIRST / LAST))?
limit       <- LIMIT (unsignedInteger / parameter)
insert      <- INSERT INTO identifier ('(' identifiers ')')? VALUES row (',' row)*
row         <- '(' scalar (',' scalar)* ')'
update      <- UPDATE identifier SET assignment (',' assignment)* where?
assignment  <- identifier '=' scalar
delete      <- DELETE FROM identifier where?
create      <- CREATE TABLE (IF NOT EXISTS)? identifier '(' columnDef (',' columnDef)* ')'
columnDef   <- identifier type (NULL / NOT NULL)?
drop        <- DROP TABLE (IF EXISTS)? identifier
predicate   <- conjunction (OR conjunction)*
conjunction <- unary (AND unary)*
unary       <- NOT* ( '(' predicate ')' / TRUE / FALSE / scalar IS NOT? NULL / scalar comparison scalar )
```

This outline omits lexical boundaries and finite caps. SQL uses predictive repetition and required post-separator items: once an introducer or comma is recognized, its missing body is a failure rather than an absent clause. Incomplete `WHERE id =` or `VALUES (1,` reports the missing content at EOF. The underlying [PEG rules](PARSING.md) describe ordered choice and diagnostic composition precisely.

## AST, spans, and limits

`src/ACM.Curio.Sql` references only the generic parser and BCL, not the database engine. Its separate NUnit project is `src/ACM.Curio.Sql.Tests`.

```csharp
using ACM.Curio.Sql;
var result = SqlParser.Parse("SELECT id FROM people WHERE id = @id");
if (result.Success)
{
    SqlStatement statement = result.Value;
    var select = (SqlSelectStatement)statement;
    // Immutable source-only AST; no connection or catalog references.
}
else
{
    var diagnostic = result.Error;
}
```

Every node has a half-open UTF-16 span. Surrounding trivia is excluded; statements include an optional semicolon, and groups/rows include their delimiters. Composite spans include inter-token comments. Identifier/parameter-name spans are separate from their expressions. Diagnostics have one-based line/column; offsets/columns count UTF-16 code units, not graphemes/UTF-8 bytes. CRLF is one newline, as are lone CR/LF.

| Grammar cap | Maximum |
| --- | --- |
| Projection items, column names/definitions, assignments, VALUES per row, INSERT rows, ORDER terms | 64 each |
| Joins | 8 |
| Operands per AND/OR layer | 32 |
| Consecutive NOTs | 8 |
| Integer digits | 128 |
| Identifier/parameter-name characters | 64 |

Exceeding lexical/list caps is a syntax failure. Independent limits can reject combinations below those individual maxima.

SQL's default PEG budgets are 65,536 input units, 200,000 memo entries, 2,000,000 evaluation requests, and 256 active uncached nodes. Callers can supply `PegOptions`. An iterative post-parse walk caps ASTs at 4,096 node occurrences and depth 64 (`SqlSyntaxLimitException`); PEG exhaustion throws `PegLimitException`. Cancellation applies to both stages. PEG depth counts combinators, not parentheses, so valid deep syntax may exhaust it before AST depth. These budgets are not a heap cap or timeout.

The compiled grammar is shared; sessions are independent. The playground additionally limits UTF-8 request bytes, active requests, and elapsed cooperative work; see [its operating contract](SQL-PLAYGROUND.md#using-the-playground).

## Testing and compatibility

```sh
dotnet test src/ACM.Curio.Sql.Tests --no-restore
dotnet test --no-restore -c Release
```

The suites cover statement families, ASTs/spans, malformed/unsupported syntax, limits, culture/Unicode/comments, generated prefixes, concurrent sessions, and syntax-only CLI/browser isolation. Statement-page SQL examples and playground examples are checked against the parser to avoid documentation drift.

These pages use PostgreSQL-style reference organization as a quality goal, not a compatibility promise. See each command's Compatibility section. For comparison, the [PostgreSQL SQL command reference](https://www.postgresql.org/docs/current/sql-commands.html) describes PostgreSQL itself, not Curio. Constraints and richer SQL extensions remain future work in [the roadmap](PLAN.md).
