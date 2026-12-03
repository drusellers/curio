namespace ACM.Curio;

public enum CurioColumnType { Int64 = 1, Text = 2, DateTime = 3, DateTimeZ = 4, Duration = 5 }

public sealed record CurioColumn
{
    public CurioColumn(string name, CurioColumnType type, bool isNullable = false)
    {
        CurioTableSchema.ValidateName(name);
        if (!Enum.IsDefined(type)) throw new CurioException("Unsupported column type.");
        Name = name;
        Type = type;
        IsNullable = isNullable;
    }
    public string Name { get; }
    public CurioColumnType Type { get; }
    public bool IsNullable { get; }
    public bool Accepts(CurioValue value) => value switch
    {
        CurioValue.NullValue => IsNullable,
        CurioValue.Int64 => Type == CurioColumnType.Int64,
        CurioValue.Text => Type == CurioColumnType.Text,
        CurioValue.DateTimeValue => Type == CurioColumnType.DateTime,
        CurioValue.DateTimeZ => Type == CurioColumnType.DateTimeZ,
        CurioValue.Duration => Type == CurioColumnType.Duration,
        _ => false,
    };
}

public sealed class CurioTableSchema
{
    public const int MaxColumns = 64;

    public CurioTableSchema(string name, params CurioColumn[] columns)
    {
        ValidateName(name);
        ArgumentNullException.ThrowIfNull(columns);
        if (columns.Length is < 1 or > MaxColumns) throw new CurioException("A table needs between 1 and 64 columns.");
        var copy = columns.ToArray();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in copy)
        {
            ArgumentNullException.ThrowIfNull(column);
            if (!names.Add(column.Name)) throw new CurioException($"Duplicate column name: {column.Name}.");
        }
        Name = name;
        Columns = Array.AsReadOnly(copy);
    }

    public string Name { get; }
    public IReadOnlyList<CurioColumn> Columns { get; }

    public void Validate(CurioRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.Values.Count != Columns.Count) throw new CurioException("Row field count does not match the table schema.");
        for (var index = 0; index < Columns.Count; index++)
        {
            var column = Columns[index];
            var value = record.Values[index];
            if (value is CurioValue.NullValue)
            {
                if (!column.IsNullable) throw new CurioException($"Column {column.Name} does not allow null.");
            }
            else if (!column.Accepts(value))
                throw new CurioException($"Value type does not match column {column.Name}.");
        }
        _ = CurioRecordCodec.GetEncodedSize(record);
    }

    public static void ValidateName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        static bool Letter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or '_';
        if (name.Length is < 1 or > 64 || !Letter(name[0]) || name.Any(c => !Letter(c) && c is not (>= '0' and <= '9')))
            throw new CurioException("Names must be 1..64 ASCII letters/digits/underscores, starting with a letter or underscore.");
    }
}

public sealed record CurioTableDefinition(uint Id, CurioTableSchema Schema);
public readonly record struct CurioRecordId(uint TableId, uint Page, ushort Slot);
public sealed record CurioTableRow(CurioRecordId Id, CurioRecord Record);
