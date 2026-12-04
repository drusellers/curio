using ACM.Curio.Types;

namespace ACM.Curio.Indexes;

internal static partial class CurioBPlusTree
{
    internal const int MaxKeyBytes = 512;

    internal static void CheckKey(CurioValue key, CurioColumn column)
    {
        if (key is CurioValue.NullValue || !column.Accepts(key)) throw new CurioException("Index key has the wrong type or is null.");
        if (CurioRecordCodec.GetEncodedSize(new CurioRecord(key)) > MaxKeyBytes)
            throw new CurioException("Index keys are limited to 512 encoded bytes, including the record header.");
    }

    internal static void Build(string path, CurioIndexDefinition definition, CurioTable table)
    {
        var column = table.Schema.Columns[definition.Column];
        var rows = table.Scan().Where(row => row.Record.Values[definition.Column] is not CurioValue.NullValue).ToList();
        foreach (var row in rows) CheckKey(row.Record.Values[definition.Column], column);
        rows.Sort((a, b) =>
        {
            var key = CurioValueComparer.Instance.Compare(a.Record.Values[definition.Column], b.Record.Values[definition.Column]);
            if (key != 0) return key;
            var page = a.Id.Page.CompareTo(b.Id.Page);
            return page != 0 ? page : a.Id.Slot.CompareTo(b.Id.Slot);
        });
        using var file = CurioFile.Open(path);
        file.Append(); // Page 0: descriptor, published after all nodes have been built.
        var items = rows.Select(row => new Item(row.Record.Values[definition.Column], CurioRecordCodec.Encode(new CurioRecord(
            row.Record.Values[definition.Column], new CurioValue.Int64(row.Id.Page), new CurioValue.Int64(row.Id.Slot))))).ToList();
        var children = WriteLevel(file, items, 0);
        var level = 0;
        while (children.Count > 1)
        {
            level++;
            items = children.Select(child => new Item(child.Minimum, CurioRecordCodec.Encode(new CurioRecord(
                child.Minimum!, new CurioValue.Int64(child.Page))))).ToList();
            children = WriteLevel(file, items, level);
        }
        var descriptor = file.Read(0);
        descriptor.WriteSlot(CurioRecordCodec.Encode(new CurioRecord(new CurioValue.Text("curio.btree"), new CurioValue.Int64(1),
            new CurioValue.Int64(definition.Id), new CurioValue.Int64(definition.TableId), new CurioValue.Int64(definition.Column),
            new CurioValue.Int64(children[0].Page), new CurioValue.Int64(level + 1), new CurioValue.Int64(rows.Count))));
        file.Write(descriptor); file.Flush();
    }

    static List<Child> WriteLevel(CurioFile file, List<Item> items, int level)
    {
        var headerBytes = CurioRecordCodec.Encode(new CurioRecord(new CurioValue.Int64(level == 0 ? 0 : 1),
            new CurioValue.Int64(-1), new CurioValue.Int64(level)));
        var capacity = 4076 - headerBytes.Length - 4;
        var groups = new List<List<Item>> { new() };
        var remaining = capacity;
        foreach (var item in items)
        {
            var needed = item.Bytes.Length + 4;
            if (needed > capacity) throw new CurioException("Index entry does not fit a node.");
            if (needed > remaining) { groups.Add(new()); remaining = capacity; }
            groups[^1].Add(item); remaining -= needed;
        }
        // Avoid a unary tail branch. With the 512-byte key cap, two branch
        // entries always fit; moving the preceding last child preserves order.
        if (level > 0 && groups.Count > 1 && groups[^1].Count == 1)
        {
            var moved = groups[^2][^1]; groups[^2].RemoveAt(groups[^2].Count - 1);
            groups[^1].Insert(0, moved);
        }
        var firstPage = file.PageCount;
        var children = new List<Child>();
        for (var index = 0; index < groups.Count; index++)
        {
            var page = file.Append();
            var next = level == 0 && index + 1 < groups.Count ? (long)firstPage + index + 1 : -1;
            page.WriteSlot(CurioRecordCodec.Encode(new CurioRecord(new CurioValue.Int64(level == 0 ? 0 : 1),
                new CurioValue.Int64(next), new CurioValue.Int64(level))));
            foreach (var item in groups[index]) page.WriteSlot(item.Bytes);
            file.Write(page);
            children.Add(new Child(groups[index].FirstOrDefault()?.Minimum, page.PageNumber));
        }
        return children;
    }

    internal static Header ReadHeader(CurioBufferedFile file, CurioIndexDefinition definition)
    {
        if (file.PageCount < 2) throw new CurioException("Index has no root node.");
        var page = file.Read(0);
        if (page.SlotMeta.SlotCount != 1) throw new CurioException("Invalid index descriptor page.");
        var values = CurioRecordCodec.Decode(page.ReadSlot(0).Span).Values;
        long Number(int index) => values[index] is CurioValue.Int64 n ? n.Value : throw new CurioException("Invalid index descriptor.");
        if (values.Count != 8 || values[0] is not CurioValue.Text magic || magic.Value != "curio.btree" || Number(1) is not (1 or 2) ||
            Number(2) != definition.Id || Number(3) != definition.TableId || Number(4) != definition.Column ||
            Number(5) < 1 || Number(5) >= file.PageCount || Number(6) is < 1 or > 32 || Number(7) < 0)
            throw new CurioException("Invalid index identity/version/root metadata.");
        return new Header((uint)Number(5), (int)Number(6), Number(7), (int)Number(1));
    }

