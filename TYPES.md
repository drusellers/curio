# Supported types

Curio typed records support the scalar variants below. [Tables](TABLES.md) enforce declared types and nullability; standalone records remain ordered, schemaless values. See [Storage](STORAGE.md) and [Page anatomy](PAGES.md) for the surrounding layers.

## C# namespace and source layout

Column/value APIs live in `ACM.Curio.Types`, under `src/ACM.Curio/Types/`: `CurioColumnType`, `CurioColumn`, `CurioValue`, `CurioTemporal`, and the shared `CurioValueComparer`. Each scalar variant has a dedicated file such as `Types/CurioValue.Int64.cs`. Partial containers preserve the nested spelling `CurioValue.Int64`, supported variant set, and constructor visibility.

Add `using ACM.Curio.Types;` alongside `using ACM.Curio;` in callers. These types no longer live directly in the root namespace; existing C# callers must update imports and rebuild. Record codecs, table schemas, and record IDs remain in `ACM.Curio`. This source/API organization change does not alter persisted tags, column codes, bytes, or file versions.

## Supported scalar types

| Type | C# value | Meaning and range | Tag | Field bytes including tag |
| --- | --- | --- | --- | --- |
| null | `CurioValue.Null` | Explicit missing value; accepted only by nullable table columns | `00` | 1 |
| int64 | `CurioValue.Int64(long)` | Signed `-9223372036854775808..9223372036854775807` | `01` | 9 |
| text | `CurioValue.Text(string)` | Strict UTF-8; empty text and embedded NUL allowed | `02` | 3 + UTF-8 byte count |
| datetime | `CurioValue.DateTimeValue(DateTime)` | Calendar/wall-clock date-time, years 1..9999, no offset or zone; `Kind.Unspecified` required | `03` | 9 |
| datetimez | `CurioValue.DateTimeZ(DateTimeOffset)` | Instant **plus retained numeric offset**, years 1..9999 in both local and UTC representation | `04` | 11 |
| duration | `CurioValue.Duration(TimeSpan)` | Signed elapsed time, full int64 tick range | `05` | 9 |

All temporal values have **100-nanosecond tick precision**. Tick integers are fixed-width, signed, two's-complement, big-endian. One tick is not a millisecond or Unix timestamp unit.

## Temporal contracts

- **datetime:** stores `DateTime.Ticks` since `0001-01-01T00:00:00`. It uses the proleptic Gregorian calendar with no leap-second representation and does not identify an instant. UTC/local-kind DateTime inputs are rejected, not silently converted or relabelled. DST ambiguity cannot be resolved without a separately specified zone.
- **datetimez:** stores UTC ticks plus signed int16 offset minutes. Offsets range from `-14:00` to `+14:00`, including fractional-hour offsets such as `+05:45`. Original offset is retained; it is **not an IANA zone ID** and carries no future zone/DST rules. Both UTC and offset-adjusted local time must stay in years 1..9999. Value representation equality includes offset; index ordering/equality compares the UTC instant, so different representations can share a key.
- **duration:** stores `TimeSpan.Ticks`, from `-9223372036854775808` to `9223372036854775807`. Negative and sub-microsecond elapsed values round-trip exactly. Calendar-relative months/years/periods are not durations and are not implemented.
- Parsing is invariant and explicit. Invalid dates, leap seconds, implicit local zones, invalid offsets, overflow, and more than seven fractional digits are rejected rather than rounded or inferred from the machine's locale/time zone.

## Text and null contracts

Text length counts **UTF-8 bytes**, not UTF-16 code units. Invalid Unicode/UTF-8 is rejected, not replaced. No normalization occurs: `é` and `e` plus combining accent preserve distinct bytes. Indexes use ordinal UTF-16 ordering, not locale collation.

Null is an explicit value variant, not a CLR null reference. Null strings/arrays/field references are rejected. `text:null` is literal text; empty text differs from null. There are no implicit conversions. Stored null is just a value variant; [relational predicates](QUERIES.md) define explicit three-valued comparison/null semantics without adding a persisted boolean type. The separate [SQL grammar](SQL.md) inspects syntax without scalar binding/execution.

