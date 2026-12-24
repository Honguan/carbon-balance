using System.Text.Json;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CarbonFootprint.Integration.Tests;

/// <summary>The cross-organization expiry behind <c>--expire-inventories</c>, on real PostgreSQL.</summary>
public sealed class InventoryExpiryCommandTests
{
    private const string Expired = "inventory.publication.expired";
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    [Fact]
    public async Task OnlyPublishedVersionsPastTheirEndDateExpire_AndARepeatedRunDoesNothing()
    {
        string[] otherStatuses = ["Draft", "Submitted", "ChangesRequested", "Approved", "InReview", "Resubmitted", "VerificationRequested",
            "UnderVerification", "Verified", "Rejected", "Superseded", "Expired", "Revoked"];
        var (organizationId, ids) = await SeedAsync(
            [("Published", Today.AddDays(-1)), ("Published", Today), ("Published", Today.AddDays(1)), ("Published", null),
                .. otherStatuses.Select(status => (status, (DateOnly?)Today.AddDays(-1)))]);

        var first = await RunAsync();
        var second = await RunAsync();

        Assert.Equal(1, first.ExpiredCount);
        Assert.Empty(first.SkippedVersionIds);
        Assert.Equal(0, second.ExpiredCount);
        Assert.Empty(second.SkippedVersionIds);
        var statuses = await StatusesAsync(organizationId);
        Assert.Equal(["Expired", "Published", "Published", "Published", .. otherStatuses], ids.Select(id => statuses[id]));
        await using var db = Db(organizationId);
        Assert.Equal(ids[0], (await db.AuditEvents.SingleAsync()).ResourceId);
    }

    [Fact]
    public async Task EveryOrganizationIsCovered_AndEachAuditEventStaysInItsOwnTrailWithoutAPerson()
    {
        var validUntil = Today.AddDays(-30);
        var tenants = new[] { await SeedAsync([("Published", validUntil)]), await SeedAsync([("Published", validUntil)]) };
        var correlationId = "expiry-" + Guid.NewGuid().ToString("N");

        Assert.Equal(2, (await RunAsync(correlationId: correlationId)).ExpiredCount);

        foreach (var (organizationId, ids) in tenants)
        {
            Assert.Equal("Expired", (await StatusesAsync(organizationId))[ids[0]]);
            await using var db = Db(organizationId);
            var audit = await db.AuditEvents.AsNoTracking().SingleAsync();
            Assert.Null(audit.ActorId);
            Assert.Equal(organizationId, audit.OrganizationId);
            Assert.Equal((Expired, "InventoryProjectVersion", ids[0], correlationId),
                (audit.Action, audit.ResourceType, audit.ResourceId, audit.CorrelationId));
            Assert.NotNull(audit.BeforeHash);
            Assert.NotEqual(audit.BeforeHash, audit.AfterHash);
            using var metadata = JsonDocument.Parse(audit.MetadataJson);
            Assert.Equal("system", metadata.RootElement.GetProperty("initiator").GetString());
            Assert.Equal(validUntil.ToString("yyyy-MM-dd"), metadata.RootElement.GetProperty("validUntil").GetString());
            Assert.Equal(JsonValueKind.Null, metadata.RootElement.GetProperty("sessionReference").ValueKind);
            var change = metadata.RootElement.GetProperty("safeChanges").GetProperty("WorkflowStatus");
            Assert.Equal(("Published", "Expired"), (change.GetProperty("before").GetString(), change.GetProperty("after").GetString()));
        }
    }

    [Fact]
    public async Task AVersionChangedByAUserDuringTheRunIsSkippedAndReported_WhileTheOthersExpire()
    {
        var (organizationId, ids) = await SeedAsync(Enumerable.Repeat(("Published", (DateOnly?)Today.AddDays(-1)), 3).ToArray());
        var contested = ids.Order().First();

        var result = await RunAsync(new RevokeBeforeSave(organizationId, contested));

        Assert.Equal(2, result.ExpiredCount);
        Assert.Equal([contested], result.SkippedVersionIds);
        var statuses = await StatusesAsync(organizationId);
        Assert.All(ids, id => Assert.Equal(id == contested ? "Revoked" : "Expired", statuses[id]));
        await using var db = Db(organizationId);
        var rejected = await db.AuditEvents.AsNoTracking().SingleAsync(item => item.ResourceId == contested);
        Assert.Equal("concurrency.rejected", rejected.Action);
        Assert.Null(rejected.ActorId);
        Assert.Contains("ExpireOverdueInventories", rejected.MetadataJson);
        Assert.Equal(2, await db.AuditEvents.CountAsync(item => item.Action == Expired));
    }

