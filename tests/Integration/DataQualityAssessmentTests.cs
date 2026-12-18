using System.Text.Json;
using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Quality;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static CarbonFootprint.Integration.Tests.ActivityDataServiceTests;

namespace CarbonFootprint.Integration.Tests;

public sealed class DataQualityAssessmentTests
{
    [Fact]
    public async Task Assessment_IsValidatedStoredAndFrozenInTheManifest_WhileUnassessedActivitiesKeepTheirManifestShape()
    {
        var fixture = await SeedAsync("Draft");
        await using (var db = Db(fixture.OrganizationId))
        {
            var project = await db.InventoryProjectVersions.SingleAsync(item => item.Id == fixture.ProjectId);
            var pcr = PostgreSqlPersistenceTests.CreatePcrVersion(fixture.OrganizationId, CarbonFootprint.Domain.Modules.Standards.PcrPublicationStatus.Published);
            db.PcrVersions.Add(pcr);
            project.PcrVersionId = pcr.Id;
            await db.SaveChangesAsync();
        }
        ActivityInput Input(decimal value, DataQualityAssessment? quality) => new(
            fixture.ProjectId, LifecycleStage.RawMaterial, ActivityDataKind.Material, "Steel", null, "supplier", null, null,
            "measured", null, "supplier", null, "meter", null, "invoice-1", value, null, null, null, null, null,
            "kg", "kg", fixture.FactorId, 1m, false, null, "primary", QualityAssessment: quality);
        async Task<OperationResult> Save(ActivityInput input)
        {
            await using var db = Db(fixture.OrganizationId);
            return await new ActivityDataService(db, new Authorizer(true), new Scope(fixture.OrganizationId), null!).SaveAsync(Context(), input, null, default);
        }

        var assessment = new DataQualityAssessment(1, 2, 3, 2, 1, DataCategory.SupplierSpecific, 0.1m, 0.05m);
        Assert.True((await Save(Input(100m, assessment))).Succeeded);
        Assert.True((await Save(Input(10m, new DataQualityAssessment(0, 0, 0, 0, 0, DataCategory.Measured, null, null)))).Succeeded);
        var rejected = await Save(Input(1m, assessment with { Temporal = 9 }));
        Assert.Equal(OperationStatus.Invalid, rejected.Status);

        await using var verify = Db(fixture.OrganizationId);
        var snapshot = await new InventorySnapshotReader(verify).ReadAsync(fixture.ProjectId, default);
        Assert.Equal(assessment, Assert.Single(snapshot.Activities, item => item.QualityAssessment is not null).QualityAssessment);
        var (manifest, _) = CanonicalManifest.Create(snapshot, CalculationBuildProvenance.Create("1.0.0", new string('a', 40)));
        var frozen = JsonDocument.Parse(manifest).RootElement.GetProperty("activities").EnumerateArray().ToArray();
        Assert.Single(frozen, item => item.TryGetProperty("qualityAssessment", out _));
        var q = frozen.Single(item => item.TryGetProperty("qualityAssessment", out _)).GetProperty("qualityAssessment");
        Assert.Equal((DataQualityAssessment.CurrentRulesVersion, "SupplierSpecific", 0.1m), (q.GetProperty("rulesVersion").GetString(), q.GetProperty("category").GetString(), q.GetProperty("activityUncertainty").GetDecimal()));
        Assert.Equal(2, await verify.ActivityData.CountAsync());
    }
}