`char(n)` and `varchar(n)` are **deferred**, not aliases accepted by the codec/schema/CLI. Their length units, padding, trimming, and comparison rules have not been selected.

## Record API and limits

```csharp
using ACM.Curio;
using ACM.Curio.Types;

var row = new CurioRecord(CurioValue.Null,
    new CurioValue.Int64(42), new CurioValue.Text("hello 👋"),
    new CurioValue.DateTimeValue(new DateTime(2026, 1, 1)),
    new CurioValue.DateTimeZ(new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.FromHours(1))),
    new CurioValue.Duration(TimeSpan.FromTicks(-1)));
var bytes = CurioRecordCodec.Encode(row);
var decoded = CurioRecordCodec.Decode(bytes);
```

`GetEncodedSize`, `Encode`, and `Decode` validate sizes, tags, temporal ranges, and exact consumption. Encoded bytes and decoded immutable values own their storage. Invalid encodings throw `CurioException`; CLR null arguments throw `ArgumentNullException`.

- Complete encoded rows are limited to **4072 bytes**, including the 7-byte record header. Populated pages may have less insertion/update space.
- One text field alone can hold **4062 UTF-8 bytes**. One row can hold at most **4065 null fields**; table schemas separately limit columns to 64.
- An empty row encodes to 7 bytes, one null to 8, and one empty text to 10. All differ from a raw zero-byte slot or deleted slot.
- Pages remain opaque stores; table APIs validate schemas. Raw/typed slots can coexist in primary.dat, without automatic detection or a typed-slot marker.
- Index keys have a separate **512-byte** single-value record limit, leaving 502 bytes for indexed text; see [Indexes](INDEXES.md).

## CLI

```sh
mise cli ./data/time-demo table create events local:datetime instant:datetimez elapsed:duration
mise cli ./data/time-demo table insert events datetime:2026-01-01T09:00:00.0000001 datetimez:2026-01-01T09:00:00.0000001+01:00 duration:-00:00:00.0000001
mise cli ./data/time-demo table scan events
```

Each value is one argument:

- `null`
- `int64:<signed decimal>` — optional sign; no exponent, separators, whitespace, or decimal point.
- `text:<text>` — quote the whole argument for spaces/metacharacters; `text:` is empty text.
- `datetime:YYYY-MM-DDTHH:mm:ss[.fffffff]` — no zone suffix.
- `datetimez:YYYY-MM-DDTHH:mm:ss[.fffffff]Z` or with an explicit `±HH:mm` suffix.
- `duration:[-][d.]hh:mm:ss[.fffffff]` — invariant TimeSpan constant format, not ISO calendar periods.

Schema type names match scalar names except null, which is a column constraint (`?`). Standalone `record` commands accept the same values. Typed JSON includes explicit `type` and string-valued scalar data to avoid precision loss; null uses JSON null. Date-time output uses seven fractional digits; datetimez includes the retained offset; duration uses invariant `c` formatting.

## Encoding and compatibility

Record version remains **1**, page version **2**, catalog version **1**. Existing int64/text/null bytes are unchanged. New record tags and catalog column codes `3/4/5` are additive; current readers accept older data, while older binaries reject new tags/codes. There is no downgrade/migration tooling. Exact bytes are documented in [Format](FORMAT.md).

Not implemented: char/varchar declarations, booleans, additional integer widths, floating point, decimal, blobs, date-only/time-only, named zones, calendar periods, UUIDs, nested values, coercions, locale collation, or SQL casts/typed temporal literals. SQL integer/string/null syntax is parsed separately without changing these storage encodings.

For another type, explicitly choose representation/range/null behavior, byte layout/tag, CLI syntax, limits, malformed-input rules, and comparison semantics. Add exact-byte, boundary, round-trip, corruption, and persistence tests. Never reassign existing tags or silently reinterpret bytes.
