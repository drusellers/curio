namespace ACM.Curio.Types;

/// <summary>Supported scalar variants. See TYPES.md; CLR null is not a value variant.</summary>
public abstract partial record CurioValue
{
    private CurioValue() { }

    public static CurioValue Null { get; } = new NullValue();
}
