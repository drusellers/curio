using System.Collections.Immutable;

namespace ACM.Curio;

internal static partial class CurioWalMetadataCodec
{
    internal static byte[] EncodeRegistry(CurioWalRegistry registry)
    {
        Identity(registry.DatabaseId); Require(registry.Generation > 0 && registry.CommitLsn > 0, "Invalid registry generation/LSN.");
        Require(!registry.Entries.IsDefault && registry.Entries.Length <= MaxEntries, "WAL registry entry limit.");
        var identities = new HashSet<Guid>(); var names = new HashSet<string>(StringComparer.Ordinal); long total = 0;
        foreach (var entry in registry.Entries)
        {
            NameRole(entry.Name, entry.Role); Identity(entry.Incarnation);
            Require(identities.Add(entry.Incarnation), "Duplicate WAL registry incarnation.");
            if (entry.Retired) Require(entry.Length == -1, "Retired registry entry must have deletion length.");
            else
            {
                Require(names.Add(entry.Name) && names.Count <= MaxLiveFiles, "Duplicate/too many live registry names.");
                Require(entry.Length >= 0 && entry.Length <= MaxLiveBytes && entry.Length % CurioPage.PageSize == 0, "Invalid registry file length.");
                total += entry.Length; Require(total <= MaxLiveBytes, "WAL registry logical byte limit.");
            }
        }
        using var stream = new MemoryStream(); stream.Write("CURREG01"u8); Identity(stream, registry.DatabaseId);
        Number(stream, registry.Generation); Number(stream, registry.CommitLsn);
        stream.Write(new byte[] { 0, 3 }); Number(stream, registry.Entries.Length);
        foreach (var entry in registry.Entries.OrderBy(e => e.Incarnation.ToString("N"), StringComparer.Ordinal))
        {
            Name(stream, entry.Name); stream.WriteByte((byte)entry.Role); stream.WriteByte(entry.Retired ? (byte)1 : (byte)0);
            Identity(stream, entry.Incarnation); Number(stream, entry.Length);
        }
        return Frame(stream, "REGEND01"u8, MaxRegistryBytes);
    }

    internal static CurioWalRegistry DecodeRegistry(ReadOnlySpan<byte> frame)
    {
        var reader = new CurioWalMetadataReader(Payload(frame, "CURREG01"u8, "REGEND01"u8, MaxRegistryBytes));
        var database = reader.Guid(); var generation = reader.Int64(); var lsn = reader.Int64();
        Require(reader.UInt16() == 3, "Unsupported registry page format.");
        var count = reader.Int32(); Require(count >= 0 && count <= MaxEntries, "WAL registry entry limit.");
        var entries = ImmutableArray.CreateBuilder<CurioWalRegistryEntry>(count); string? previous = null;
        for (var i = 0; i < count; i++)
        {
            var name = reader.Name(); var role = (CurioWalFileRole)reader.Byte(); var state = reader.Byte();
            Require(state <= 1, "Unknown registry state.");
            var identity = reader.Guid(); var length = reader.Int64(); var key = identity.ToString("N");
            Require(previous is null || string.CompareOrdinal(previous, key) < 0, "Noncanonical registry identity order."); previous = key;
            entries.Add(new(name, role, identity, length, state == 1));
        }
        reader.Finish(); var registry = new CurioWalRegistry(database, generation, lsn, entries.MoveToImmutable());
        _ = EncodeRegistry(registry); return registry;
    }
}