    [Fact]
    public async Task TwoInstancesAtOnceExpireEachVersionExactlyOnce()
    {
        var (organizationId, ids) = await SeedAsync(Enumerable.Repeat(("Published", (DateOnly?)Today.AddDays(-1)), 12).ToArray());

        var results = await Task.WhenAll(RunAsync(), RunAsync());

        Assert.Equal(ids.Length, results.Sum(result => result.ExpiredCount));
        Assert.All((await StatusesAsync(organizationId)).Values, status => Assert.Equal("Expired", status));
        await using var db = Db(organizationId);
        var audited = await db.AuditEvents.Where(item => item.Action == Expired).Select(item => item.ResourceId).ToArrayAsync();
        Assert.Equal(ids.Order(), audited.Order());
    }

    [Fact]
    public async Task AFailedAuditWriteRollsTheStatusChangeBack_AndALaterRunCompletes()
    {
        var (organizationId, ids) = await SeedAsync([("Published", Today.AddDays(-1))]);

        // The audit correlation column holds 100 characters, so only the audit insert fails.
        await Assert.ThrowsAsync<DbUpdateException>(() => RunAsync(correlationId: new string('x', 101)));

        Assert.Equal("Published", (await StatusesAsync(organizationId))[ids[0]]);
        await using (var db = Db(organizationId)) Assert.False(await db.AuditEvents.AnyAsync());

        Assert.Equal(1, (await RunAsync()).ExpiredCount);
        Assert.Equal("Expired", (await StatusesAsync(organizationId))[ids[0]]);
    }

    private static Task<InventoryExpiryResult> RunAsync(IInterceptor? interceptor = null, string? correlationId = null)
    {
        var options = new DbContextOptionsBuilder<CarbonFootprintDbContext>(Options());
        if (interceptor is not null) options.AddInterceptors(interceptor);
        return InventoryWorkflowService.ExpireOverdueAsync(options.Options, correlationId ?? "expiry-" + Guid.NewGuid().ToString("N"), default);
    }

    private static async Task<Dictionary<Guid, string>> StatusesAsync(Guid organizationId)
    {
        await using var db = Db(organizationId);
        return await db.InventoryProjectVersions.AsNoTracking().ToDictionaryAsync(item => item.Id, item => item.WorkflowStatus);
    }

    private static async Task<(Guid OrganizationId, Guid[] Ids)> SeedAsync((string Status, DateOnly? ValidUntil)[] versions)
    {
        var organizationId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var productVersionId = Guid.NewGuid();
        await using var db = Db(organizationId);
        db.Organizations.Add(new OrganizationRecord { Id = organizationId, Name = "Expiry fixture" });
        db.Products.Add(new ProductRecord { Id = productId, OrganizationId = organizationId, Name = "Expiry" });
        db.ProductVersions.Add(new ProductVersionRecord
        {
            Id = productVersionId,
            OrganizationId = organizationId,
            ProductId = productId,
            VersionNumber = 1,
            NameZhTw = "Expiry"
        });
        var projects = versions.Select((version, index) => new InventoryProjectVersionRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            ProductVersionId = productVersionId,
            VersionNumber = index + 1,
            PeriodStart = new DateOnly(2025, 1, 1),
            PeriodEnd = new DateOnly(2025, 12, 31),
            FunctionalUnit = "1 kg product",
            PcrVersion = "none",
            WorkflowStatus = version.Status,
            ValidUntil = version.ValidUntil
        }).ToArray();
        db.InventoryProjectVersions.AddRange(projects);
        await db.SaveChangesAsync();
        return (organizationId, projects.Select(item => item.Id).ToArray());
    }

    private static DbContextOptions<CarbonFootprintDbContext> Options() => new DbContextOptionsBuilder<CarbonFootprintDbContext>()
        .UseNpgsql(Environment.GetEnvironmentVariable("CARBON_TEST_DB_CONNECTION") ?? throw new InvalidOperationException("Isolated database required"))
        .UseSnakeCaseNamingConvention().Options;
    private static CarbonFootprintDbContext Db(Guid organizationId) => new(Options(), new Scope(organizationId));
    private sealed record Scope(Guid Id) : IOrganizationScope { public Guid? OrganizationId => Id; }

    /// <summary>Commits a user's revocation between the command's read and its write of the given version.</summary>
    private sealed class RevokeBeforeSave(Guid organizationId, Guid projectId) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<InventoryProjectVersionRecord>().Any(entry => entry.Entity.Id == projectId))
            {
                await using var user = Db(organizationId);
                await user.InventoryProjectVersions.Where(item => item.Id == projectId)
                    .ExecuteUpdateAsync(set => set.SetProperty(item => item.WorkflowStatus, "Revoked"), cancellationToken);
            }
            return result;
        }
    }
}
