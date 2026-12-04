# File-incarnation registry and adoption authority

Roadmap status: advanced durability work is **paused and preserved** in [DURABILITY-ROADMAP.md](DURABILITY-ROADMAP.md). [FEATURES.md](FEATURES.md) is the active SQL/user-facing track. The contracts and implementation boundaries below remain unchanged.

## Status: metadata foundation, not activation

Internal codecs now implement and test **CURREG01 registry**, **CURTXN03 metadata adoption decision**, **CURCKP02 feature checkpoint**, and pure transition/checkpoint eligibility. They operate on bounded byte frames and immutable snapshots. **No live connection calls them, writes a registry, upgrades pages, or executes a v3 migration.** Current writers/readers retain page version 2, CURTXN01/02 and CURCKP01 behavior. The candidate v3 envelope remains isolated.

This foundation separates representation/eligibility from commit durability. Decoding a frame or passing eligibility checks is not proof that files were forced, an adopting transaction committed, physical paths are owned, or live writeback is authorized. See [page/no-steal requirements](WAL-PAGES.md).

## Identity and namespace rules

A registry is a complete immutable snapshot with nonempty database identity, positive generation/commit LSN, and entries for active and retired file incarnations. Each entry binds a canonical name, role, nonempty GUID and resulting length/state. Incarnation GUIDs are unique across **all history**, not merely live names. GUID bytes are canonical network order.

Roles are explicit: 1 table catalog (`catalog.dat`), 2 index catalog (`indexes.dat`), 3 numeric table heap, 4 numeric index tree. The name must match its role and the existing lowercase numeric-ID filename grammar. Raw primary, dirty markers, temporary files, arbitrary paths and control files are not registry-managed page files. This metadata does not infer catalog/schema ownership or physical safety from a valid-looking name.

- At most **1024 live names**, **4096 total active/retired incarnations**, and **64 MiB aggregate live lengths**. Live lengths are nonnegative multiples of 4096, including empty files. A retired entry has length -1 and keeps its exact name/role/identity.
- Live names and all incarnation GUIDs are unique. Retired names may repeat: replacement/name reuse does not erase history. History exhaustion refuses; there is no pruning/reuse shortcut.
- Registry encoding sorts by the GUID's canonical N-format ordinal order (equivalent to network-byte order). Decoding requires that order, rather than silently canonicalizing ambiguous input.
- Actions are unique by canonical target name and encode in ordinal name order. Initial generation 1 permits only **Adopt** actions, binding existing legacy files to newly allocated identities; it does not grant permission to create those source files. Later generations prohibit Adopt.

| Operation code | Expected identity | Result identity/length | Meaning |
| --- | --- | --- | --- |
| 1 Adopt | empty | fresh GUID, aligned nonnegative length | Initial registration of preflighted legacy file only |
| 2 Create | empty | fresh GUID, aligned nonnegative length | Name must not currently be live |
| 3 Update | live GUID | same GUID, aligned nonnegative final length | Explicit final size includes growth/truncation; not replacement |
| 4 Delete | live GUID | empty GUID, -1 length | Retire exactly that incarnation |
| 5 Replace | live GUID | distinct fresh GUID, aligned nonnegative length | Retire prior incarnation and register replacement at the same name |

No action can reuse any prior active/retired identity. Role/name changes, unexpected prior identities and duplicate targets fail. Unmentioned entries/history must survive exactly; a result may not invent an unlogged file, remove history, or silently alter a retained entry. This is a metadata transition check, not filesystem I/O.

## Authority binding and eligibility

The metadata decision binds database/transaction identity, trusted baseline checkpoint LSN **and complete-frame digest**, resulting commit LSN, registry generation, previous/result registry frame digests, and a separately validated page-log frame digest. Digests are SHA-256 of the **entire framed object**, including its own checksum/footer, represented internally as immutable 64-character uppercase hex strings. Zero digest means absence only where explicitly permitted; otherwise it is rejected.

`CurioWalRegistryTransition.Validate` requires independent expected database identity, trusted checkpoint LSN/digest and validated page-log digest. The caller must establish those facts from authoritative state; arbitrary matching arguments are not a durability token. Initial adoption may start after an existing legacy CURCKP01 checkpoint; its registry predecessor digest is zero but its nonzero baseline checkpoint LSN/digest must match that source checkpoint. With no checkpoint, both baseline LSN and checkpoint digest must be zero.

For later decisions, prior registry database/LSN, generation + 1 without overflow, and complete-frame predecessor digest must match. The resulting registry's database/LSN/generation/digest and **exact derived namespace/history transition** must agree. Commit LSN must strictly exceed baseline. Even an empty action list advances generation and LSN; it preserves all identities. The snapshot is updated every such decision, not just on DDL.

`ValidateCheckpoint` additionally binds the exact database, transaction, commit LSN, registry generation, result-registry digest and complete decision digest. Matching only a high-water number does not grant completion/cleanup authority. Eligibility of the transition and physical page log is a separate prerequisite; checkpoint validation alone does not establish it.

Registry role/name/length validation does not inspect symlinks, catalogs, actual lengths, migration capacity, page identities or LSNs. Future activation must perform those bounded physical preflights and handle partially published redo states explicitly.

