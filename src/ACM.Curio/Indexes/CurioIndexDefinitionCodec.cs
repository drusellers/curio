using ACM.Curio.Types;

namespace ACM.Curio.Indexes;

/// <summary>Pure persisted definition validation, independent of live table/file access.</summary>
internal static class CurioIndexDefinitionCodec
{
    internal static CurioIndexDefinition Decode(CurioRecord record)
    {
        var values = record.Values;
        if (values.Count != 4 || values[0] is not CurioValue.Int64 id || id.Value == 0 ||
            id.Value < -(long)uint.MaxValue || id.Value > uint.MaxValue ||
            values[1] is not CurioValue.Text name || values[2] is not CurioValue.Int64 table ||
            table.Value is < 1 or > uint.MaxValue || values[3] is not CurioValue.Int64 column ||
            column.Value is < 0 or >= CurioTableSchema.MaxColumns)
            throw new CurioException("Invalid index definition.");
        CurioTableSchema.ValidateName(name.Value);
        return new((uint)Math.Abs(id.Value), name.Value, (uint)table.Value, (int)column.Value);
    }
}
