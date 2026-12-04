namespace ACM.Curio;

/// <summary>Candidate v3 envelope snapshot, not an enabled CurioPage storage format. See WAL-PAGES.md.</summary>
internal sealed record CurioWalPage(Guid FileIdentity, uint PageNumber, long Lsn, ReadOnlyMemory<byte> Payload);
