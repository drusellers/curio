namespace ACM.Curio.Types;

public abstract partial record CurioValue
{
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
