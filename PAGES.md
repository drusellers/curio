# How a page is built

A Curio page is exactly **4096 bytes**. Its first 20 bytes describe the page; slot entries grow forward after them, while record bytes grow backward from the end.

![Three stages of a page: initialized metadata, a first five-byte record, and a second three-byte record; directory entries point backward-growing records.](/assets/page-layout.svg)

[Open the SVG at full size](/assets/page-layout.svg).

The diagram is schematic, not proportional: the 12-byte header is drawn large enough to read. Every label uses exact byte offsets. All ranges are half-open, so `[4091, 4096)` contains five bytes.

## 1. Initialize the page

`connection.Append()` writes a new page with:

| Region | Bytes | Contents |
| --- | --- | --- |
| Page header | `[0, 12)` | `CUR0`, page version `2`, kind `0`, reserved `0`, page number |
| Slot metadata | `[12, 20)` | slot count `0`, free-space start `20`, free-space end `4096`, reserved `0` |
| Free space | `[20, 4096)` | 4076 zero bytes |

The current kind marker is still named `Empty` in the enum, even after records are inserted. It is not a live-record count.

## 2. Insert five raw bytes

`page.WriteSlot("hello"u8.ToArray())` returns slot `0`:

- The bytes `hello` occupy `[4091, 4096)`.
- Slot `0` occupies `[20, 24)` and encodes `(offset=4091, length=5)`.
- Slot count becomes `1`, free-space start becomes `24`, and free-space end becomes `4091`.
- Free space is now **4067 bytes**. Insertion consumed 5 record bytes **plus 4 directory bytes**.

## 3. Insert three more raw bytes

`page.WriteSlot("cat"u8.ToArray())` returns slot `1`:

- The bytes `cat` occupy `[4088, 4091)`; `hello` stays in place.
- Slot `1` occupies `[24, 28)` and encodes `(offset=4088, length=3)`.
- Slot count becomes `2`, free-space start becomes `28`, and free-space end becomes `4088`.
- Free space is **4060 bytes**. Slot order and physical left-to-right record order are reversed.

The exact bytes for these directory entries are:

```text
slot 0: 0f fb 00 05   # offset 4091, length 5
slot 1: 0f f8 00 03   # offset 4088, length 3
```

## 4. Persist the changed page

Slot operations modify only the in-memory page:

```csharp
connection.Write(page);
connection.Flush();
```

The CLI does this automatically for insert/update/delete. For a fresh directory, reproduce the diagram with:

```sh
mise cli ./data/page-tour page append
mise cli ./data/page-tour slot insert 0 --text hello
mise cli ./data/page-tour slot insert 0 --text cat
mise cli ./data/page-tour page inspect 0
mise cli ./data/page-tour page dump 0
```

These are **raw** UTF-8 slots. Typed `record insert` adds its own record header and type tags inside each slot; see [How data is stored](STORAGE.md).

## Updates, deletes, and the invariants

Updates/deletes build a replacement page buffer and repack live records in slot order. Stable slot IDs do not imply stable offsets. Deleting a slot encodes `(0, 0)` as a tombstone, retains its 4-byte directory entry, and immediately reclaims its record bytes. Empty live records use a valid nonzero offset, so they are distinct from tombstones.

After any successful operation:

- Directory end is exactly `20 + 4 × slot count`, including deleted slots.
- Free space is `[directory end, free-space end)` and cannot be negative.
- Live records pack backward without overlaps or gaps; tombstones occupy no record bytes.
- Failed inserts/updates/deletes leave all original page bytes unchanged.
- A retained read-only record view keeps its old bytes across update/delete because those operations replace the backing buffer.

The biggest raw record on an empty page is **4072 bytes**: `4096 − 12 − 8 − 4`. The page can hold at most **1019 empty slots**. There is no slot reuse or record spanning pages yet.

Continue with the [exact binary format](FORMAT.md), [filesystem layout](FILESYSTEM.md), or [supported types](TYPES.md).
