namespace ACM.Curio.Types;

public abstract partial record CurioValue
{
    public sealed record DateTimeZ : CurioValue
    {
        public DateTimeZ(DateTimeOffset value)
        { UtcTicks = value.UtcTicks; OffsetMinutes = (short)value.Offset.TotalMinutes; }
        public long UtcTicks { get; }
        public short OffsetMinutes { get; }
        public DateTimeOffset Value => new DateTimeOffset(UtcTicks, TimeSpan.Zero).ToOffset(TimeSpan.FromMinutes(OffsetMinutes));
    }
}
