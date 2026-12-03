namespace ACM.Curio;

/// <summary>Supported scalar variants. See TYPES.md; CLR null is not a value variant.</summary>
public abstract record CurioValue
{
    private CurioValue() { }

    public static CurioValue Null { get; } = new NullValue();

    public sealed record NullValue : CurioValue
    {
        internal NullValue() { }
    }

    public sealed record Int64(long Value) : CurioValue;

    public sealed record DateTimeValue : CurioValue
    {
        public DateTimeValue(DateTime value)
        {
            if (value.Kind != DateTimeKind.Unspecified) throw new CurioException("datetime must have Unspecified kind, not a zone or UTC.");
            Value = value;
        }
        public DateTime Value { get; }
    }

    public sealed record DateTimeZ : CurioValue
    {
        public DateTimeZ(DateTimeOffset value)
        { UtcTicks = value.UtcTicks; OffsetMinutes = (short)value.Offset.TotalMinutes; }
        public long UtcTicks { get; }
        public short OffsetMinutes { get; }
        public DateTimeOffset Value => new DateTimeOffset(UtcTicks, TimeSpan.Zero).ToOffset(TimeSpan.FromMinutes(OffsetMinutes));
    }

    public sealed record Duration(TimeSpan Value) : CurioValue;

    public sealed record Text : CurioValue
    {
        public Text(string value)
        {
            ArgumentNullException.ThrowIfNull(value);
            Value = value;
        }

        public string Value { get; }
    }
}
