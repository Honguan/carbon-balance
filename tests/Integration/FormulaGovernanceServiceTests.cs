using CarbonFootprint.Application.Governance;
using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Factors;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Standards;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static CarbonFootprint.Integration.Tests.ActivityDataServiceTests;

namespace CarbonFootprint.Integration.Tests;

/// <summary>Draft, review, publication, use in an activity, replacement and withdrawal of an organization formula.</summary>
public sealed class FormulaGovernanceServiceTests
{
    private static readonly OperationContext Author = Context() with { ActorId = Guid.NewGuid() };
    private static readonly OperationContext Reviewer = Context() with { ActorId = Guid.NewGuid() };

    private static FormulaDraftInput Draft(Guid? supersedes = null, string expression = "count * weight", decimal expected = 5m) => new(
        "件數重量", ActivityDataKind.Material, expression, [new("count", "件數", "piece"), new("weight", "單重", "kg/piece")], "kg", "方法文件 3.2",
        [new ManagedFormulaTestCase(new Dictionary<string, decimal> { ["count"] = 10m, ["weight"] = 0.50m }, expected)], supersedes);

    [Fact]
    public async Task Formula_IsTestedReviewedPublishedUsedReplacedAndWithdrawn()
    {
        var fixture = await SeedAsync("Draft");
        var organization = fixture.OrganizationId;
        Assert.Equal(OperationStatus.Forbidden, (await RunAsync(organization, service => service.DraftAsync(Author, Draft(), default), allowed: false)).Status);
        Assert.Contains("手算結果 6", string.Join(' ', (await RunAsync(organization, service => service.DraftAsync(Author, Draft(expected: 6m), default))).Details!));
        Assert.Equal(OperationStatus.Invalid, (await RunAsync(organization, service => service.DraftAsync(Author, Draft() with { Basis = " " }, default))).Status);
        Assert.True((await RunAsync(organization, service => service.DraftAsync(Author, Draft(), default))).Succeeded);

        var first = await SingleAsync(organization, ManagedFormulaStatus.Draft);
        Assert.Contains("未發布", (await SaveActivityAsync(fixture, first.Id)).Message);
        Assert.Contains("職責分離", (await ReviewAsync(organization, Author, first)).Message);
        Assert.Equal(OperationStatus.Conflict, (await RunAsync(organization, service => service.ReviewAsync(Reviewer, first.Id, first.RowVersion + 1, true, null, default))).Status);
        await using (var db = Db(organization))
            Assert.Equal(first.Id, (await db.AuditEvents.SingleAsync(item => item.Action == "concurrency.rejected")).ResourceId);
        Assert.Equal(OperationStatus.Invalid, (await ReviewAsync(organization, Reviewer, first, approve: false)).Status);
        Assert.True((await ReviewAsync(organization, Reviewer, first)).Succeeded);

        Assert.Equal(OperationStatus.Invalid, (await SaveActivityAsync(fixture, first.Id, count: null)).Status);
        Assert.Equal(OperationStatus.Invalid, (await SaveActivityAsync(fixture, Guid.NewGuid())).Status);
        Assert.True((await SaveActivityAsync(fixture, first.Id)).Succeeded);
        await using (var db = Db(organization))
        {
            var activity = await db.ActivityData.SingleAsync(item => item.ManagedFormulaId == first.Id);
            Assert.Equal((2m, "kg", $"managed-{first.Id:N}"), (activity.RawValue, activity.RawUnitCode, activity.AmountFormulaId));
            var again = ActivityInputs.From(activity);
            Assert.Null(again.RawValue);
            Assert.Equal((first.Id, (decimal?)4m), (again.ManagedFormulaId!.Value, again.ManagedInputs!["count"]));
        }

        var before = await SnapshotAsync(fixture);
        Assert.True(before.Activities.Single(item => item.ManagedFormula is not null).ManagedFormula!.IsCurrent);

        Assert.True((await RunAsync(organization, service => service.DraftAsync(Author, Draft(first.Id, "count * weight * 1"), default))).Succeeded);
        Assert.Contains("已有待審查", (await RunAsync(organization, service => service.DraftAsync(Author, Draft(first.Id), default))).Message);
        var second = await SingleAsync(organization, ManagedFormulaStatus.Draft);
        Assert.Equal((first.FormulaKey, 2), (second.FormulaKey, second.VersionNumber));
        Assert.True((await ReviewAsync(organization, Reviewer, second)).Succeeded);

        var after = await SnapshotAsync(fixture);
        Assert.False(after.Activities.Single(item => item.ManagedFormula is not null).ManagedFormula!.IsCurrent);
        var provenance = CalculationBuildProvenance.Create("1.0.0", new string('b', 40));
        Assert.Equal(CanonicalManifest.Create(before, provenance).Sha256, CanonicalManifest.Create(after, provenance).Sha256);
        Assert.Equal(OperationStatus.Invalid, (await SaveActivityAsync(fixture, first.Id)).Status);

        var published = await SingleAsync(organization, ManagedFormulaStatus.Published);
        Assert.Equal(OperationStatus.Invalid, (await RunAsync(organization, service => service.WithdrawAsync(Author, published.Id, published.RowVersion, " ", default))).Status);
        Assert.Equal(OperationStatus.NotFound, (await RunAsync(Guid.NewGuid(), service => service.WithdrawAsync(Author, published.Id, published.RowVersion, "停用", default))).Status);
        Assert.True((await RunAsync(organization, service => service.WithdrawAsync(Author, published.Id, published.RowVersion, "停用", default))).Succeeded);
        Assert.Equal(OperationStatus.Invalid, (await SaveActivityAsync(fixture, published.Id)).Status);

        await using var verify = Db(organization);
        Assert.Equal(["formula.drafted", "formula.drafted", "formula.published", "formula.published", "formula.withdrawn", "formula.withdrawn"],
            (await verify.AuditEvents.Where(item => item.Action.StartsWith("formula.")).Select(item => item.Action).ToArrayAsync()).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Database_RefusesChangesToAVersionAndSelfReview()
    {
        var fixture = await SeedAsync("Draft");
        Assert.True((await RunAsync(fixture.OrganizationId, service => service.DraftAsync(Author, Draft(), default))).Succeeded);
        var draft = await SingleAsync(fixture.OrganizationId, ManagedFormulaStatus.Draft);
        await using var db = Db(fixture.OrganizationId);
        var id = draft.Id;
        FormattableString[] refused =
        [
            $"UPDATE app.managed_formulas SET expression = 'count' WHERE id = {id}",
            $"UPDATE app.managed_formulas SET status = 'Published', reviewed_by = created_by WHERE id = {id}",
            $"UPDATE app.managed_formulas SET status = 'Withdrawn' WHERE id = {id}",
            $"DELETE FROM app.managed_formulas WHERE id = {id}",
            $"INSERT INTO app.managed_formulas SELECT gen_random_uuid(), organization_id, gen_random_uuid(), version_number, name, activity_kind, expression, inputs_json, output_unit_code, basis, test_cases_json, 'Published', created_by, created_at, reviewed_by, reviewed_at, review_comment, withdrawn_by, withdrawn_at, withdrawal_reason FROM app.managed_formulas WHERE id = {id}"
        ];
        foreach (var sql in refused)
            Assert.Equal("55000", (await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Database.ExecuteSqlAsync(sql))).SqlState);
        Assert.True((await ReviewAsync(fixture.OrganizationId, Reviewer, draft, approve: false, comment: "依據不足")).Succeeded);
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Database.ExecuteSqlAsync($"UPDATE app.managed_formulas SET status = 'Published' WHERE id = {id}"));
    }

