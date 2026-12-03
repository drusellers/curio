using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ACM.Curio.Parsing;
using ACM.Curio.Sql;
using Microsoft.AspNetCore.Http;

namespace ACM.Curio.Cli.Documentation;

/// <summary>Loopback, same-origin syntax inspection only. No connection, filesystem, or execution API.</summary>
internal sealed class SqlPlaygroundApi : IDisposable
{
    internal const int MaxBodyBytes = 262_144;
    readonly SemaphoreSlim _slots = new(2);
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, MaxDepth = 256,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    internal async Task<IResult> HandleAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!SameOrigin(context.Request)) return Failure(403, "origin", "Use the playground from this docs server's own loopback origin.");
        if (!string.Equals(context.Request.ContentType, "text/plain; charset=utf-8", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(context.Request.ContentType, "text/plain", StringComparison.OrdinalIgnoreCase))
            return Failure(415, "mediaType", "Send SQL as text/plain UTF-8.");
        if (context.Request.ContentLength > MaxBodyBytes) return Failure(413, "size", "SQL request body is too large.");
        if (!await _slots.WaitAsync(0, context.RequestAborted)) return Failure(429, "busy", "Two parse requests are already active; try again shortly.");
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
            var parsed = SqlParser.Parse(source.ToString(), cancellationToken: deadline.Token);
            if (!parsed.Success)
                return Results.Json(new { success = false, error = new { kind = "syntax", message = parsed.Error!.ToString(),
                    parsed.Error.Offset, parsed.Error.Line, parsed.Error.Column, parsed.Error.Expected }, statistics = parsed.Statistics }, JsonOptions, statusCode: 400);
            return Results.Json(new { success = true, ast = parsed.Value, statistics = parsed.Statistics }, JsonOptions);
        }
        catch (DecoderFallbackException) { return Failure(400, "encoding", "SQL must be valid UTF-8."); }
        catch (BadHttpRequestException ex) when (ex.StatusCode == 413) { return Failure(413, "size", "SQL request body is too large."); }
        catch (Exception ex) when (ex is PegLimitException or SqlSyntaxLimitException) { return Failure(422, "limit", ex.Message); }
        catch (OperationCanceledException)
        { return Failure(context.RequestAborted.IsCancellationRequested ? 499 : 408, "cancelled", "Parse request cancelled or timed out; simplify the input and try again."); }
        finally { _slots.Release(); }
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
