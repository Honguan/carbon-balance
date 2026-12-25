using System.Security.Claims;
using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Application.Readiness;
using CarbonFootprint.Domain.Modules.Allocation;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CarbonFootprint.Integration.Tests.ActivityDataServiceTests;

namespace CarbonFootprint.Integration.Tests;

public sealed class AllocationPoolServiceTests
{
    private static OperationContext As(Guid actorId) =>
        new(new ClaimsPrincipal(new ClaimsIdentity()), actorId, "alloc-" + Guid.NewGuid().ToString("N"), null);

    [Fact]
    public async Task Pool_IsApprovedByASecondMember_AppliedAsTheProductShare_FrozenAndSupersededWithReadinessBlock()
    {
        var fixture = await SeedAsync("Draft");
        var (author, approver) = (Guid.NewGuid(), Guid.NewGuid());
        Guid productVersionId, otherProduct = Guid.NewGuid();
        await using (var db = Db(fixture.OrganizationId))
        {
            var project = await db.InventoryProjectVersions.SingleAsync(item => item.Id == fixture.ProjectId);
            productVersionId = project.ProductVersionId;
            var pcr = PostgreSqlPersistenceTests.CreatePcrVersion(fixture.OrganizationId, CarbonFootprint.Domain.Modules.Standards.PcrPublicationStatus.Published);
            db.PcrVersions.Add(pcr);
            project.PcrVersionId = pcr.Id;
            var productId = Guid.NewGuid();
            db.Products.Add(new ProductRecord { Id = productId, OrganizationId = fixture.OrganizationId, Name = "Other" });
            db.ProductVersions.Add(new ProductVersionRecord { Id = otherProduct, OrganizationId = fixture.OrganizationId, ProductId = productId, VersionNumber = 1, NameZhTw = "其他" });
            await db.SaveChangesAsync();
        }
        AllocationPoolInput Input(decimal mine, decimal other, Guid? supersedes = null) => new(
            "空壓機電力", "共用空壓系統", null, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
            new AllocationPoolDefinition(AllocationMethod.Mass, "kg", null, null, "meter-2026", null),
            [new(productVersionId, mine), new(otherProduct, other)], supersedes);

        Assert.True((await Pools(fixture).CreateDraftAsync(As(author), Input(600m, 400m), default)).Succeeded);
        var poolId = await PoolIdAsync(fixture, 1);
        var selfApproval = await Pools(fixture).ApproveAsync(As(author), poolId, await RowVersionAsync(fixture, poolId), default);
        Assert.Contains("職責分離", selfApproval.Message);
        Assert.Equal(OperationStatus.Conflict, (await Pools(fixture).ApproveAsync(As(approver), poolId, await RowVersionAsync(fixture, poolId) + 1, default)).Status);
        await using (var db = Db(fixture.OrganizationId))
            Assert.Equal(poolId, (await db.AuditEvents.SingleAsync(item => item.Action == "concurrency.rejected")).ResourceId);
        Assert.True((await Pools(fixture).ApproveAsync(As(approver), poolId, await RowVersionAsync(fixture, poolId), default)).Succeeded);

        // The submitted factor is ignored; the activity takes the product's share and records the pool.
        await using (var db = Db(fixture.OrganizationId))
        {
            var input = new ActivityInput(fixture.ProjectId, LifecycleStage.RawMaterial, ActivityDataKind.Material, "Steel", null, "supplier", null, null,
                "measured", null, "supplier", null, "meter", null, "invoice-1", 2m, null, null, null, null, null,
                "kg", "kg", fixture.FactorId, 1m, false, null, "primary", poolId);
            Assert.True((await new ActivityDataService(db, new Authorizer(true), new Scope(fixture.OrganizationId), null!).SaveAsync(As(author), input, null, default)).Succeeded);
        }
        await using (var db = Db(fixture.OrganizationId))
        {
            var activity = await db.ActivityData.SingleAsync();
            Assert.Equal((0.6m, poolId), (activity.AllocationFactor, activity.AllocationPoolId));
            var snapshot = await new InventorySnapshotReader(db).ReadAsync(fixture.ProjectId, default);
            Assert.Equal(new AllocationPoolTrace(poolId, 1, "Mass", "kg", 600m, 1000m, 0.6m), snapshot.Activities.Single().AllocationPool);
            var (manifest, _) = CanonicalManifest.Create(snapshot, CalculationBuildProvenance.Create("1.0.0", new string('a', 40)));
            Assert.Contains("\"allocationPool\":{\"poolId\":\"" + poolId, manifest);
        }

        // Approved pools and their shares are frozen in the database.
        await using (var connection = new NpgsqlConnection(Environment.GetEnvironmentVariable("CARBON_TEST_DB_CONNECTION")))
        {
            await connection.OpenAsync();
            foreach (var sql in new[]
                     {
                         $"UPDATE app.allocation_pools SET name = 'x' WHERE id = '{poolId}'",
                         $"UPDATE app.allocation_pool_shares SET basis_value = 1 WHERE allocation_pool_id = '{poolId}'",
                         $"DELETE FROM app.allocation_pools WHERE id = '{poolId}'"
                     })
            {
                var error = await Assert.ThrowsAsync<PostgresException>(() => new NpgsqlCommand(sql, connection).ExecuteNonQueryAsync());
                Assert.Equal("55000", error.SqlState);
            }
        }

        // A new version supersedes the old one; the activity still using it blocks submission.
        Assert.True((await Pools(fixture).CreateDraftAsync(As(author), Input(500m, 500m, poolId), default)).Succeeded);
        var secondId = await PoolIdAsync(fixture, 2);
        Assert.True((await Pools(fixture).ApproveAsync(As(approver), secondId, await RowVersionAsync(fixture, secondId), default)).Succeeded);
        await using (var db = Db(fixture.OrganizationId))
        {
            Assert.Equal("Superseded", (await db.AllocationPools.SingleAsync(item => item.Id == poolId)).Status);
            var snapshot = await new InventorySnapshotReader(db).ReadAsync(fixture.ProjectId, default);
            var report = InventoryReadinessValidator.Validate(new InventoryReadinessInput(snapshot, [], [], null, new DateOnly(2026, 12, 31)));
            Assert.Contains(report.Findings, item => item.Code == "RDY-ALLOCATION-POOL-SUPERSEDED");
            var reuse = await new ActivityDataService(db, new Authorizer(true), new Scope(fixture.OrganizationId), null!).SaveAsync(As(author),
                new ActivityInput(fixture.ProjectId, LifecycleStage.RawMaterial, ActivityDataKind.Material, "Steel", null, "supplier", null, null,
                    "measured", null, "supplier", null, "meter", null, "invoice-1", 2m, null, null, null, null, null,
                    "kg", "kg", fixture.FactorId, 1m, false, null, "primary", poolId), null, default);
            Assert.Equal(OperationStatus.Invalid, reuse.Status);
            Assert.Equal(4, await db.AuditEvents.CountAsync(item => item.Action.StartsWith("allocation-pool.") && !item.Action.EndsWith(".related")));
        }
    }

