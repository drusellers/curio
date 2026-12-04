namespace ACM.Curio;

public sealed partial class CurioTransaction
{
    sealed record Checkpoint(string Workspace, long Sequence, byte[] Digest);
}
