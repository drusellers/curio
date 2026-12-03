namespace ACM.Curio.Types;

public abstract partial record CurioValue
{
    public sealed record Duration(TimeSpan Value) : CurioValue;
}
