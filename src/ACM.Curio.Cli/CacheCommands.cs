using System.Globalization;

namespace ACM.Curio.Cli;

internal static class CacheCommands
{
    internal static Action<CurioConnection, TextWriter> Parse(string[] args)
    {
        if (args.Length == 3 && args[2] == "stats")
            return (connection, output) => CliApplication.Json(output, connection.BufferPool.Stats);
        if (args.Length == 5 && args[2] == "demo" &&
            uint.TryParse(args[3], NumberStyles.None, CultureInfo.InvariantCulture, out var page) &&
            int.TryParse(args[4], NumberStyles.None, CultureInfo.InvariantCulture, out var reads) && reads is >= 1 and <= 100000)
            return (connection, output) =>
            {
                for (var index = 0; index < reads; index++) connection.Read(page);
                CliApplication.Json(output, connection.BufferPool.Stats);
            };
        throw new UsageException("Use cache stats or cache demo <primary-page> <reads:1..100000>. Cache lifetime is one connection/invocation.");
    }
}
