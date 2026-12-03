# PEG and packrat parsing

`src/ACM.Curio.Parsing` is a standalone .NET 10 class library for typed **parsing expression grammars (PEGs)** with per-invocation **packrat memoization**. It has no packages or database/CLI dependencies. Its separate NUnit project is `src/ACM.Curio.Parsing.Tests`.

This generic library provides parsing machinery, not database semantics. The separate [SQL grammar library](SQL.md) builds syntax-only CRUD/table-DDL ASTs on it; binding/execution remain future work. No storage formats or database operations change.

## Run the tests

```sh
dotnet restore Curio.slnx
dotnet test src/ACM.Curio.Parsing.Tests --no-restore
dotnet test src/ACM.Curio.Parsing.Tests --no-restore -c Release
# Both parser and database suites:
dotnet test --no-restore
```

The parser suite includes golden cases, expression/string examples, memoization probes, limit/cancellation tests, concurrent independent sessions, and 6,000 seeded grammar/input scenarios compared with an independent non-memoized recognizer. It needs no database, filesystem fixtures, network, or clock.

## Small typed grammar

```csharp
using System.Globalization;
using ACM.Curio.Parsing;

var integer = Peg.Character(char.IsAsciiDigit, "digit")
    .Many(min: 1)
    .Capture()
    .Select(text => int.Parse(text, CultureInfo.InvariantCulture));

var result = integer.Spanned().Parse("123");
if (result.Success)
{
    var number = result.Value.Value; // 123
    var span = result.Value.Span;    // Start=0, Length=3, End=3
}
else
{
    var diagnostic = result.Error; // offset, line, column, expected labels
}
```

Whitespace and lexical conventions are explicit rules, not automatically skipped. PEG can combine lexical and grammatical rules without a standalone tokenizer. Nothing in this generic library reserves SQL keywords or decides persistent identifier/type semantics.

## Primitives and composition

| API | Behavior |
| --- | --- |
| `Peg.Literal(text, ignoreCase: false)` | Exact literal; optional ordinal case-insensitive comparison; returns actual input casing |
| `Peg.Character(predicate, expected)` | Match one UTF-16 code unit; explicit expectation label |
| `Peg.AnyCharacter()` | Any one UTF-16 code unit, including NUL or surrogate units |
| `Peg.Return(value)` | Successful empty match; null semantic values are valid |
| `Peg.Fail<T>(expected)` | Ordinary syntax failure |
| `Peg.End()` | Zero-width end-of-input assertion |
| `Peg.Choice(a, b, ...)` | First successful alternative, in order |
| `a.Then(b)` | Sequence, returning named `(Left, Right)` values |
| `a.Before(b)` / `a.After(b)` | Sequence, retaining the left/right value respectively |
| `a.Select(map)` | Pure semantic transformation |
| `a.Optional()` | `PegOption<T>` distinguishes missing from zero/default/null values |
| `a.Many(min: 0, max: null)` | Greedy, possessive repetition; immutable result list |
| `a.ManyWhile(start, max)` | Predictive repetition; a recognized introducer requires a valid item |
| `a.SeparatedBy(separator, min, max)` | Immutable separated list; a recognized separator requires another item |
| `a.Peek()` | Positive lookahead retaining value but consuming nothing |
| `a.Not(expected)` | Negative lookahead; succeeds with true when a fails, consumes nothing |
| `a.Capture()` | Exact consumed input text, independent of semantic values |
| `a.Spanned()` | Semantic value plus exact start/length span |
| `a.Label(expected)` | Replace expectations on start-position failure; preserve deeper failures |
| `Peg.Rule<T>(name, self => body)` | Define a recursive rule once, without executing it during construction |

`Parse` requires full input. `ParsePrefix` explicitly permits trailing text and reports `Consumed`. Failed results have `Consumed = 0`, a diagnostic, and no accessible Value. A successful result has a Value (possibly null) and no Error. Spans are half-open UTF-16 ranges; the library does not normalize Unicode or validate surrogate pairing.

### Choice is not longest-match or regex backtracking

```csharp
var shortFirst = Peg.Choice(Peg.Literal("a"), Peg.Literal("ab"));
shortFirst.ParsePrefix("ab"); // success: "a", consumed 1
shortFirst.Parse("ab");       // failure: expected end of input at offset 1
```

The successful choice is locally committed; a later EOF/sequence failure does not reopen it. Order longer overlapping alternatives first when appropriate, or put the continuation inside each alternative. A failed entire alternative does retry the next alternative at the original position. Repetition is likewise possessive and does not give characters back to a following parser.

