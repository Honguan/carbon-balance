using System.Data.Common;
using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CarbonFootprint.Web.Services;

/// <summary>Counts database commands and their duration per Workspace request, for the query budgets in ADR 0011.</summary>
public sealed class WorkspaceQueryTelemetry(IHttpContextAccessor accessor) : DbCommandInterceptor
{
    public const string MeterName = "CarbonFootprint.Workspace";
    private static readonly Meter Meter = new(MeterName);
    private static readonly Histogram<int> QueryCount = Meter.CreateHistogram<int>("carbon.workspace.db.queries", "{query}");
    private static readonly Histogram<double> QueryDuration = Meter.CreateHistogram<double>("carbon.workspace.db.duration", "ms");
    private static readonly object Key = new();

    private sealed class Tally
    {
        public int Count;
        public long Ticks;
    }

    public static async Task MeasureAsync(HttpContext context, RequestDelegate next, ILogger logger)
    {
        if (!context.Request.Path.StartsWithSegments("/Workspace"))
        {
            await next(context);
            return;
        }
        var tally = new Tally();
        context.Items[Key] = tally;
        try
        {
            await next(context);
        }
        finally
        {
            var section = new KeyValuePair<string, object?>("section", context.GetRouteValue("section")?.ToString() ?? "default");
            var method = new KeyValuePair<string, object?>("http.request.method", context.Request.Method);
            var milliseconds = TimeSpan.FromTicks(Interlocked.Read(ref tally.Ticks)).TotalMilliseconds;
            QueryCount.Record(tally.Count, section, method);
            QueryDuration.Record(milliseconds, section, method);
            logger.LogDebug("Workspace {Method} {Section}: {QueryCount} database commands in {QueryMilliseconds:F1} ms",
                context.Request.Method, section.Value, tally.Count, milliseconds);
        }
    }

    private void Record(CommandExecutedEventData eventData)
    {
        if (accessor.HttpContext?.Items[Key] is not Tally tally) return;
        Interlocked.Increment(ref tally.Count);
        Interlocked.Add(ref tally.Ticks, eventData.Duration.Ticks);
    }

    public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    {
        Record(eventData);
        return result;
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        Record(eventData);
        return new(result);
    }

    public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
    {
        Record(eventData);
        return result;
    }

    public override ValueTask<int> NonQueryExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Record(eventData);
        return new(result);
    }

    public override object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result)
    {
        Record(eventData);
        return result;
    }

    public override ValueTask<object?> ScalarExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, object? result, CancellationToken cancellationToken = default)
    {
        Record(eventData);
        return new(result);
    }
}
