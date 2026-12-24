using System.Security.Claims;
using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Factors;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Transport;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static CarbonFootprint.Integration.Tests.ActivityDataServiceTests;

namespace CarbonFootprint.Integration.Tests;

public sealed class TransportLegTests
{
    [Fact]
    public async Task ChainLegs_AreValidatedOrderedUniqueAndPreservedInTheManifest()
    {
        var fixture = await SeedAsync("Draft");
        Guid tonneKmFactor;
        await using (var db = Db(fixture.OrganizationId))
        {
            var factor = PostgreSqlPersistenceTests.CreateFactorVersion(fixture.OrganizationId, Guid.NewGuid(), "truck", 0.1m,
                FactorPublicationStatus.Published, FactorReviewStatus.Approved, "ref", "doc.pdf", new string('a', 64));
            factor.DenominatorUnitCode = "tonne-km";
            db.EmissionFactorVersions.Add(factor);
            var project = await db.InventoryProjectVersions.SingleAsync(item => item.Id == fixture.ProjectId);
            var pcr = PostgreSqlPersistenceTests.CreatePcrVersion(fixture.OrganizationId, CarbonFootprint.Domain.Modules.Standards.PcrPublicationStatus.Published);
            db.PcrVersions.Add(pcr);
            project.PcrVersionId = pcr.Id;
            (await db.LifecycleStageDeclarations.SingleAsync(item => item.InventoryProjectVersionId == fixture.ProjectId
                && item.LifecycleStage == (int)LifecycleStage.Distribution)).IsApplicable = true;
            await db.SaveChangesAsync();
            tonneKmFactor = factor.Id;
        }
        var leg = new TransportLeg(" 出貨 ", 1, "台中廠", "基隆港", TransportMode.Road, "35t", "柴油", "運單 A-1", 0.8m, 0.2m, true, null, null);
        ActivityInput Transport(TransportLeg? transportLeg, decimal km = 200m, ActivityDataKind kind = ActivityDataKind.DistributionTransport) => new(
            fixture.ProjectId, kind == ActivityDataKind.Material ? LifecycleStage.RawMaterial : LifecycleStage.Distribution, kind, "Truck", null, "carrier",
            null, null, "measured", null, "supplier", null, "meter", null, "waybill", kind == ActivityDataKind.Material ? 1m : null,
            km, 500m, null, null, null, kind == ActivityDataKind.Material ? "kg" : "tonne-km", kind == ActivityDataKind.Material ? "kg" : "tonne-km",
            kind == ActivityDataKind.Material ? fixture.FactorId : tonneKmFactor, 1m, false, null, "primary", null, transportLeg);
        async Task<OperationResult> Save(ActivityInput input)
        {
            await using var db = Db(fixture.OrganizationId);
            return await new ActivityDataService(db, new Authorizer(true), new Scope(fixture.OrganizationId), null!).SaveAsync(Context(), input, null, default);
        }

        Assert.True((await Save(Transport(leg))).Succeeded);
        Assert.True((await Save(Transport(leg with { Sequence = 2, Origin = "基隆港", Destination = "東京港", Mode = TransportMode.Sea, VehicleClass = "貨櫃船" }, km: 2100m))).Succeeded);
        Assert.Contains("已有第 2 段", (await Save(Transport(leg with { ChainName = "出貨", Sequence = 2 }))).Message);
        Assert.Contains("裝載率必須大於 0 且不超過 1。", (await Save(Transport(leg with { Sequence = 3, LoadFactor = 2m }))).Details!);
        Assert.False((await Save(Transport(leg with { Sequence = TransportLeg.MaxSequence + 1 }))).Succeeded);
        Assert.Contains("只有運輸活動可以設定運輸路段", (await Save(Transport(leg with { Sequence = 3 }, kind: ActivityDataKind.Material))).Message);
        await using (var db = Db(fixture.OrganizationId))
        {
            // One batch: duplicates against saved legs and against earlier inputs are both found; a rejected input claims no leg.
            await using var transaction = await db.Database.BeginTransactionAsync();
            var results = await new ActivityDataService(db, new Authorizer(true), new Scope(fixture.OrganizationId), null!).SaveManyAsync(Context(),
                [Transport(leg), Transport(leg with { Sequence = 7 }) with { DataQuality = null }, Transport(leg with { Sequence = 7 }), Transport(leg with { Sequence = 7 })], default);
            Assert.Equal([false, false, true, false], results.Select(item => item.Succeeded));
            Assert.Contains("已有第 1 段", results[0].Message);
            Assert.Contains("已有第 7 段", results[3].Message);
            Assert.Equal(3, await db.ActivityData.CountAsync());
        }
        Assert.True((await Save(Transport(new TransportLeg("", 0, "", "", TransportMode.Road, null, null, "", null, null, false, null, null)))).Succeeded);

        await AssertRouteTemplatesAsync(fixture.OrganizationId, fixture.ProjectId, tonneKmFactor);

        await using var verify = Db(fixture.OrganizationId);
        var snapshot = await new InventorySnapshotReader(verify).ReadAsync(fixture.ProjectId, default);
        var legs = snapshot.Activities.Where(item => item.TransportLeg is not null).OrderBy(item => item.TransportLeg!.Sequence).ToArray();
        Assert.Equal(["出貨", "出貨"], legs.Select(item => item.TransportLeg!.ChainName));
        Assert.Equal([100m, 1050m], legs.Select(item => item.CanonicalValue));
        Assert.Single(snapshot.Activities, item => item.TransportLeg is null);
        var (manifest, _) = CanonicalManifest.Create(snapshot, CalculationBuildProvenance.Create("1.0.0", new string('a', 40)));
        var manifestLegs = System.Text.Json.JsonDocument.Parse(manifest).RootElement.GetProperty("activities").EnumerateArray()
            .Where(item => item.TryGetProperty("transportLeg", out _)).Select(item => item.GetProperty("transportLeg"))
            .OrderBy(item => item.GetProperty("sequence").GetInt32()).ToArray();
        Assert.Equal(["基隆港", "東京港"], manifestLegs.Select(item => item.GetProperty("destination").GetString()));
        Assert.All(manifestLegs, item => Assert.True(item.GetProperty("refrigerated").GetBoolean()));
        Assert.Equal("Sea", manifestLegs[1].GetProperty("mode").GetString());
    }