    private static async Task<OperationResult> RunAsync(Guid organizationId, Func<FormulaGovernanceService, Task<OperationResult>> action, bool allowed = true)
    {
        await using var db = Db(organizationId);
        return await action(new FormulaGovernanceService(db, new Authorizer(allowed), new Scope(organizationId)));
    }

    private static Task<OperationResult> ReviewAsync(Guid organizationId, OperationContext actor, ManagedFormulaRecord formula, bool approve = true, string? comment = null) =>
        RunAsync(organizationId, service => service.ReviewAsync(actor, formula.Id, formula.RowVersion, approve, comment, default));

    private static async Task<ManagedFormulaRecord> SingleAsync(Guid organizationId, string status)
    {
        await using var db = Db(organizationId);
        return await db.ManagedFormulas.AsNoTracking().SingleAsync(item => item.Status == status);
    }

    private static async Task<OperationResult> SaveActivityAsync(Fixture fixture, Guid formulaId, decimal? count = 4m)
    {
        await using var db = Db(fixture.OrganizationId);
        return await new ActivityDataService(db, new Authorizer(true), new Scope(fixture.OrganizationId), null!).SaveAsync(Context(), new ActivityInput(
            fixture.ProjectId, LifecycleStage.RawMaterial, ActivityDataKind.Material, "Steel", null, "supplier", null, null, "measured", null, "supplier",
            null, "meter", null, "ref", null, null, null, null, null, null, "kg", "kg", fixture.FactorId, 1m, false, null, "primary",
            ManagedFormulaId: formulaId, ManagedInputs: new Dictionary<string, decimal?> { ["count"] = count, ["weight"] = 0.5m }), null, default);
    }

    private static async Task<InventoryProjectSnapshot> SnapshotAsync(Fixture fixture)
    {
        await using var db = Db(fixture.OrganizationId);
        var project = await db.InventoryProjectVersions.SingleAsync(item => item.Id == fixture.ProjectId);
        if (project.PcrVersionId is null)
        {
            var pcr = PostgreSqlPersistenceTests.CreatePcrVersion(fixture.OrganizationId, PcrPublicationStatus.Published);
            db.PcrVersions.Add(pcr);
            project.PcrVersionId = pcr.Id;
            await db.SaveChangesAsync();
        }
        return await new InventorySnapshotReader(db).ReadAsync(fixture.ProjectId, default);
    }
}
