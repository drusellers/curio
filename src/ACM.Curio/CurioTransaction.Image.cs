namespace ACM.Curio;

public sealed partial class CurioTransaction
{
    sealed record Image(string Name, byte[]? Bytes);
}