## Exact big-endian frames

All frames append **32-byte SHA-256 of the complete preceding payload**, then an **8-byte footer**. No trailing bytes, unknown enums, noncanonical ordering, invalid identities or unsupported formats are accepted even if a checksum is recomputed. Hashes detect accidental corruption, not a hostile administrator.

CURREG01 (maximum 256 KiB):

```text
8 bytes     CURREG01
16 bytes    database GUID, network order
int64       positive generation
int64       positive registry commit LSN
uint16      resulting page format = 3
int32       entry count (0..4096)
repeat entries, strict incarnation order:
  byte      ASCII name byte count (1..26)
  bytes     canonical ASCII name
  byte      role (1..4)
  byte      state (0 live, 1 retired)
  16 bytes  nonempty incarnation GUID
  int64     live final length, or -1 for retired
32 bytes    payload SHA-256
8 bytes     REGEND01
```

The empty frame is 86 bytes; record counts are checked before allocating builders. The frame byte cap, entry cap, live-file cap and logical byte cap are separate bounds.

CURTXN03 metadata adoption decision (maximum 128 KiB):

```text
8 bytes     CURTXN03
16 bytes    database GUID
16 bytes    transaction GUID
int64       baseline checkpoint LSN (>=0)
int64       commit LSN (> baseline)
int64       resulting registry generation (>0)
32 bytes    complete baseline checkpoint frame digest (zero iff baseline is zero)
32 bytes    complete previous registry frame digest (zero iff generation is 1)
32 bytes    complete resulting registry frame digest (nonzero)
32 bytes    complete page-log frame digest (nonzero)
int32       namespace action count (0..1024)
repeat actions, strict ordinal target-name order:
  byte      ASCII name length (1..26)
  bytes     canonical ASCII name
  byte      role (1..4)
  byte      operation (1..5)
  16 bytes  expected prior incarnation (zero only for Adopt/Create)
  16 bytes  resulting incarnation (zero only for Delete)
  int64     final length (-1 only for Delete)
32 bytes    payload SHA-256
8 bytes     COMMIT03
```

The empty decision frame is 236 bytes. It references a page log by digest; this increment does **not** implement its future physical migration log, ownership association or replay. Future activation must bind transaction identity to validated workspace ownership and verify the entire bounded page log before authority publication/replay; a digest string is not permission to invent page bytes.

CURCKP02 feature checkpoint is exactly **160 bytes**:

```text
0..7        CURCKP02
8..23       database GUID
24..39      transaction GUID
40..47      positive int64 commit LSN
48..55      positive int64 registry generation
56..87      complete registry frame SHA-256 digest
88..119     complete adopting decision frame SHA-256 digest
120..151    SHA-256 of bytes 0..119
152..159    CHECK002
```

`ReadBounded` supports short/nonseekable stream reads, transfers at most its configured maximum + one lookahead byte, and never closes the caller's stream. It is a byte-bound reader, not frame validation; callers must subsequently decode the appropriate frame. None of these helpers synchronizes or writes a caller-owned stream.

## Adoption ordering and downgrade boundary

The future runtime must enforce this order; codecs/eligibility tests do not execute it:

1. Preserve current v2 data while preflighting every managed page and source namespace, allocating private incarnation identities and constructing bounded registry/page-log snapshots. Reject collisions with any previously unrelated file at a proposed registry/staging path; never claim it by name or plausible contents.
2. Force the complete owned private page log, then force/publish the incompatible CURTXN03 decision at the established redo authority path **before any live registry or v3 page mutation**. Validate workspace ownership independently. A partial uncommitted preparation does not adopt a format.
3. Publish eligible registry/page/namespace results, force their contents and namespace, then force/publish incompatible CURCKP02 at the established permanent checkpoint path.
4. Only after that permanent authority is durable may private state, intent and the incompatible decision be removed/forced. Retain a gate on every path from decided adoption through completed cleanup; never temporarily expose only an ignored registry filename.

Compatibility tests use the current CURTXN01/02 + CURCKP01-aware reader as the prior binary: well-framed candidate CURTXN03 at `transaction.redo` or CURCKP02 at `wal.checkpoint` blocks normal Open **before catalog access**, preserving bytes even if the catalog itself is corrupt. This is a tested compatibility boundary for that reader lineage, not a claim about arbitrary ancient binaries that predate checkpoint authority. Existing no-downgrade requirements still apply.

A file named `wal.registry` alone is deliberately **not** an adoption signal to existing code: tests show current connections still use v2 and classify it as unrecognized. No registry/staging filename is newly reserved or automatically created by this increment. Registry persistence/activation and exact staging ownership must be implemented under incompatible authority before claiming an upgrade route. Diagnostics retain existing read-only/no-recovery behavior; these candidate codecs do not silently add live registry inspection.

See [WAL-PAGES.md](WAL-PAGES.md) for capacity-preserving migration refusal, no-steal authorization, replay conflicts and bypass coverage. Live migration, slotted v3 support, in-place WAL, Windows synchronization and physical power-cut certification remain unfinished.
