namespace ACM.Curio;

/// <summary>HighWaterId is exact only for complete catalogs (absent/incomplete is null); partial observations never certify absence.</summary>
public sealed record CurioAuditCatalog(string File, string Status, int? Version, uint? HighWaterId, int DefinitionsObserved)
{
    public bool Complete => Status is "complete" or "absent";
}
