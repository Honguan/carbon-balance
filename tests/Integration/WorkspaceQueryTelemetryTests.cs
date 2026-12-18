using System.Diagnostics.Metrics;
using CarbonFootprint.Infrastructure.Persistence;
using CarbonFootprint.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CarbonFootprint.Integration.Tests;

public sealed class WorkspaceQueryTelemetryTests
{
    [Theory]
    [InlineData("/Workspace/lifecycle", 2)]
    [InlineData("/Reports", 0)]
    public async Task WorkspaceRequests_RecordDatabaseCommandCountAndDuration(string path, int expectedQueries)
    {
        var http = new DefaultHttpContext();
        http.Request.Path = path;
        http.Request.RouteValues["section"] = "lifecycle";
        var telemetry = new WorkspaceQueryTelemetry(new HttpContextAccessor { HttpContext = http });
        var options = new DbContextOptionsBuilder<CarbonFootprintDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("CARBON_TEST_DB_CONNECTION") ?? throw new InvalidOperationException("Isolated database required"))
            .UseSnakeCaseNamingConvention().AddInterceptors(telemetry).Options;
        var counts = new List<(int Value, string? Section)>();
        var durations = new List<double>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Meter.Name == WorkspaceQueryTelemetry.MeterName) meterListener.EnableMeasurementEvents(instrument, http);
            }
        };
        // State ties measurements to this test's request, so parallel tests cannot leak in.
        listener.SetMeasurementEventCallback<int>((_, value, tags, state) =>
        {
            if (ReferenceEquals(state, http)) lock (counts) counts.Add((value, tags.ToArray().Single(tag => tag.Key == "section").Value?.ToString()));
        });
        listener.SetMeasurementEventCallback<double>((_, value, _, state) =>
        {
            if (ReferenceEquals(state, http)) lock (durations) durations.Add(value);
        });
        listener.Start();

        await WorkspaceQueryTelemetry.MeasureAsync(http, async _ =>
        {
            await using var db = new CarbonFootprintDbContext(options, new Scope(Guid.NewGuid()));
            await db.Units.AsNoTracking().CountAsync();
            await db.InventoryProjectVersions.AsNoTracking().AnyAsync();
        }, NullLogger.Instance);

        if (expectedQueries == 0)
        {
            Assert.DoesNotContain(counts, item => item.Value > 0);
            return;
        }
        Assert.Contains((expectedQueries, "lifecycle"), counts);
        Assert.Contains(durations, value => value >= 0d);
    }

    private sealed record Scope(Guid Id) : IOrganizationScope { public Guid? OrganizationId => Id; }
}