    internal static IEnumerable<CurioTableRow> Enumerate(CurioBufferedFile file, CurioIndexDefinition definition,
        CurioTable table, CurioValue? lower, CurioValue? upper, Action visited)
    {
        var header = ReadHeader(file, definition);
        var number = header.RootPage;
        var level = header.Height - 1;
        List<CurioRecord> entries;
        long next;
        var seenNodes = new HashSet<uint>();
        (List<CurioRecord>, long) ReadNode(uint current, int expectedLevel)
        {
            if (!seenNodes.Add(current)) throw new CurioException("Cyclic/shared index traversal.");
            visited();
            if (current == 0 || current >= file.PageCount) throw new CurioException("Invalid index node pointer.");
            var page = file.Read(current);
            var metadata = page.SlotMeta;
            if (metadata.SlotCount < 1 || metadata.Entries.Any(entry => entry.IsDeleted)) throw new CurioException("Invalid index node slots.");
            var node = CurioRecordCodec.Decode(page.ReadSlot(0).Span).Values;
            if (node.Count != 3 || node[0] is not CurioValue.Int64 kind || kind.Value != (expectedLevel == 0 ? 0 : 1) ||
                node[1] is not CurioValue.Int64 link || node[2] is not CurioValue.Int64 depth || depth.Value != expectedLevel ||
                (expectedLevel > 0 && link.Value != -1) || (expectedLevel == 0 && link.Value != -1 && (link.Value < 1 || link.Value >= file.PageCount || (header.Version == 1 && link.Value <= current))))
                throw new CurioException("Invalid index node header or leaf link.");
            var result = new List<CurioRecord>();
            CurioValue? previous = null;
            long previousPage = -1, previousSlot = -1;
            var childPointers = new HashSet<long>();
            for (ushort slot = 1; slot < metadata.SlotCount; slot++)
            {
                var record = CurioRecordCodec.Decode(page.ReadSlot(slot).Span);
                var fields = record.Values;
                if (fields.Count != (expectedLevel == 0 ? 3 : 2) || fields[1] is not CurioValue.Int64 pointer ||
                    pointer.Value < 0 || pointer.Value > uint.MaxValue) throw new CurioException("Invalid index entry.");
                CheckKey(fields[0], table.Schema.Columns[definition.Column]);
                var compare = previous is null ? -1 : CurioValueComparer.Instance.Compare(previous, fields[0]);
                if (compare > 0) throw new CurioException("Unsorted index entries.");
                if (expectedLevel > 0)
                {
                    if (pointer.Value == 0 || pointer.Value >= file.PageCount || !childPointers.Add(pointer.Value) ||
                        (header.Version == 1 && (pointer.Value >= current || pointer.Value <= previousPage)))
                        throw new CurioException("Invalid index child pointer.");
                }
                else if (fields[2] is not CurioValue.Int64 rowSlot || rowSlot.Value is < 0 or > ushort.MaxValue ||
                    (compare == 0 && (pointer.Value < previousPage || (pointer.Value == previousPage && rowSlot.Value <= previousSlot))))
                    throw new CurioException("Invalid or duplicate index row reference.");
                previous = fields[0]; previousPage = pointer.Value;
                previousSlot = expectedLevel == 0 ? ((CurioValue.Int64)fields[2]).Value : -1;
                result.Add(record);
            }
            if (expectedLevel > 0 && result.Count < 2) throw new CurioException("Index branches require at least two children.");
            return (result, link.Value);
        }
        while (true)
        {
            (entries, next) = ReadNode(number, level);
            if (level == 0) break;
            var selected = entries[0];
            if (lower is not null)
                foreach (var entry in entries)
                { if (CurioValueComparer.Instance.Compare(entry.Values[0], lower) < 0) selected = entry; else break; }
            number = (uint)((CurioValue.Int64)selected.Values[1]).Value;
            level--;
        }
        long emitted = 0;
        CurioValue? last = null;
        while (true)
        {
            foreach (var entry in entries)
            {
                var key = entry.Values[0];
                if (last is not null && CurioValueComparer.Instance.Compare(last, key) > 0) throw new CurioException("Unsorted leaf chain.");
                last = key;
                if (lower is not null && CurioValueComparer.Instance.Compare(key, lower) < 0) continue;
                if (upper is not null && CurioValueComparer.Instance.Compare(key, upper) > 0) yield break;
                var id = new CurioRecordId(definition.TableId, (uint)((CurioValue.Int64)entry.Values[1]).Value, (ushort)((CurioValue.Int64)entry.Values[2]).Value);
                var record = table.Read(id);
                if (CurioValueComparer.Instance.Compare(key, record.Values[definition.Column]) != 0) throw new CurioException("Stale index entry; rebuild the table's indexes.");
                emitted++;
                if (emitted > header.Entries) throw new CurioException("Index entry count is inconsistent.");
                yield return new CurioTableRow(id, record);
            }
            if (next == -1)
            {
                if (lower is null && upper is null && emitted != header.Entries) throw new CurioException("Incomplete leaf chain.");
                yield break;
            }
            number = (uint)next;
            (entries, next) = ReadNode(number, 0);
        }
    }
}
