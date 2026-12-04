using System.Security.Cryptography;

namespace ACM.Curio;

public sealed partial class CurioTransaction
{
    static void PublishDecision(string root, Decision decision)
    {
        if (decision.Images is not null) { Publish(root, decision.Images); return; }
        var files = decision.Files!;
        // Check every target and every retained-page digest before the first write/delete.
        foreach (var file in files)
        {
            var path = Path.Combine(root, file.Name);
            if (Exists(path)) Regular(path);
            if (!file.Pages.Any(page => page.Retained)) continue;
            Regular(path);
            using var original = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var data = new byte[CurioPage.PageSize];
            foreach (var page in file.Pages.Where(page => page.Retained))
            {
                var offset = (long)page.Number * CurioPage.PageSize;
                if (original.Length < offset + page.Length) throw new CurioException("Missing retained page: " + file.Name + ":" + page.Number);
                original.Position = offset; original.ReadExactly(data.AsSpan(0, page.Length));
                if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(data.AsSpan(0, page.Length)), page.Data))
                    throw new CurioException("Retained page checksum mismatch: " + file.Name + ":" + page.Number);
            }
        }
        foreach (var file in files)
        {
            var path = Path.Combine(root, file.Name);
            if (file.Length < 0)
            { File.Delete(path); CurioTransactionDiagnostics.Reached("live-file-deleted", file.Name); continue; }
            var changed = file.Pages.Any(page => !page.Retained) || !File.Exists(path) || new FileInfo(path).Length != file.Length;
            if (!changed)
            {
                // Retained bytes may originate in ordinary non-transactional writes: force them too.
                CurioDurability.ForceExistingFile(path, "live-image:" + file.Name);
                CurioTransactionDiagnostics.Reached("live-image-forced", file.Name); continue;
            }
            using var output = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            output.SetLength(file.Length); CurioTransactionDiagnostics.Reached("live-file-sized", file.Name);
            foreach (var page in file.Pages.Where(page => !page.Retained))
            {
                output.Position = (long)page.Number * CurioPage.PageSize;
                var prefix = page.Data.Length / 2;
                output.Write(page.Data.AsSpan(0, prefix)); output.Flush();
                CurioTransactionDiagnostics.Reached("live-page-prefix-written", file.Name);
                output.Write(page.Data.AsSpan(prefix)); output.Flush();
                CurioTransactionDiagnostics.Reached("live-page-written", file.Name);
            }
            CurioTransactionDiagnostics.Reached("live-image-written", file.Name);
            CurioDurability.ForceFile(output, "live-image:" + file.Name);
            CurioTransactionDiagnostics.Reached("live-image-forced", file.Name);
        }
        CurioDurability.ForceDirectory(root, "live-images-published");
    }
}
