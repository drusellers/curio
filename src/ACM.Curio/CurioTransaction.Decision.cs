namespace ACM.Curio;

public sealed partial class CurioTransaction
{
    sealed record Decision(string Workspace, Image[]? Images, FileDelta[]? Files, long CommitSequence, long BaseSequence = 0, byte[]? Digest = null);
}
