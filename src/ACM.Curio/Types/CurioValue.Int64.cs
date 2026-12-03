namespace ACM.Curio.Types;

public abstract partial record CurioValue
{
    public sealed record Int64(long Value) : CurioValue;
}