`ManyWhile` probes start at each current position without consuming it, then requires a consuming body. `SeparatedBy` requires consuming items/separators and propagates an item failure after a matched separator, instead of silently terminating. These support useful SQL errors for incomplete introduced clauses/lists. Zero maxima skip child evaluation; finite bounds do not prefetch another item. `PegOption<T>(value)` explicitly constructs a present option, even for null.

### Recursion and expressions

```csharp
var nested = Peg.Rule<int>("nested", self => Peg.Choice(
    Peg.Literal("(").After(self).Before(Peg.Literal(")")).Select(depth => depth + 1),
    Peg.Literal("x").Select(_ => 0)));
var depth = nested.Parse("((x))").Value; // 2
```

Recursion must consume input before revisiting the same rule/offset. Reachable direct/indirect left recursion throws `PegGrammarException`; no seed-growing left-recursion algorithm or static grammar analysis is implemented. Expression grammars should use precedence layers and fold repeated operator/operand tails to obtain left associativity; the tests demonstrate arithmetic precedence.

Every successful repetition iteration must advance, even with a finite positive maximum. Repeating an empty/optional/lookahead rule that succeeds without consuming throws `PegGrammarException`, rather than hanging or silently succeeding. A maximum of zero never invokes the child. Using an unfinished recursive definition also fails explicitly.

## Memoization and semantic actions

Every parser node has object identity. A session caches both successes and failures under **(node instance, input offset)**. Reuse shared rule instances to share work; textually identical independently constructed nodes are not automatically interned. An in-progress memo entry detects left recursion.

`PegStatistics` reports evaluation requests (including cache hits), actual node evaluations, cache hits, and entries. Tables are private to each invocation and are not retained in results or grammar nodes. Failed/cancelled/limited parses cannot poison a later parse. Built grammars can be shared by independent parallel sessions when callbacks are pure/thread-safe.

Character predicates and semantic actions must be pure, and semantic values should be immutable. An action can run on a branch that later fails, and a cached action does not run again at the same offset. Do not mutate shared semantic values, write a database, or attach business side effects to speculative parsing. User callback exceptions propagate; they are not disguised as syntax failures.

Packrat prevents repeated evaluation of the same node/position. It does **not** guarantee linear time or memory for arbitrary semantic actions, repeated suffix scans, captures, list copying, or diagnostics. No benchmark-based performance promise is made here.

## Diagnostics

Failures carry a UTF-16 offset and an immutable, ordinally sorted, deduplicated expectation list. When all ordered alternatives fail, the furthest failure wins; ties merge expectations. Failed speculative alternatives are discarded when another succeeds. Optional/repetition termination failures and successful negative-lookahead probes do not leak into later errors. This is local, compositional error reporting, not a global history of every attempted match or a recovery/cut system.

Lines and columns are one-based; offsets and columns count UTF-16 code units, not graphemes or UTF-8 bytes. CRLF is one newline; lone CR/LF also start a line. A full-input trailing-text failure reports `end of input` at the accepted prefix boundary. Error locations can include EOF. Labels improve lexical errors without replacing useful deeper details.

## Resource limits and failure categories

Default `PegOptions` limits per parse:

| Limit | Default |
| --- | --- |
| Input UTF-16 code units | 65,536 |
| Memo entries, including active entries | 100,000 |
| Node evaluation requests, including hits | 1,000,000 |
| Simultaneously active uncached nodes | 128 |

Limits are inclusive. Input length may be zero; the others must be positive. Configurable depth is restricted to 1..256 to keep recursive execution bounded. Every combinator counts as a node, not just named rules. Limits are independent; an input within the length budget may still exhaust another budget.

- Ordinary mismatch: failed `PegResult<T>`.
- Invalid API arguments/options: argument exceptions.
- Left recursion/nullable repetition/incomplete rule: `PegGrammarException`.
- Resource exhaustion: `PegLimitException` with Kind and Limit.
- Cancellation: `OperationCanceledException`.
- Callback failure: original exception propagated.

Cancellation is checked before parsing and on every evaluation request, including cache hits. It cannot interrupt arbitrary callback code or an individual primitive operation. Entry/work/input limits are not a CLR heap cap, timeout, callback sandbox, or full grammar-size/diagnostic-allocation budget. Use trusted bounded grammars and immutable values; no cache eviction or external spilling is implemented.
