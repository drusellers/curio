namespace ACM.Curio.Types;

public abstract partial record CurioValue
{
    public sealed record NullValue : CurioValue
    {
        internal NullValue() { }
    }
}
