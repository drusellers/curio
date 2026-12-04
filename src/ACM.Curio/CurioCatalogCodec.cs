using ACM.Curio.Types;

namespace ACM.Curio;

internal static class CurioCatalogCodec
{
    internal const int Version = 1;
    internal static CurioRecord Root => new(new CurioValue.Text("curio.catalog"), new CurioValue.Int64(Version));

    internal static byte[] Encode(CurioTableDefinition definition)
    {
        var fields = new List<CurioValue>
        {
            new CurioValue.Int64(definition.Id), new CurioValue.Text(definition.Schema.Name),
            new CurioValue.Int64(definition.Schema.Columns.Count),
        };
        foreach (var column in definition.Schema.Columns)
        {
            fields.Add(new CurioValue.Text(column.Name));
            fields.Add(new CurioValue.Int64((long)column.Type));
            fields.Add(new CurioValue.Int64(column.IsNullable ? 1 : 0));
        }
        return CurioRecordCodec.Encode(new CurioRecord(fields.ToArray()));
    }

    internal static CurioTableDefinition Decode(ReadOnlySpan<byte> bytes)
    {
        var fields = CurioRecordCodec.Decode(bytes).Values;
        if (fields.Count < 3 || fields[0] is not CurioValue.Int64 id || id.Value == 0 || id.Value < -(long)uint.MaxValue || id.Value > uint.MaxValue ||
            fields[1] is not CurioValue.Text name || fields[2] is not CurioValue.Int64 count ||
            count.Value is < 1 or > CurioTableSchema.MaxColumns || fields.Count != 3 + count.Value * 3)
            throw new CurioException("Invalid catalog table definition.");
        var columns = new CurioColumn[(int)count.Value];
        for (var index = 0; index < columns.Length; index++)
        {
            var offset = 3 + index * 3;
            if (fields[offset] is not CurioValue.Text columnName || fields[offset + 1] is not CurioValue.Int64 type ||
                type.Value is < 1 or > 5 || fields[offset + 2] is not CurioValue.Int64 nullable || nullable.Value is not (0 or 1))
                throw new CurioException("Invalid catalog column definition.");
            columns[index] = new CurioColumn(columnName.Value, (CurioColumnType)type.Value, nullable.Value == 1);
        }
        return new CurioTableDefinition((uint)Math.Abs(id.Value), new CurioTableSchema(name.Value, columns));
    }
}
