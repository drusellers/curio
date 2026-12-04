using System.Security.Cryptography;
using System.Text;

namespace ACM.Curio;

public sealed partial class CurioTransaction
{
    const string Intent = "transaction.intent", Claim = "transaction.claim";
    static readonly byte[] IntentMagic = "CURINT01"u8.ToArray(), IntentFooter = "OWNED001"u8.ToArray();

    static bool Exists(string path) => Path.Exists(path) || new FileInfo(path).LinkTarget is not null;
    static void WriteIntent(string root, string workspace, ref bool claimCreated, ref bool intentPublished)
    {
        ValidateWorkspaceName(workspace);
        if (Exists(Path.Combine(root, workspace))) throw new CurioException("Workspace path already exists; refusing to claim it.");
        var payload = IntentMagic.Concat(Encoding.ASCII.GetBytes(workspace)).ToArray();
        using (var file = new FileStream(Path.Combine(root, Claim), FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            claimCreated = true;
            CurioTransactionDiagnostics.Reached("claim-created", Claim);
            file.Write(IntentMagic);
            CurioTransactionDiagnostics.Reached("claim-prefix-written", Claim);
            file.Write(payload.AsSpan(8)); file.Write(SHA256.HashData(payload)); file.Write(IntentFooter);
            file.Flush(); // Drain the managed buffer before the distinct disk-force boundary.
            CurioTransactionDiagnostics.Reached("claim-complete-written", Claim);
            CurioDurability.ForceFile(file, "ownership-content");
            CurioTransactionDiagnostics.Reached("claim-forced", Claim);
        }
        File.Move(Path.Combine(root, Claim), Path.Combine(root, Intent));
        intentPublished = true;
        CurioTransactionDiagnostics.Reached("intent-published", Intent);
        CurioDurability.ForceDirectory(root, "ownership-published");
    }
    static string ReadIntent(string path)
    {
        Regular(path);
        if (new FileInfo(path).Length != 97) throw new CurioException("Unidentifiable transaction ownership record; refusing cleanup.");
        var bytes = File.ReadAllBytes(path);
        if (!bytes.AsSpan(0, 8).SequenceEqual(IntentMagic) || !bytes.AsSpan(89, 8).SequenceEqual(IntentFooter) ||
            !CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes.AsSpan(0, 57)), bytes.AsSpan(57, 32)))
            throw new CurioException("Corrupt/unsupported transaction ownership record; refusing cleanup.");
        var workspace = Encoding.ASCII.GetString(bytes, 8, 49); ValidateWorkspaceName(workspace);
        return workspace;
    }
    static void VerifyIntent(string root, string workspace)
    {
        if (Exists(Path.Combine(root, Claim))) throw new CurioException("Conflicting transaction ownership records.");
        if (Exists(Path.Combine(root, Intent)) && ReadIntent(Path.Combine(root, Intent)) != workspace)
            throw new CurioException("Journal and ownership record identify different workspaces.");
    }
    static void RemoveIntent(string root, string workspace)
    {
        var path = Path.Combine(root, Intent);
        if (Exists(path))
        {
            if (ReadIntent(path) != workspace) throw new CurioException("Wrong workspace ownership; refusing cleanup.");
            File.Delete(path); CurioTransactionDiagnostics.Reached("intent-deleted", Intent);
        }
        CurioDurability.ForceDirectory(root, "intent-removed");
    }

    static string[] ValidateWorkspace(string root, string name)
    {
        ValidateWorkspaceName(name); var path = Path.Combine(root, name); var info = new DirectoryInfo(path);
        if (info.LinkTarget is not null || (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0) ||
            (Exists(path) && !info.Exists)) throw new CurioException("Unsafe transaction workspace path.");
        if (!info.Exists) return Array.Empty<string>();
        var files = new List<string>();
        foreach (var child in Directory.EnumerateFileSystemEntries(path))
        {
            if (files.Count == HardFiles + 65) throw new CurioException("Workspace cleanup entry limit exceeded.");
            var file = Path.GetFileName(child);
            var temporary = file.Length == 48 && file.StartsWith("index-build-", StringComparison.Ordinal) &&
                file.EndsWith(".tmp", StringComparison.Ordinal) && Guid.TryParseExact(file.AsSpan(12, 32), "N", out _);
            if (file != "primary.dat" && !ManagedName(file) && !temporary)
                throw new CurioException("Unknown workspace entry preserved: " + file);
            Regular(child); files.Add(child);
        }
        return files.Order(StringComparer.Ordinal).ToArray();
    }
    static void AbortOwned(string root, string workspace)
    {
        VerifyIntent(root, workspace);
        var prepare = Path.Combine(root, Prepare);
        if (Exists(prepare)) Regular(prepare);
        CleanupWorkspace(root, workspace);
        if (Exists(prepare)) { File.Delete(prepare); CurioTransactionDiagnostics.Reached("prepare-deleted", Prepare); }
        CurioDurability.ForceDirectory(root, "abort-prepare-removed");
        RemoveIntent(root, workspace); // Ownership proof is last to disappear during abort.
    }
}