    [Fact]
    public async Task InvalidPools_AndMissingPermission_AreRejected()
    {
        var fixture = await SeedAsync("Draft");
        var pools = Pools(fixture);
        var economic = new AllocationPoolInput("x", null, null, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
            new AllocationPoolDefinition(AllocationMethod.Economic, "TWD", null, null, null, null), [new(Guid.NewGuid(), 1m)], null);
        var result = await pools.CreateDraftAsync(As(Guid.NewGuid()), economic, default);
        Assert.Equal(OperationStatus.Invalid, result.Status);
        Assert.Contains("經濟分配必須記錄幣別、價格期間與來源佐證。", result.Details!);
        Assert.Contains("分配池中的產品不存在於目前組織。", result.Details!);
        await using var db = Db(fixture.OrganizationId);
        Assert.Equal(OperationStatus.Forbidden,
            (await new AllocationPoolService(db, new Authorizer(false), new Scope(fixture.OrganizationId)).CreateDraftAsync(As(Guid.NewGuid()), economic, default)).Status);
        Assert.False(await db.AllocationPools.AnyAsync());
    }

    private static AllocationPoolService Pools(Fixture fixture) =>
        new(Db(fixture.OrganizationId), new Authorizer(true), new Scope(fixture.OrganizationId));

    private static async Task<Guid> PoolIdAsync(Fixture fixture, int version)
    {
        await using var db = Db(fixture.OrganizationId);
        return await db.AllocationPools.Where(item => item.VersionNumber == version).Select(item => item.Id).SingleAsync();
    }

    private static async Task<uint> RowVersionAsync(Fixture fixture, Guid poolId)
    {
        await using var db = Db(fixture.OrganizationId);
        return await db.AllocationPools.Where(item => item.Id == poolId).Select(item => item.RowVersion).SingleAsync();
    }
}
