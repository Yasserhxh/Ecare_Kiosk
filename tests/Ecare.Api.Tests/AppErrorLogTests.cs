using System.Data;
using Ecare.Api.Logging;
using Ecare.Shared;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ecare.Api.Tests;

/// <summary>
/// Page « Documents » (/api/legend-documents) : une erreur serveur doit laisser une trace dans
/// dbo.Ecare_AppLogs (route, filtres, durée, exception) sans jamais casser la requête.
/// </summary>
public class AppErrorLogTests
{
    private static HttpContext Request(string path, string query)
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = "GET";
        ctx.Request.Path = path;
        ctx.Request.QueryString = new QueryString(query);
        ctx.TraceIdentifier = "trace-123";
        return ctx;
    }

    [Fact]
    public void ForRequest_ReprendRouteFiltresDureeEtException()
    {
        var ex = new InvalidOperationException("boom", new TimeoutException("sql timeout"));

        var log = AppErrorLog.ForRequest("LegendDocuments", "LEGEND_DOCUMENTS_FAILED",
            Request("/api/legend-documents", "?MaxStep=5&DateTo=2026-12-04T23:59:59.999Z"), 1234, ex);

        Assert.Equal("LegendDocuments", log.Handler);
        Assert.Equal("LEGEND_DOCUMENTS_FAILED", log.Event);
        Assert.Equal("/api/legend-documents?MaxStep=5&DateTo=2026-12-04T23:59:59.999Z", log.Url);
        Assert.Equal("GET", log.HttpMethod);
        Assert.Equal(StatusCodes.Status500InternalServerError, log.StatusCode);
        Assert.Equal(1234, log.ElapsedMs);
        Assert.Equal("trace-123", log.TraceId);
        Assert.Contains("\"MaxStep\":\"5\"", log.PayloadJson);
        Assert.Equal(typeof(InvalidOperationException).FullName, log.ExceptionType);
        Assert.Equal("boom", log.ExceptionMessage);
        Assert.Contains("sql timeout", log.ExceptionStackTrace);
    }

    [Fact]
    public void ForRequest_MessageTropLong_EstTronque()
    {
        var ex = new Exception(new string('x', AppErrorLog.MaxMessageLength + 500));

        var log = AppErrorLog.ForRequest("H", "E", Request("/x", ""), 1, ex);

        Assert.Equal(AppErrorLog.MaxMessageLength, log.ExceptionMessage!.Length);
    }

    [Fact]
    public void ShouldLog_RequeteAnnuleeParLeClient_NeJournalisePas()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.False(AppErrorLog.ShouldLog(new OperationCanceledException(cts.Token), cts.Token));
    }

    [Fact]
    public void ShouldLog_ErreurServeur_Journalise()
    {
        Assert.True(AppErrorLog.ShouldLog(new InvalidOperationException("boom"), CancellationToken.None));
        Assert.True(AppErrorLog.ShouldLog(new TaskCanceledException("délai SQL"), CancellationToken.None));
    }

    [Fact]
    public async Task WriteErrorAsync_BaseIndisponible_NeLevePasDException()
    {
        var logger = new CapturingLogger();
        var writer = new AppLogWriter(new FailingConnectionFactory(), logger);
        var log = AppErrorLog.ForRequest("H", "E", Request("/x", ""), 1, new Exception("boom"));

        await writer.WriteErrorAsync(log, CancellationToken.None);

        Assert.Contains(logger.Levels, l => l == LogLevel.Warning);
    }

    private sealed class FailingConnectionFactory : IDbConnectionFactory
    {
        public IDbConnection Create() => throw new InvalidOperationException("SQL indisponible");
    }

    private sealed class CapturingLogger : ILogger<AppLogWriter>
    {
        public List<LogLevel> Levels { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => NullLogger.Instance.BeginScope(state);
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Levels.Add(logLevel);
    }
}
