# Page-delta redo, LSNs and checkpoints

Explicit transactions now write **CURTXN02 page-delta redo** and a persistent **CURCKP01 checkpoint**, while continuing to read complete legacy CURTXN01 whole-file journals on databases without a newer checkpoint. This is a bounded single-writer, commit-time physical redo foundation—not ARIES, undo, concurrent recovery, or buffer-pool-integrated physiological WAL.

## Public and physical contract

- `transaction.Connection` remains an isolated, bounded whole-file workspace. Ordinary writes do not become transactional. Commit still compares complete managed file images against the locked parent: this reduces journal/publication writes, not workspace copying or comparison reads.
- Every resulting file has a namespace record (final byte length, or deletion). Every surviving 4096-byte chunk has either its new bytes or a SHA-256 digest proving it was retained unchanged. Non-page dirty-marker filenames retain bounded terminal-chunk framing; `.dat` lengths must be page-aligned. Normal transaction validation still rejects dirty markers.
- All retained chunks in **all files** are checked before the first live write/delete. Missing or changed retained chunks fail closed. Changed/new chunks are rewritten at their explicit offsets using OpenOrCreate; live files are never wholesale truncated to zero. Final lengths implement growth/truncation; deletion remains an explicit namespace action.
- Retained data is not recoverable from its digest. Arbitrary corruption/loss of an unchanged page is an error, not permission to invent bytes or claim repair. Newly logged after-images can repair an interrupted write to those pages. Journal SHA-256 covers identity, sequence, namespace records, retained digests, changed bytes and commit boundary; it detects corruption, not malicious re-signing.
- Global signed-64-bit record LSNs start after the persisted checkpoint. Every page record consumes one sequence and the commit boundary consumes another; namespace-only/no-op transactions still advance the commit sequence. Retained records also consume sequence numbers. Gaps, duplicates, wrong identities, invalid lengths/kinds, incomplete coverage, overflow and trailing bytes are rejected. `transaction.CommitLsn` and successful SQL transaction JSON `commitLsn` expose the assigned commit record sequence.
- LSNs live in this journal/checkpoint protocol, **not in database page headers**. Existing page version 2, record, catalog and index encodings are unchanged. There is one pending decided journal, not an append-only multi-transaction log with segment retention.

## Ordering and checkpoint authority

1. Force ownership before workspace creation, as in [Durability](DURABILITY.md).
2. Build a bounded page decision. Create/force `transaction.prepare`; rename to `transaction.redo` and force the root before live mutation. No decision means no live publication.
3. Validate every retained chunk; apply only changed chunks and final lengths/deletions. Force all resulting files, including entirely retained ones, then force the live namespace. Ordinary prior writes might not previously have been forced.
4. Write/force `wal.checkpoint-next`, rename over `wal.checkpoint`, and force the root. The checkpoint binds the exact workspace identity, commit LSN and journal payload digest. Only then clean private files/intent and remove/force redo last.
5. Native barrier failures remain failures, with original/cleanup causes preserved and the parent fenced after decision. No rollback is allowed after decision. An interrupted checkpoint leaves redo authoritative for retry.

Reopen validates the entire journal and checkpoint before data access. A journal whose baseline equals the checkpoint can replay. A checkpoint matching the journal's commit LSN, workspace **and payload digest** proves that exact publication completed: recovery re-forces checkpoint authority and finishes cleanup **without replaying old page/namespace writes**. Older/gapped/conflicting decisions fail before publication. This prevents a resurrected already-checkpointed log from overwriting later ordinary writes. A newer checkpoint never grants permission to apply an older journal.

A partial `wal.checkpoint-next` is replaceable only under a validated, eligible, non-checkpointed v2 redo decision. Staging without redo, or staging beside an already-completed checkpoint, fails closed and is preserved. A corrupt/linked checkpoint blocks normal Open. Read-only ownership audit validates the bounded checkpoint record and reports invalid metadata/staging without forcing, replaying, or repairing anything.

## Exact big-endian formats

CURTXN02 payload:

```text
8 bytes     CURTXN02
string      workspace: int32 UTF-8 byte count + bytes (canonical 49-byte ASCII name)
int64       baseline checkpoint LSN (zero only when no checkpoint exists)
int32       file count (0..1024)
repeat files:
  string    canonical managed filename
  int64     final byte length (-1 = deletion)
  int32     chunk count (zero for deletion/empty file, otherwise ceil(length/4096))
  repeat chunks, ordered from zero with no omissions:
    int64   strictly consecutive global record LSN
    int32   chunk/page number
    int32   exact chunk byte length (4096 except allowed terminal non-page chunk)
    byte    0 = retained digest, 1 = new bytes
    bytes   32-byte SHA-256 digest, or exact new chunk bytes
int64       commit LSN (last record + 1, or baseline + 1 for no chunks)
32 bytes    SHA-256 of all preceding payload bytes
8 bytes     COMMIT01
```

The maximum logical resulting images remain 64 MiB, with at most 1024 canonical names. Record counts derive from logical lengths before allocation; journal framing is bounded by 1 MiB above the image limit. This is accounted work/bytes, not a CLR heap cap. The checkpoint is exactly **137 bytes**:

```text
0..7        CURCKP01
8..56       49-byte ASCII workspace identity
57..64      positive int64 commit LSN
65..96      SHA-256 digest of the committed journal payload
97..128     SHA-256 of bytes 0..96
129..136    CHECK001
```

## Next-format contract

[WAL-PAGES.md](WAL-PAGES.md) defines the candidate persisted-page LSN/checksum envelope, migration refusal and no-steal writeback/authority rules. Its internal codec has executable format tests but is **not used by live storage**. Existing pages remain version 2; no migration or in-place WAL is silently enabled.

[Registry/adoption metadata formats](WAL-REGISTRY.md) are also implemented as isolated codecs with pure eligibility checks. They deliberately use incompatible authority framing; current normal recovery refuses these candidate frames before catalog access. No migration or new registry file is created by ordinary operations.

## Compatibility and limits

New writers use v2. Legacy v1 redo/preparation decoding remains supported before checkpoint adoption; a v1 redo alongside v2 checkpoint state fails closed because it has no comparable LSN authority. Legacy preparation-only abort retains its established identifiable-workspace rules. Do not downgrade after checkpoint adoption, even when no transient journal remains. Older binaries do not understand permanent checkpoint authority. Never delete checkpoint metadata to bypass a recovery error or reset LSN history.

No certified power-loss guarantee follows from this format or native synchronization success. Supported macOS/Linux policies and hardware limitations remain in [DURABILITY.md](DURABILITY.md). Windows synchronization, actual power-cut certification, persisted per-page LSN/version migration, buffer-pool WAL-before-dirty-page enforcement, undo/savepoints/MVCC, log segments and concurrent checkpoints remain unfinished.
