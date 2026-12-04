using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ACM.Curio.Parsing;
using ACM.Curio.Sql;
using ACM.Curio.Sql.Execution;
using Microsoft.AspNetCore.Http;

namespace ACM.Curio.Cli.Documentation;

/// <summary>Bounded same-origin syntax inspection and demo-schema EXPLAIN; never executes SQL or opens user databases.</summary>
internal sealed class SqlPlaygroundApi : IDisposable
{
    internal const int MaxBodyBytes = 262_144;
    readonly SemaphoreSlim _slots = new(2);
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, MaxDepth = 256,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    internal Task<IResult> HandleAsync(HttpContext context) => HandleAsync(context, explain: false);
    internal Task<IResult> HandleExplainAsync(HttpContext context) => HandleAsync(context, explain: true);

    async Task<IResult> HandleAsync(HttpContext context, bool explain)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!SameOrigin(context.Request)) return Failure(403, "origin", "Use the playground from this docs server's own loopback origin.");
        if (!string.Equals(context.Request.ContentType, "text/plain; charset=utf-8", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(context.Request.ContentType, "text/plain", StringComparison.OrdinalIgnoreCase))
            return Failure(415, "mediaType", "Send SQL as text/plain UTF-8.");
        if (context.Request.ContentLength > MaxBodyBytes) return Failure(413, "size", "SQL request body is too large.");
        if (!await _slots.WaitAsync(0, context.RequestAborted)) return Failure(429, "busy", "Two playground requests are already active; try again shortly.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            using var reader = new StreamReader(context.Request.Body, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            var source = new StringBuilder(); var buffer = new char[4096];
            int count;
            while ((count = await reader.ReadAsync(buffer, deadline.Token)) != 0)
            {
                if (source.Length + count > 65_536) return Failure(413, "size", "SQL is limited to 65,536 UTF-16 code units.");
                source.Append(buffer, 0, count);
            }
            var sql = source.ToString();
            var parsed = SqlParser.Parse(sql, cancellationToken: deadline.Token);
            if (!parsed.Success)
                return Results.Json(new { success = false, error = new { kind = "syntax", message = parsed.Error!.ToString(),
                    parsed.Error.Offset, parsed.Error.Line, parsed.Error.Column, parsed.Error.Expected }, statistics = parsed.Statistics }, JsonOptions, statusCode: 400);
            if (explain)
            {
                try
                {
                    var explanation = SqlExplainDemo.Explain(parsed.Value, deadline.Token);
                    return Results.Json(new { success = true, schema = "demo", explanation, ast = parsed.Value, statistics = parsed.Statistics }, JsonOptions);
                }
                catch (SqlBindingException ex)
                {
                    var (line, column) = Position(sql, ex.Span.Start);
                    return Results.Json(new { success = false, error = new { kind = "binding", message = ex.Message,
                        offset = ex.Span.Start, length = ex.Span.Length, line, column }, ast = parsed.Value, statistics = parsed.Statistics }, JsonOptions, statusCode: 422);
                }
            }
            return Results.Json(new { success = true, ast = parsed.Value, statistics = parsed.Statistics }, JsonOptions);
        }
        catch (DecoderFallbackException) { return Failure(400, "encoding", "SQL must be valid UTF-8."); }
        catch (BadHttpRequestException ex) when (ex.StatusCode == 413) { return Failure(413, "size", "SQL request body is too large."); }
        catch (Exception ex) when (ex is PegLimitException or SqlSyntaxLimitException) { return Failure(422, "limit", ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CurioException)
        { return Failure(503, "demoUnavailable", "The isolated demo catalog is unavailable; try again shortly."); }
        catch (OperationCanceledException)
        { return Failure(context.RequestAborted.IsCancellationRequested ? 499 : 408, "cancelled", "Playground request cancelled or timed out; simplify the input and try again."); }
        finally { _slots.Release(); }
    }
    static (int Line, int Column) Position(string source, int offset)
    {
        var line = 1; var column = 1;
        for (var index = 0; index < offset; index++)
        {
            if (source[index] == '\r')
            {
                line++; column = 1;
                if (index + 1 < offset && source[index + 1] == '\n') index++;
            }
            else if (source[index] == '\n') { line++; column = 1; }
            else column++;
        }
        return (line, column);
    }
    static IResult Failure(int status, string kind, string message) => Results.Json(new { success = false, error = new { kind, message } }, JsonOptions, statusCode: status);
    static bool SameOrigin(HttpRequest request)
    {
        var port = request.Host.Port ?? (request.Scheme == "https" ? 443 : 80);
        if (request.Host.Host is not ("127.0.0.1" or "localhost") || port != request.HttpContext.Connection.LocalPort) return false;
        if (request.Headers.Origin.Count != 1 || !Uri.TryCreate(request.Headers.Origin[0], UriKind.Absolute, out var origin)) return false;
        if (origin.Scheme != request.Scheme || origin.Host != request.Host.Host || origin.Port != port || origin.AbsolutePath != "/" ||
            origin.Query.Length != 0 || origin.Fragment.Length != 0 || origin.UserInfo.Length != 0) return false;
        var site = request.Headers["Sec-Fetch-Site"];
        return site.Count == 0 || (site.Count == 1 && site[0] == "same-origin");
    }
    public void Dispose() => _slots.Dispose();
}
