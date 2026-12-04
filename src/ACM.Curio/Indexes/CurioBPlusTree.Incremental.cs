using ACM.Curio.Types;

namespace ACM.Curio.Indexes;

internal static partial class CurioBPlusTree
{
    static CurioRecord NodeHeader(MutationNode node) => new(new CurioValue.Int64(node.Level == 0 ? 0 : 1),
        new CurioValue.Int64(node.Next), new CurioValue.Int64(node.Level));
    static CurioRecord Separator(MutationNode node) => new(node.Minimum, new CurioValue.Int64(node.Page));
    static int Used(MutationNode node) => 4 + CurioRecordCodec.GetEncodedSize(NodeHeader(node)) +
        node.Entries.Sum(entry => 4 + CurioRecordCodec.GetEncodedSize(entry));
    static bool Fits(MutationNode node) => Used(node) <= CurioPage.PageSize - CurioSlotMetadata.DirectoryStart;
    static void Save(CurioBufferedFile file, MutationNode node)
    {
        var page = new CurioPage(node.Page, CurioPage.CreatePageMemory(node.Page));
        page.WriteSlot(CurioRecordCodec.Encode(NodeHeader(node)));
        foreach (var entry in node.Entries) page.WriteSlot(CurioRecordCodec.Encode(entry));
        file.Write(page);
    }
    static uint Allocate(CurioBufferedFile file)
    {
        if (file.PageCount >= int.MaxValue / CurioPage.PageSize) throw new CurioException("Index page-file size limit reached.");
        return file.Append().PageNumber;
    }
    static MutationNode Load(CurioBufferedFile file, uint number, int level, CurioColumn column)
    {
        if (number == 0 || number >= file.PageCount) throw new CurioException("Invalid index pointer.");
        var page = file.Read(number); var meta = page.SlotMeta;
        if (meta.SlotCount == 0 || meta.Entries.Any(entry => entry.IsDeleted)) throw new CurioException("Invalid index node slots.");
        var h = CurioRecordCodec.Decode(page.ReadSlot(0).Span).Values;
        if (h.Count != 3 || h[0] is not CurioValue.Int64 kind || kind.Value != (level == 0 ? 0 : 1) ||
            h[1] is not CurioValue.Int64 link || h[2] is not CurioValue.Int64 depth || depth.Value != level ||
            (level != 0 && link.Value != -1) || (level == 0 && link.Value != -1 && (link.Value < 1 || link.Value >= file.PageCount)))
            throw new CurioException("Invalid index node header.");
        var entries = new List<CurioRecord>(); var pointers = new HashSet<long>();
        for (ushort slot = 1; slot < meta.SlotCount; slot++)
        {
            var entry = CurioRecordCodec.Decode(page.ReadSlot(slot).Span); var fields = entry.Values;
            if (fields.Count != (level == 0 ? 3 : 2) || fields[1] is not CurioValue.Int64 pointer ||
                pointer.Value < (level == 0 ? 0 : 1) || pointer.Value > uint.MaxValue)
                throw new CurioException("Invalid index entry.");
            CheckKey(fields[0], column);
            if (level != 0 && (pointer.Value >= file.PageCount || !pointers.Add(pointer.Value))) throw new CurioException("Invalid child pointer.");
            if (level == 0 && (fields[2] is not CurioValue.Int64 rowSlot || rowSlot.Value is < 0 or > ushort.MaxValue))
                throw new CurioException("Invalid row pointer.");
            if (entries.Count != 0 && CompareEntry(entries[^1], entry, level == 0) >= (level == 0 ? 0 : 1))
                throw new CurioException("Unsorted/duplicate index entries.");
            entries.Add(entry);
        }
        if (level != 0 && entries.Count < 2) throw new CurioException("Unary index branch.");
        return new(number, level, link.Value, entries);
    }
    static int CompareEntry(CurioRecord left, CurioRecord right, bool leaf)
    {
        var compare = CurioValueComparer.Instance.Compare(left.Values[0], right.Values[0]);
        if (compare != 0 || !leaf) return compare;
        compare = ((CurioValue.Int64)left.Values[1]).Value.CompareTo(((CurioValue.Int64)right.Values[1]).Value);
        return compare != 0 ? compare : ((CurioValue.Int64)left.Values[2]).Value.CompareTo(((CurioValue.Int64)right.Values[2]).Value);
    }
    static MutationNode Split(CurioBufferedFile file, MutationNode node)
    {
        var original = node.Entries; var min = node.Level == 0 ? 1 : 2;
        var selected = -1; var best = int.MaxValue;
        for (var i = min; i <= original.Count - min; i++)
        {
            var left = new MutationNode(node.Page, node.Level, node.Next, original.Take(i).ToList());
            var right = new MutationNode(0, node.Level, node.Next, original.Skip(i).ToList());
            if (!Fits(left) || !Fits(right)) continue;
            var delta = Math.Abs(Used(left) - Used(right));
            if (delta < best) { best = delta; selected = i; }
        }
        if (selected < 0) throw new CurioException("Cannot split index node within key/page bounds.");
        var sibling = new MutationNode(Allocate(file), node.Level, node.Next, original.Skip(selected).ToList());
        node.Entries = original.Take(selected).ToList();
        if (node.Level == 0) node.Next = sibling.Page;
        Save(file, node); Save(file, sibling);
        return sibling;
    }

