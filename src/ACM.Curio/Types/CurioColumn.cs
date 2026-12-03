namespace ACM.Curio.Types;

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
