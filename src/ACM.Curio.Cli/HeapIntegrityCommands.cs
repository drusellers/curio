using System.Globalization;

namespace ACM.Curio.Cli;

internal static class HeapIntegrityCommands
{
    internal static int Run(string[] args, TextWriter output, TextWriter error)
    {
        try
        {
            const string usage = "Use <existing-directory> check-heap <table> [--max-pages n] [--max-slots n] [--max-bytes n] [--max-issues n].";
            if (args.Length < 3) throw new UsageException(usage);
            try { CurioTableSchema.ValidateName(args[2]); }
            catch (CurioException ex) { throw new UsageException(ex.Message); }
            var budget = new CurioHeapBudget(); var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 3; i < args.Length; i += 2)
            {
                var option = args[i];
                if (option is not ("--max-pages" or "--max-slots" or "--max-bytes" or "--max-issues") ||
                    !seen.Add(option) || i + 1 == args.Length ||
                    !long.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
                    value <= 0 || (option != "--max-bytes" && value > int.MaxValue)) throw new UsageException(usage);
                budget = option switch
                {
                    "--max-pages" => budget with { MaxPages = (int)value }, "--max-slots" => budget with { MaxSlots = (int)value },
                    "--max-bytes" => budget with { MaxBytes = value }, _ => budget with { MaxIssues = (int)value },
                };
            }
            var report = CurioHeapIntegrity.Inspect(args[0], args[2], budget);
            CliApplication.Json(output, report); return report.Complete && !report.HasFindings ? 0 : 1;
        }
        catch (UsageException ex) { error.WriteLine(ex.Message); return 2; }
        catch (Exception ex) when (ex is CurioException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { error.WriteLine(ex.Message); return 1; }
    }
}