    /// <summary>Local node writes; duplicate leaf runs and parent-path discovery may read multiple nodes. No heap scan/build.</summary>
    internal static void Change(CurioBufferedFile file, CurioIndexDefinition definition, CurioColumn column,
        CurioValue key, CurioRecordId id, bool insert)
    {
        CheckKey(key, column); var header = ReadHeader(file, definition);
        if (insert && header.Entries == long.MaxValue) throw new CurioException("Index entry count limit.");
        if (!insert && header.Entries == 0) throw new CurioException("Cannot remove an entry from an empty index descriptor.");
        var target = new CurioRecord(key, new CurioValue.Int64(id.Page), new CurioValue.Int64(id.Slot));
        var current = Load(file, header.RootPage, header.Height - 1, column);
        while (current.Level != 0)
        {
            var selected = current.Entries[0];
            foreach (var entry in current.Entries)
            { if (CurioValueComparer.Instance.Compare(entry.Values[0], key) < 0) selected = entry; else break; }
            current = Load(file, (uint)((CurioValue.Int64)selected.Values[1]).Value, current.Level - 1, column);
        }
        var leafSeen = new HashSet<uint>();
        while (current.Next != -1 && current.Entries.Count != 0 && CompareEntry(current.Entries[^1], target, true) < 0)
        {
            if (!leafSeen.Add(current.Page)) throw new CurioException("Cyclic index leaf chain.");
            current = Load(file, (uint)current.Next, 0, column);
        }
        // Branch minima contain scalar keys, not row IDs. Find the ancestry of the selected duplicate-run leaf.
        var path = new List<(MutationNode Parent, int Child)>(); var seen = new HashSet<uint>();
        bool Find(uint number, int level)
        {
            if (!seen.Add(number)) throw new CurioException("Cyclic/shared index children.");
            if (level == 0) return number == current.Page;
            var parent = Load(file, number, level, column);
            for (var i = 0; i < parent.Entries.Count; i++)
                if (Find((uint)((CurioValue.Int64)parent.Entries[i].Values[1]).Value, level - 1))
                { path.Insert(0, (parent, i)); return true; }
            return false;
        }
        if (!Find(header.RootPage, header.Height - 1)) throw new CurioException("Leaf is not reachable from the root.");
        var position = current.Entries.FindIndex(entry => CompareEntry(entry, target, true) >= 0);
        var equal = position >= 0 && CompareEntry(current.Entries[position], target, true) == 0;
        if (insert)
        {
            if (equal) throw new CurioException("Duplicate physical index entry.");
            current.Entries.Insert(position < 0 ? current.Entries.Count : position, target);
        }
        else
        {
            if (!equal) throw new CurioException("Missing physical index entry.");
            current.Entries.RemoveAt(position);
        }
        MutationNode? split = null;
        if (!Fits(current)) split = Split(file, current); else Save(file, current);
        for (var p = path.Count - 1; p >= 0; p--)
        {
            var (parent, child) = path[p];
            if (current.Entries.Count != 0) parent.Entries[child] = Separator(current);
            if (split is not null) parent.Entries.Insert(child + 1, Separator(split));
            if (!insert && Used(current) < (CurioPage.PageSize - CurioSlotMetadata.DirectoryStart) / 2 && parent.Entries.Count > 1)
            {
                var leftIndex = child > 0 ? child - 1 : child;
                var left = leftIndex == child ? current : Load(file, (uint)((CurioValue.Int64)parent.Entries[leftIndex].Values[1]).Value, current.Level, column);
                var right = leftIndex + 1 == child ? current : Load(file, (uint)((CurioValue.Int64)parent.Entries[leftIndex + 1].Values[1]).Value, current.Level, column);
                var combined = new MutationNode(left.Page, left.Level, right.Next, left.Entries.Concat(right.Entries).ToList());
                if (Fits(combined))
                {
                    Save(file, combined); parent.Entries[leftIndex] = Separator(combined); parent.Entries.RemoveAt(leftIndex + 1);
                }
                else
                {
                    // Redistribute across existing siblings; do not allocate a replacement pair.
                    var all = combined.Entries; var min = current.Level == 0 ? 1 : 2; var best = int.MaxValue; var cut = -1;
                    for (var i = min; i <= all.Count - min; i++)
                    {
                        var a = new MutationNode(left.Page, left.Level, left.Next, all.Take(i).ToList());
                        var b = new MutationNode(right.Page, right.Level, right.Next, all.Skip(i).ToList());
                        var delta = Math.Abs(Used(a) - Used(b));
                        if (Fits(a) && Fits(b) && delta < best) { best = delta; cut = i; }
                    }
                    if (cut < 0) throw new CurioException("Cannot redistribute index siblings.");
                    left.Entries = all.Take(cut).ToList(); right.Entries = all.Skip(cut).ToList();
                    Save(file, left); Save(file, right);
                    parent.Entries[leftIndex] = Separator(left); parent.Entries[leftIndex + 1] = Separator(right);
                }
            }
            // Deletion can replace a short separator minimum with a longer key and overflow an ancestor too.
            current = parent; split = !Fits(current) ? Split(file, current) : null;
            if (split is null) Save(file, current);
        }
        var root = current.Page; var height = header.Height;
        if (split is not null)
        {
            if (height == 32) throw new CurioException("Index height limit.");
            var newRoot = new MutationNode(Allocate(file), height, -1, new() { Separator(current), Separator(split) });
            Save(file, newRoot); root = newRoot.Page; height++;
        }
        else if (current.Level != 0 && current.Entries.Count == 1)
        { root = (uint)((CurioValue.Int64)current.Entries[0].Values[1]).Value; height--; }
        var descriptor = file.Read(0);
        descriptor.UpdateSlot(0, CurioRecordCodec.Encode(new CurioRecord(new CurioValue.Text("curio.btree"), new CurioValue.Int64(2),
            new CurioValue.Int64(definition.Id), new CurioValue.Int64(definition.TableId), new CurioValue.Int64(definition.Column),
            new CurioValue.Int64(root), new CurioValue.Int64(height), new CurioValue.Int64(header.Entries + (insert ? 1 : -1)))));
        file.Write(descriptor); file.Flush();
    }
}
