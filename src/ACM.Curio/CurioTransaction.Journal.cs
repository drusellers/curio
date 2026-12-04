using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace ACM.Curio;

public sealed partial class CurioTransaction
{
    static readonly byte[] Magic = "CURTXN01"u8.ToArray(), Footer = "COMMIT01"u8.ToArray();
    static void Int32(Stream stream, int value)
    { Span<byte> bytes = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(bytes, value); stream.Write(bytes); }
    static void Int64(Stream stream, long value)
    { Span<byte> bytes = stackalloc byte[8]; BinaryPrimitives.WriteInt64BigEndian(bytes, value); stream.Write(bytes); }
    static void Text(Stream stream, string value)
    { var bytes = Encoding.UTF8.GetBytes(value); Int32(stream, bytes.Length); stream.Write(bytes); }
    static Decision WriteDecision(string root, string workspace, Image[] images)
    {
        var decision = BuildPageDecision(root, workspace, images);
        var payload = EncodePageDecision(decision);
        decision = decision with { Digest = SHA256.HashData(payload) };
        using (var file = new FileStream(Path.Combine(root, Prepare), FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            CurioTransactionDiagnostics.Reached("prepare-created", Prepare);
            file.Write(payload.AsSpan(0, Math.Min(8, payload.Length)));
            CurioTransactionDiagnostics.Reached("prepare-prefix-written", Prepare);
            file.Write(payload.AsSpan(Math.Min(8, payload.Length)));
            CurioTransactionDiagnostics.Reached("prepare-payload-written", Prepare);
            file.Write(decision.Digest); file.Write(Footer);
            CurioTransactionDiagnostics.Reached("prepare-footer-written", Prepare);
            CurioDurability.ForceFile(file, "preparation-content"); CurioTransactionDiagnostics.Reached("prepare-forced", Prepare);
        }
        // Rename records the decision; its directory force MUST finish before live mutation.
        File.Move(Path.Combine(root, Prepare), Path.Combine(root, Redo));
        CurioTransactionDiagnostics.Reached("decision-recorded", Redo);
        CurioDurability.ForceDirectory(root, "redo-published");
        return decision;
    }
    static Decision ReadDecision(string path)
    {
        Regular(path); var length = new FileInfo(path).Length;
        if (length is < 56 || length > HardBytes + 1024 * 1024) throw new CurioException("Invalid transaction journal length.");
        var bytes = File.ReadAllBytes(path); var payloadLength = bytes.Length - 40;
        if ((!bytes.AsSpan(0, 8).SequenceEqual(Magic) && !bytes.AsSpan(0, 8).SequenceEqual("CURTXN02"u8)) || !bytes.AsSpan(bytes.Length - 8).SequenceEqual(Footer) ||
            !CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes.AsSpan(0, payloadLength)), bytes.AsSpan(payloadLength, 32)))
            throw new CurioException("Transaction journal is torn, unsupported or corrupt; refusing to guess recovery.");
        if (bytes.AsSpan(0, 8).SequenceEqual("CURTXN02"u8)) return DecodePageDecision(bytes, payloadLength) with { Digest = bytes.AsSpan(payloadLength, 32).ToArray() };
        using var stream = new MemoryStream(bytes, 0, payloadLength, writable: false); stream.Position = 8;
        int Number32() { Span<byte> data = stackalloc byte[4]; stream.ReadExactly(data); return BinaryPrimitives.ReadInt32BigEndian(data); }
        long Number64() { Span<byte> data = stackalloc byte[8]; stream.ReadExactly(data); return BinaryPrimitives.ReadInt64BigEndian(data); }
        string String()
        {
            var size = Number32(); if (size is < 1 or > 128 || size > stream.Length - stream.Position) throw new CurioException("Invalid journal filename length.");
            var data = new byte[size]; stream.ReadExactly(data);
            return new UTF8Encoding(false, true).GetString(data);
        }
        var work = String(); ValidateWorkspaceName(work);
        var count = Number32(); if (count is < 0 or > HardFiles) throw new CurioException("Invalid journal file count.");
        var images = new List<Image>(); var names = new HashSet<string>(StringComparer.Ordinal); long total = 0;
        for (var i = 0; i < count; i++)
        {
            var name = String(); if (!ManagedName(name) || !names.Add(name)) throw new CurioException("Unsafe/duplicate journal target.");
            var size = Number64();
            if (size < -1 || size > HardBytes - total || size > stream.Length - stream.Position) throw new CurioException("Invalid journal image length.");
            byte[]? data = null;
            if (size >= 0)
            {
                total += size; data = new byte[(int)size]; stream.ReadExactly(data);
                if (name.EndsWith(".dat", StringComparison.Ordinal) && size % CurioPage.PageSize != 0) throw new CurioException("Misaligned journal page image.");
            }
            images.Add(new(name, data));
        }
        if (stream.Position != stream.Length) throw new CurioException("Trailing journal bytes.");
        return new(work, images.ToArray(), null, 0);
    }
    static void ValidateWorkspaceName(string name)
    {
        if (name.Length != 49 || !name.StartsWith("transaction-work-", StringComparison.Ordinal) ||
            !Guid.TryParseExact(name.AsSpan(17), "N", out _)) throw new CurioException("Unsafe journal workspace.");
    }
    static void Publish(string root, Image[] images)
    {
        // Validate every target before publishing the first, including replay on a partially published database.
        foreach (var image in images)
        {
            var path = Path.Combine(root, image.Name);
            if (Path.Exists(path) || new FileInfo(path).LinkTarget is not null) Regular(path);
        }
        foreach (var image in images)
        {
            var path = Path.Combine(root, image.Name);
            if (image.Bytes is null)
            { File.Delete(path); CurioTransactionDiagnostics.Reached("live-file-deleted", image.Name); continue; }
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            CurioTransactionDiagnostics.Reached("live-file-truncated", image.Name);
            stream.Write(image.Bytes); CurioTransactionDiagnostics.Reached("live-image-written", image.Name);
            CurioDurability.ForceFile(stream, "live-image:" + image.Name); CurioTransactionDiagnostics.Reached("live-image-forced", image.Name);
        }
        CurioDurability.ForceDirectory(root, "live-images-published");
    }
    static void CleanupWorkspace(string root, string name)
    {
        var files = ValidateWorkspace(root, name);
        foreach (var file in files)
        { File.Delete(file); CurioTransactionDiagnostics.Reached("workspace-file-deleted", Path.GetFileName(file)); }
        var path = Path.Combine(root, name);
        if (Directory.Exists(path))
        {
            CurioDurability.ForceDirectory(path, "workspace-entries-removed");
            Directory.Delete(path); CurioTransactionDiagnostics.Reached("workspace-deleted", name);
        }
        CurioDurability.ForceDirectory(root, "workspace-removed");
    }
    internal static void Recover(string root)
    {
        var redo = Path.Combine(root, Redo); var prepare = Path.Combine(root, Prepare);
        var intent = Path.Combine(root, Intent); var claim = Path.Combine(root, Claim);
        CurioTransactionDiagnostics.Reached("recovery-started");
        _ = ReadCheckpoint(root);
        var checkpointNext = Path.Combine(root, CheckpointNext);
        if (Exists(checkpointNext) && !Exists(redo)) throw new CurioException("Checkpoint staging without redo authority; refusing cleanup.");
        var pending = Exists(redo) || Exists(prepare) || Exists(intent) || Exists(claim) || Exists(checkpointNext);
        if (pending) CurioDurability.RequireSupported();
        if ((Exists(intent) && Exists(claim)) || (Exists(redo) && Exists(prepare)) ||
            (Exists(claim) && (Exists(redo) || Exists(prepare))))
            throw new CurioException("Conflicting transaction state; refusing speculative recovery.");
        if (Exists(redo))
        {
            var decision = ReadDecision(redo); VerifyIntent(root, decision.Workspace);
            ValidateWorkspace(root, decision.Workspace); // Reject unsafe/unknown cleanup paths before live publication.
            var checkpointed = CheckpointCovers(root, decision);
            CurioDurability.ForceExistingFile(redo, "recovery-redo-content");
            CurioDurability.ForceDirectory(root, "redo-published");
            if (!checkpointed) { PublishDecision(root, decision); SaveCheckpoint(root, decision); }
            else
            {
                // A previously forced checkpoint proves this exact decision was fully published.
                CurioDurability.ForceExistingFile(Path.Combine(root, CheckpointName), "recovery-checkpoint-content");
                CurioDurability.ForceDirectory(root, "checkpoint-published");
                if (Exists(checkpointNext)) throw new CurioException("Unexpected staging beside completed checkpoint; refusing cleanup.");
            }
            CleanupWorkspace(root, decision.Workspace);
            RemoveIntent(root, decision.Workspace);
            File.Delete(redo); CurioTransactionDiagnostics.Reached("decision-deleted", Redo);
            CurioDurability.ForceDirectory(root, "decision-removed"); return;
        }
        if (Exists(intent))
        {
            var workspace = ReadIntent(intent);
            // A valid ownership proof was published before copying. No redo means no live publication,
            // so even a torn preparation is safely aborted without decoding/guessing its payload.
            AbortOwned(root, workspace); return;
        }
        if (Exists(claim))
        {
            var workspace = ReadIntent(claim);
            if (Exists(Path.Combine(root, workspace))) throw new CurioException("Workspace exists before ownership publication; refusing to claim it.");
            File.Delete(claim); CurioTransactionDiagnostics.Reached("claim-deleted", Claim);
            CurioDurability.ForceDirectory(root, "claim-removed"); return;
        }
        if (Exists(prepare))
        {
            // Compatibility with legacy transactions: only a complete validated journal identifies ownership.
            var abandoned = ReadDecision(prepare);
            CleanupWorkspace(root, abandoned.Workspace); File.Delete(prepare);
            CurioTransactionDiagnostics.Reached("prepare-deleted", Prepare);
            CurioDurability.ForceDirectory(root, "abort-prepare-removed"); return;
        }
        // A process may have died after deleting redo but before forcing that deletion. Fence the
        // clean namespace before allowing later operations, so an obsolete decision cannot resurface.
        if (CurioDurability.SupportedPlatform) CurioDurability.ForceDirectory(root, "open-clean-state");
    }
}