    /// <summary>Saves the fixture's chain as a template and applies it; removes the created activities again.</summary>
    private static async Task AssertRouteTemplatesAsync(Guid organizationId, Guid projectId, Guid factorId)
    {
        async Task<OperationResult> Run(Func<TransportRouteService, Task<OperationResult>> action, bool allowed = true, Guid? organization = null)
        {
            await using var db = Db(organization ?? organizationId);
            var scope = new Scope(organization ?? organizationId);
            return await action(new TransportRouteService(db, new Authorizer(allowed), scope, new ActivityDataService(db, new Authorizer(allowed), scope, null!)));
        }
        async Task<int> Count()
        {
            await using var db = Db(organizationId);
            return await db.ActivityData.CountAsync(item => item.RetiredAt == null);
        }
        Task<OperationResult> Save(string chain, string name) => Run(service => service.SaveTemplateAsync(Context(), projectId, chain, name, default));

        Assert.Equal(OperationStatus.Forbidden, (await Run(service => service.SaveTemplateAsync(Context(), projectId, "出貨", "外銷", default), allowed: false)).Status);
        Assert.Equal(OperationStatus.NotFound, (await Save("沒有這條", "外銷")).Status);
        Assert.True((await Save("出貨", " 外銷 ")).Succeeded);
        Assert.Equal(OperationStatus.Invalid, (await Save("出貨", "外銷")).Status);

        Guid templateId;
        await using (var db = Db(organizationId))
        {
            var template = await db.TransportRouteTemplates.SingleAsync();
            templateId = template.Id;
            Assert.All(TransportRouteService.ReadLegs(template), leg => Assert.Null(leg.TransportWeightKg ?? leg.AllocationFactor ?? (object?)leg.SourceReference));
        }
        var before = await Count();
        var application = new RouteApplication(templateId, projectId, "第二批", 1000m, 0.5m, "waybill-2");
        Assert.Equal(OperationStatus.NotFound, (await Run(service => service.ApplyTemplateAsync(Context(), application, default), organization: Guid.NewGuid())).Status);
        foreach (var invalid in new[] { application with { ChainName = "出貨" }, application with { WeightKg = 0m }, application with { SourceReference = " " } })
            Assert.Equal(OperationStatus.Invalid, (await Run(service => service.ApplyTemplateAsync(Context(), invalid, default))).Status);
        Assert.Equal(before, await Count());
        Assert.True((await Run(service => service.ApplyTemplateAsync(Context(), application, default))).Succeeded);
        await using (var db = Db(organizationId))
        {
            var created = await db.ActivityData.Where(item => item.SourceReference == "waybill-2").OrderBy(item => item.CanonicalValue).ToArrayAsync();
            Assert.Equal([200m, 2100m], created.Select(item => item.CanonicalValue));
            Assert.All(created, item => Assert.Equal((0.5m, factorId), (item.AllocationFactor, item.FactorVersionId)));
            foreach (var item in created) item.RetiredAt = DateTimeOffset.UtcNow;
            // One leg that can no longer be created prevents the whole route.
            var withdrawn = await db.EmissionFactorVersions.SingleAsync(item => item.Id == factorId);
            withdrawn.PublicationStatus = "Withdrawn";
            await db.SaveChangesAsync();
            Assert.Contains("第 1 段", (await Run(service => service.ApplyTemplateAsync(Context(), application, default))).Details![0]);
            withdrawn.PublicationStatus = "Published";
            await db.SaveChangesAsync();
        }
        Assert.Equal(before, await Count());
        Assert.True((await Run(service => service.RetireTemplateAsync(Context(), templateId, default))).Succeeded);
        Assert.Equal(OperationStatus.NotFound, (await Run(service => service.ApplyTemplateAsync(Context(), application, default))).Status);
    }
}
