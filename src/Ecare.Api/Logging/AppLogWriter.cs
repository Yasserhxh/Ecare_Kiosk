using System.Data;
using System.Data.Common;
using System.Reflection;
using Dapper;
using Ecare.Shared;

namespace Ecare.Api.Logging;

public interface IAppLogWriter
{
    /// <summary>Écrit l'erreur dans dbo.Ecare_AppLogs. Ne lève jamais d'exception.</summary>
    Task WriteErrorAsync(AppErrorLog log, CancellationToken ct);
}

/// <summary>
/// Écriture des erreurs d'endpoints dans dbo.Ecare_AppLogs (même table que les pesées et le parking).
/// Un échec d'écriture est seulement signalé dans les logs applicatifs : il ne doit jamais
/// remplacer l'erreur d'origine.
/// </summary>
public sealed class AppLogWriter : IAppLogWriter
{
    private const string Source = "Ecare";

    private const string InsertSql = """
        INSERT INTO dbo.Ecare_AppLogs
        (
            Source, Handler, Hostname, Environment, AppVersion,
            TraceId, Event, Stage,
            Url, HttpMethod, StatusCode, IsSuccess, ElapsedMs,
            PayloadJson,
            ExceptionType, ExceptionMessage, ExceptionStackTrace
        )
        VALUES
        (
            @Source, @Handler, @Hostname, @Environment, @AppVersion,
            @TraceId, @Event, @Stage,
            @Url, @HttpMethod, @StatusCode, 0, @ElapsedMs,
            @PayloadJson,
            @ExceptionType, @ExceptionMessage, @ExceptionStackTrace
        );
        """;

    private static readonly string? AppVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString();

    private readonly IDbConnectionFactory _connections;
    private readonly ILogger<AppLogWriter> _logger;

    public AppLogWriter(IDbConnectionFactory connections, ILogger<AppLogWriter> logger)
    {
        _connections = connections;
        _logger = logger;
    }

    public async Task WriteErrorAsync(AppErrorLog log, CancellationToken ct)
    {
        try
        {
            using var conn = _connections.Create();
            if (conn is DbConnection db)
                await db.OpenAsync(ct);
            else if (conn.State != ConnectionState.Open)
                conn.Open();

            await conn.ExecuteAsync(new CommandDefinition(InsertSql, new
            {
                Source,
                log.Handler,
                Hostname = Environment.MachineName,
                Environment = System.Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"),
                AppVersion,
                log.TraceId,
                log.Event,
                Stage = "ERROR",
                log.Url,
                log.HttpMethod,
                log.StatusCode,
                log.ElapsedMs,
                log.PayloadJson,
                log.ExceptionType,
                log.ExceptionMessage,
                log.ExceptionStackTrace
            }, cancellationToken: ct));
        }
        catch (Exception writeError)
        {
            _logger.LogWarning(writeError, "Écriture dbo.Ecare_AppLogs impossible pour {Handler} {Event}", log.Handler, log.Event);
        }
    }
}
