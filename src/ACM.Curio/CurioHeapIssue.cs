namespace ACM.Curio;

public sealed record CurioHeapIssue(string Code, string File, uint? Page, ushort? Slot, string Message);
