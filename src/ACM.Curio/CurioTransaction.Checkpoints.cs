using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace ACM.Curio;

public sealed partial class CurioTransaction
{
    const string CheckpointName = "wal.checkpoint", CheckpointNext = "wal.checkpoint-next";
    static Checkpoint? ReadCheckpoint(string root)
    {
        var path = Path.Combine(root, CheckpointName);
        if (!Exists(path)) return null;
        Regular(path);
        if (new FileInfo(path).Length != 137) throw new CurioException("Invalid WAL checkpoint length.");
        var bytes = File.ReadAllBytes(path);
        if (!bytes.AsSpan(0, 8).SequenceEqual("CURCKP01"u8) || !bytes.AsSpan(129, 8).SequenceEqual("CHECK001"u8) ||
            !CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes.AsSpan(0, 97)), bytes.AsSpan(97, 32)))
            throw new CurioException("Invalid WAL checkpoint framing/checksum.");
        var workspace = Encoding.ASCII.GetString(bytes, 8, 49); ValidateWorkspaceName(workspace);
        var sequence = BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(57, 8));
        if (sequence <= 0) throw new CurioException("Invalid WAL checkpoint sequence.");
        return new(workspace, sequence, bytes.AsSpan(65, 32).ToArray());
    }

    // Also used by the bounded read-only audit; never forces, creates or recovers.
    internal static void ValidateCheckpoint(string root) => _ = ReadCheckpoint(root);

    static bool CheckpointCovers(string root, Decision decision)
    {
        var checkpoint = ReadCheckpoint(root);
        var next = Path.Combine(root, CheckpointNext); if (Exists(next)) Regular(next);
        if (decision.Images is not null)
        {
            if (checkpoint is not null || Exists(next)) throw new CurioException("Legacy redo conflicts with WAL checkpoint state.");
            return false;
        }
        if (checkpoint is not null && checkpoint.Sequence == decision.CommitSequence)
        {
            if (checkpoint.Workspace != decision.Workspace || !CryptographicOperations.FixedTimeEquals(checkpoint.Digest, decision.Digest!))
                throw new CurioException("Checkpoint identity does not match WAL decision.");
            return true;
        }
        if ((checkpoint?.Sequence ?? 0) != decision.BaseSequence)
            throw new CurioException("Obsolete or gapped WAL decision; refusing replay.");
        return false;
    }

    static void SaveCheckpoint(string root, Decision decision)
    {
        if (decision.Files is null || CheckpointCovers(root, decision)) return;
        using var memory = new MemoryStream(); memory.Write("CURCKP01"u8);
        memory.Write(Encoding.ASCII.GetBytes(decision.Workspace)); Int64(memory, decision.CommitSequence); memory.Write(decision.Digest!);
        var payload = memory.ToArray(); var next = Path.Combine(root, CheckpointNext);
        if (Exists(next)) Regular(next);
        using (var file = new FileStream(next, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            CurioTransactionDiagnostics.Reached("checkpoint-created", CheckpointNext);
            file.Write(payload.AsSpan(0, 8)); file.Flush();
            CurioTransactionDiagnostics.Reached("checkpoint-prefix-written", CheckpointNext);
            file.Write(payload.AsSpan(8)); file.Write(SHA256.HashData(payload)); file.Write("CHECK001"u8);
            CurioDurability.ForceFile(file, "checkpoint-content");
        }
        File.Move(next, Path.Combine(root, CheckpointName), overwrite: true);
        CurioTransactionDiagnostics.Reached("checkpoint-renamed", CheckpointName);
        CurioDurability.ForceDirectory(root, "checkpoint-published");
        CurioTransactionDiagnostics.Reached("checkpoint-confirmed", CheckpointName);
    }
}
