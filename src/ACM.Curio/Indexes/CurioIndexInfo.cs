namespace ACM.Curio.Indexes;

public sealed record CurioIndexInfo(uint RootPage, int Height, long Entries, uint Pages);
