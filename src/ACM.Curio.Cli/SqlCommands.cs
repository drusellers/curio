using System.Text.Json;
using System.Text.Json.Serialization;
using ACM.Curio.Parsing;
using ACM.Curio.Sql;

namespace ACM.Curio.Cli;

internal static class SqlCommands
{
    internal static int Run(string[] args, TextWriter output, TextWriter error, CancellationToken cancellation)
    {
        const string usage = "Usage: mise cli sql parse \"<one SQL statement>\" (syntax only; no database is opened)";
        if (args.Length == 0 || args is ["--help"] or ["-h"])
        { output.WriteLine(usage); return 0; }
        if (args is not ["parse", var source])
        { error.WriteLine("Error: expected sql parse and one SQL text argument."); error.WriteLine(usage); return 2; }
        try
        {
            var result = SqlParser.Parse(source, cancellationToken: cancellation);
            if (!result.Success) { error.WriteLine($"Error: {result.Error}"); return 2; }
            var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, MaxDepth = 256 };
            options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
            var json = JsonSerializer.Serialize(new { ast = result.Value, statistics = result.Statistics }, options);
            output.WriteLine(json); return 0;
        }
        catch (Exception ex) when (ex is PegLimitException or SqlSyntaxLimitException)
        { error.WriteLine($"Error: {ex.Message}"); return 2; }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        { error.WriteLine("Error: SQL parsing cancelled."); return 1; }
    }
}
