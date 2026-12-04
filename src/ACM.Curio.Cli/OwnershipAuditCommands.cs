using System.Globalization;

namespace ACM.Curio.Cli;

/// <summary>Separate from ordinary database commands: no connection/directory/primary bootstrap.</summary>
internal static class OwnershipAuditCommands
{
    internal static int Run(string[] args, TextWriter output, TextWriter error)
    {
        try
        {
            const string usage = "Use <existing-directory> audit [--max-files n] [--max-pages n] [--max-definitions n]. Read-only; no repair.";
            if (args.Length < 2 || string.IsNullOrWhiteSpace(args[0])) throw new UsageException(usage);
            var budget = new CurioAuditBudget(); var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 2; i < args.Length; i += 2)
            {
                var option = args[i];
                if (option is not ("--max-files" or "--max-pages" or "--max-definitions") ||
                    !seen.Add(option) || i + 1 == args.Length ||
                    !int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value <= 0)
                    throw new UsageException(usage);
                budget = option switch
                {
                    "--max-files" => budget with { MaxFiles = value },
                    "--max-pages" => budget with { MaxCatalogPages = value },
                    _ => budget with { MaxDefinitions = value },
                };
            }
            var report = CurioOwnershipAudit.Inspect(args[0], budget);
            CliApplication.Json(output, report);
            return report.Complete && !report.HasFindings ? 0 : 1;
        }
        catch (UsageException ex) { error.WriteLine($"Error: {ex.Message}"); return 2; }
        catch (Exception ex) when (ex is CurioException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { error.WriteLine($"Error: {ex.Message}"); return 1; }
    }
}
