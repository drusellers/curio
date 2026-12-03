namespace ACM.Curio.Types;

public abstract partial record CurioValue
{
    public sealed record DateTimeValue : CurioValue
    {
        public DateTimeValue(DateTime value)
        {
            if (value.Kind != DateTimeKind.Unspecified) throw new CurioException("datetime must have Unspecified kind, not a zone or UTC.");
            Value = value;
        }
        public DateTime Value { get; }
    }
}
