namespace ACM.Curio;

/// <summary>Only canonical owned filenames are stat'ed; unrecognized names are never traversed/opened.</summary>
public sealed record CurioAuditFile(string Name, string Kind, string PathKind, long? Length, string Ownership);
