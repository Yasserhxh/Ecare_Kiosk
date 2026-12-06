using System.Diagnostics;
using System.Text.Json;

namespace Ecare.Api.Logging;

/// <summary>
/// Erreur serveur d'un endpoint, à écrire dans dbo.Ecare_AppLogs (06/12/2026) : sans cette trace,
/// une erreur 500 (ex. page « Documents » le 04/12 à 15:44) ne laisse aucun détail exploitable.
/// </summary>
public sealed record AppErrorLog(
    string Handler,
    string Event,
    string? Url,
    string? HttpMethod,
    int StatusCode,
    long ElapsedMs,
    string? TraceId,
    string? PayloadJson,
    string? ExceptionType,
    string? ExceptionMessage,
    string? ExceptionStackTrace)
{
    public const int MaxMessageLength = 4_000;
    public const int MaxPayloadLength = 50_000;

    public static AppErrorLog ForRequest(string handler, string evt, HttpContext context, long elapsedMs, Exception exception)
    {
        var request = context.Request;
        var query = request.Query.ToDictionary(kv => kv.Key, kv => kv.Value.ToString());

        return new AppErrorLog(
            handler,
            evt,
            $"{request.Path}{request.QueryString}",
            request.Method,
            StatusCodes.Status500InternalServerError,
            elapsedMs,
            Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier,
            Truncate(JsonSerializer.Serialize(query), MaxPayloadLength),
            exception.GetType().FullName,
            Truncate(exception.Message, MaxMessageLength),
            exception.ToString());
    }

    /// <summary>Une requête abandonnée par le navigateur (page quittée) n'est pas une erreur serveur.</summary>
    public static bool ShouldLog(Exception exception, CancellationToken requestAborted) =>
        !(exception is OperationCanceledException && requestAborted.IsCancellationRequested);

    private static string? Truncate(string? value, int max) =>
        value is null || value.Length <= max ? value : value[..max];
}
