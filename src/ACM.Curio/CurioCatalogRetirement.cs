using ACM.Curio.Types;

namespace ACM.Curio;

/// <summary>Catalog v2 retains definitions with a negative ID. v1 remains readable and is upgraded before retirement.</summary>
internal static class CurioCatalogRetirement
{
    internal static int ReadVersion(CurioRecord record, string identity)
    {
        if (record.Values.Count != 2 || record.Values[0] is not CurioValue.Text name || name.Value != identity ||
            record.Values[1] is not CurioValue.Int64 version || version.Value is not (1 or 2))
            throw new CurioException("Invalid catalog identity/version.");
        return (int)version.Value;
    }

    internal static void Retire(CurioBufferedFile file, string identity, IReadOnlySet<uint> ids)
    {
        var root = file.Read(0);
        if (ReadVersion(CurioRecordCodec.Decode(root.ReadSlot(0).Span), identity) == 1)
        {
            root.UpdateSlot(0, CurioRecordCodec.Encode(new CurioRecord(new CurioValue.Text(identity), new CurioValue.Int64(2))));
            file.Write(root); file.Flush(); // Older readers must fail closed before any negative IDs appear.
        }
        for (uint number = 0; number < file.PageCount; number++)
        {
            var page = file.Read(number); var changed = false;
            foreach (var entry in page.SlotMeta.Entries)
            {
                if (number == 0 && entry.Index == 0) continue;
                var values = CurioRecordCodec.Decode(page.ReadSlot(entry.Index).Span).Values.ToArray();
                if (values[0] is CurioValue.Int64 id && id.Value > 0 && ids.Contains((uint)id.Value))
                {
                    values[0] = new CurioValue.Int64(-id.Value);
                    page.UpdateSlot(entry.Index, CurioRecordCodec.Encode(new CurioRecord(values))); changed = true;
                }
            }
            if (changed) { file.Write(page); file.Flush(); }
        }
    }
}
