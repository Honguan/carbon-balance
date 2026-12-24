using System.Security.Claims;
using System.Text.Json;
using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Integration.Tests;

/// <summary>Inventory creation guards, stage applicability rules and export guards run without a Razor PageModel.
/// PCR compatibility of new inventories is covered end to end by <see cref="PcrSelectionTests"/>.</summary>
public sealed class InventoryProjectServiceTests
{
    [Fact]
    public async Task Create_RejectsDeniedCallersAndIncompleteInput()
    {
        var fixture = await SeedAsync("Draft");
        await using var db = Db(fixture.OrganizationId);
        var input = new InventoryInput(fixture.ProductVersionId, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), "1 piece", "piece",
            "cradle-to-grave", "mass", "by mass", null, null, null, fixture.PcrId);

        Assert.Equal(OperationStatus.Forbidden, (await Service(db, fixture, allowed: false).CreateAsync(Context(), input, default)).Status);
        var service = Service(db, fixture, allowed: true);
        Assert.Equal("請提供有效期間、功能單位與 PCR 版本識別。",
            (await service.CreateAsync(Context(), input with { PeriodStart = new DateOnly(2027, 1, 1) }, default)).Message);
        Assert.Equal("請先建立並選擇產品版本與已發布 PCR 版本。",
            (await service.CreateAsync(Context(), input with { PcrVersionId = Guid.Empty }, default)).Message);
        Assert.Equal("productVersionId", (await service.CreateAsync(Context(), input with { ProductVersionId = Guid.NewGuid() }, default)).Key);

        await using var verify = Db(fixture.OrganizationId);
        Assert.Equal(1, await verify.InventoryProjectVersions.CountAsync());
        Assert.False(await verify.AuditEvents.AnyAsync());
    }

    [Fact]
    public async Task StageApplicability_EnforcesPcrReasonAndActivityRules()
    {
        var fixture = await SeedAsync("Draft", withActivityOnManufacturing: true);
        await using var db = Db(fixture.OrganizationId);
        var service = Service(db, fixture, allowed: true);

        var mandatory = await service.SetStageApplicabilityAsync(Context(), fixture.ProjectId, [new(fixture.RawMaterialStageId, false, "skip", Version(fixture, fixture.RawMaterialStageId))], default);
        Assert.Equal("原料取得階段：階段適用性不可違反已選 PCR 的必要或禁止規則。", mandatory.Details!.Single());
        var noReason = await service.SetStageApplicabilityAsync(Context(), fixture.ProjectId, [new(fixture.UseStageId, false, " ", Version(fixture, fixture.UseStageId))], default);
        Assert.Equal("使用階段：不適用階段必須填寫原因。", noReason.Details!.Single());
        var withActivity = await service.SetStageApplicabilityAsync(Context(), fixture.ProjectId, [new(fixture.ManufacturingStageId, false, "n/a", Version(fixture, fixture.ManufacturingStageId))], default);
        Assert.Equal("製造階段：已有活動數據的階段不可標記為不適用。", withActivity.Details!.Single());
        Assert.Equal(OperationStatus.Conflict,
            (await service.SetStageApplicabilityAsync(Context(), fixture.ProjectId, [new(fixture.UseStageId, false, "n/a", Version(fixture, fixture.UseStageId) + 1)], default)).Status);

        // One refused stage keeps the whole submission from being applied.
        var partly = await service.SetStageApplicabilityAsync(Context(), fixture.ProjectId,
            [new(fixture.UseStageId, false, "n/a", Version(fixture, fixture.UseStageId)), new(fixture.RawMaterialStageId, false, "skip", Version(fixture, fixture.RawMaterialStageId))], default);
        Assert.Single(partly.Details!);
        await using (var unchanged = Db(fixture.OrganizationId))
            Assert.True((await unchanged.LifecycleStageDeclarations.AsNoTracking().SingleAsync(item => item.Id == fixture.UseStageId)).IsApplicable);
        Assert.Equal(OperationStatus.NotFound, (await service.SetStageApplicabilityAsync(Context(), Guid.NewGuid(), [new(fixture.UseStageId, false, "n/a", 0)], default)).Status);

        var changed = await service.SetStageApplicabilityAsync(Context(), fixture.ProjectId, [new(fixture.UseStageId, false, " not used ", Version(fixture, fixture.UseStageId))], default);
        Assert.True(changed.Succeeded);
        Assert.Equal(fixture.ProjectId, changed.ProjectVersionId);

        await using var verify = Db(fixture.OrganizationId);
        var use = await verify.LifecycleStageDeclarations.AsNoTracking().SingleAsync(item => item.Id == fixture.UseStageId);
        Assert.Equal((false, "not used"), (use.IsApplicable, use.Reason));
        Assert.Equal(["concurrency.rejected", "inventory.stage.applicability.changed"],
            (await verify.AuditEvents.AsNoTracking().Select(item => item.Action).ToArrayAsync()).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task StageApplicability_IsLockedAfterSubmission()
    {
        var fixture = await SeedAsync("Submitted");
        await using var db = Db(fixture.OrganizationId);

        var result = await Service(db, fixture, allowed: true)
            .SetStageApplicabilityAsync(Context(), fixture.ProjectId, [new(fixture.UseStageId, false, "n/a", Version(fixture, fixture.UseStageId))], default);

        Assert.Equal(OperationStatus.BadRequest, result.Status);
    }

    [Theory]
    [InlineData("Draft")]
    [InlineData("ChangesRequested")]
    public async Task Declarations_AreUpdatedAndAudited(string status)
    {
        var fixture = await SeedAsync(status);
        await using var db = Db(fixture.OrganizationId);

        var result = await Service(db, fixture, allowed: true).UpdateDeclarationsAsync(
            Context(), fixture.ProjectId, " none ", "grid mix", null, ProjectVersion(fixture), default);

        Assert.True(result.Succeeded);
        Assert.Equal(fixture.ProjectId, result.ProjectVersionId);
        await using var verify = Db(fixture.OrganizationId);
        var project = await verify.InventoryProjectVersions.AsNoTracking().SingleAsync();
        Assert.Equal(("none", "grid mix", ""), (project.Exclusions, project.Assumptions, project.EstimationReason));
        var audit = await verify.AuditEvents.AsNoTracking().SingleAsync();
        Assert.Equal(("inventory.declarations.changed", "InventoryProjectVersion", fixture.ProjectId),
            (audit.Action, audit.ResourceType, audit.ResourceId));
        Assert.NotEqual(audit.BeforeHash, audit.AfterHash);
        using var metadata = JsonDocument.Parse(audit.MetadataJson);
        var change = metadata.RootElement.GetProperty("safeChanges").GetProperty("Assumptions");
        Assert.Equal(("", "grid mix"), (change.GetProperty("before").GetString(), change.GetProperty("after").GetString()));
    }

    [Fact]
    public async Task Declarations_RejectionsChangeNothing()
    {
        var fixture = await SeedAsync("Draft", cutoffThresholdPercent: 1m);
        var other = await SeedAsync("Draft");
        await using var db = Db(fixture.OrganizationId);
        var service = Service(db, fixture, allowed: true);
        var version = ProjectVersion(fixture);

        Assert.Equal(OperationStatus.Forbidden, (await Service(db, fixture, allowed: false)
            .UpdateDeclarationsAsync(Context(), fixture.ProjectId, "none", null, null, version, default)).Status);
        Assert.Equal(OperationStatus.NotFound,
            (await service.UpdateDeclarationsAsync(Context(), other.ProjectId, "none", null, null, ProjectVersion(other), default)).Status);
        var cutoff = await service.UpdateDeclarationsAsync(Context(), fixture.ProjectId, " ", null, null, version, default);
        Assert.StartsWith("PCR-CUTOFF-DISCLOSURE", cutoff.Message);
        var tooLong = await service.UpdateDeclarationsAsync(Context(), fixture.ProjectId, "none", new string('a', 4001), null, version, default);
        Assert.Equal(OperationStatus.Invalid, tooLong.Status);
        Assert.Equal(OperationStatus.Conflict,
            (await service.UpdateDeclarationsAsync(Context(), fixture.ProjectId, "none", null, null, version + 1, default)).Status);

        await using var verify = Db(fixture.OrganizationId);
        Assert.Equal(string.Empty, (await verify.InventoryProjectVersions.AsNoTracking().SingleAsync()).Exclusions);
        Assert.Equal("concurrency.rejected", (await verify.AuditEvents.AsNoTracking().SingleAsync()).Action);
        await using var untouched = Db(other.OrganizationId);
        Assert.Equal(string.Empty, (await untouched.InventoryProjectVersions.AsNoTracking().SingleAsync()).Exclusions);
    }

    [Theory]
    [InlineData("Submitted")]
    [InlineData("Approved")]
    public async Task Declarations_AreLockedOutsideEditableStates(string status)
    {
        var fixture = await SeedAsync(status);
        await using var db = Db(fixture.OrganizationId);

        var result = await Service(db, fixture, allowed: true)
            .UpdateDeclarationsAsync(Context(), fixture.ProjectId, "none", null, null, ProjectVersion(fixture), default);

        Assert.Equal(OperationStatus.BadRequest, result.Status);
        await using var verify = Db(fixture.OrganizationId);
        Assert.Equal(string.Empty, (await verify.InventoryProjectVersions.AsNoTracking().SingleAsync()).Exclusions);
        Assert.False(await verify.AuditEvents.AnyAsync());
    }

    [Fact]
    public async Task Declarations_MakeTheExistingCalculationStaleWithoutChangingIt()
    {
        var fixture = await SeedAsync("Draft", withActivityOnManufacturing: true);
        string manifest;
        await using (var seed = Db(fixture.OrganizationId))
        {
            var (json, sha256) = CanonicalManifest.Create(
                await new InventorySnapshotReader(seed).ReadAsync(fixture.ProjectId, default),
                CalculationBuildProvenance.Create("declaration-test", new string('c', 40)));
            manifest = json;
            seed.CalculationRuns.Add(new CalculationRunRecord
            {
                Id = Guid.NewGuid(),
                OrganizationId = fixture.OrganizationId,
                ProjectVersionId = fixture.ProjectId,
                CanonicalInputManifest = json,
                InputSha256 = sha256,
                EngineBuild = "fixture",
                RuleSetVersion = "fixture",
                UnitCatalogueVersion = "fixture",
                GwpVersion = "fixture",
                PcrVersion = "none",
                DataQualitySummaryJson = "{}",
                CreatedAt = DateTimeOffset.UtcNow
            });
            await seed.SaveChangesAsync();
        }
        async Task<bool> IsStaleAsync()
        {
            await using var read = Db(fixture.OrganizationId);
            var assessment = await InventoryServices.Readiness(read).AssessAsync(fixture.ProjectId, [], default);
            return assessment.Report.Findings.Any(item => item.Code == "RDY-CALC-STALE");
        }
        Assert.False(await IsStaleAsync());

        await using var db = Db(fixture.OrganizationId);
        Assert.True((await Service(db, fixture, allowed: true).UpdateDeclarationsAsync(
            Context(), fixture.ProjectId, null, "grid mix", null, ProjectVersion(fixture), default)).Succeeded);

        Assert.True(await IsStaleAsync());
        await using var verify = Db(fixture.OrganizationId);
        Assert.Equal(manifest, (await verify.CalculationRuns.AsNoTracking().SingleAsync()).CanonicalInputManifest);
    }

    [Fact]
    public async Task Export_RequiresPermissionAndAnExistingRun()
    {
        var fixture = await SeedAsync("Draft");
        await using var db = Db(fixture.OrganizationId);

        // Guards return before the snapshot is read.
        Assert.Equal(OperationStatus.Forbidden, (await new InventoryExportService(db, new Authorizer(false), null!, null!, null!)
            .ExportExcelAsync(Context(), fixture.ProjectId, null, default)).Status);
        var export = new InventoryExportService(db, new Authorizer(true), null!, null!, null!);
        Assert.Equal(OperationStatus.NotFound, (await export.ExportExcelAsync(Context(), Guid.NewGuid(), null, default)).Status);
        Assert.Equal(OperationStatus.NotFound, (await export.ExportExcelAsync(Context(), fixture.ProjectId, Guid.NewGuid(), default)).Status);
    }

    private sealed record Fixture(Guid OrganizationId, Guid ProductVersionId, Guid PcrId, Guid ProjectId,
        Guid RawMaterialStageId, Guid ManufacturingStageId, Guid UseStageId);

    private static InventoryProjectService Service(CarbonFootprintDbContext db, Fixture fixture, bool allowed) =>
        new(db, new Authorizer(allowed), new Scope(fixture.OrganizationId));

    private static uint Version(Fixture fixture, Guid declarationId)
    {
        using var db = Db(fixture.OrganizationId);
        return db.LifecycleStageDeclarations.AsNoTracking().Single(item => item.Id == declarationId).RowVersion;
    }

    private static uint ProjectVersion(Fixture fixture)
    {
        using var db = Db(fixture.OrganizationId);
        return db.InventoryProjectVersions.AsNoTracking().Single(item => item.Id == fixture.ProjectId).RowVersion;
    }

    private static OperationContext Context() =>
        new(new ClaimsPrincipal(new ClaimsIdentity()), Guid.NewGuid(), "inv-" + Guid.NewGuid().ToString("N"), null);

    private static async Task<Fixture> SeedAsync(
        string status, bool withActivityOnManufacturing = false, decimal cutoffThresholdPercent = 0m)
    {
        var organizationId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var productVersionId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var pcrId = Guid.NewGuid();
        var stageIds = Enum.GetValues<LifecycleStage>().ToDictionary(stage => stage, _ => Guid.NewGuid());
        await using var seed = Db(organizationId);
        seed.Organizations.Add(new OrganizationRecord { Id = organizationId, Name = "Inventory fixture" });
        seed.Products.Add(new ProductRecord { Id = productId, OrganizationId = organizationId, Name = "Inventory", CategoryCode = "ELECTRONICS-1" });
        seed.ProductVersions.Add(new ProductVersionRecord
        {
            Id = productVersionId,
            OrganizationId = organizationId,
            ProductId = productId,
            VersionNumber = 1,
            NameZhTw = "Inventory"
        });
        seed.PcrVersions.Add(new PcrVersionRecord
        {
            Id = pcrId,
            OrganizationId = organizationId,
            RuleSetId = Guid.NewGuid(),
            RegistrationNumber = $"PCR-{pcrId:N}",
            VersionNumber = 1,
            Title = "Inventory PCR",
            CutoffThresholdPercent = cutoffThresholdPercent,
            PublicationStatus = "Draft",
            SourceReference = "https://example.test/pcr"
        });
        seed.PcrStageRules.Add(new PcrStageRuleRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            PcrVersionId = pcrId,
            LifecycleStage = (int)LifecycleStage.RawMaterial,
            Requirement = "Mandatory"
        });
        seed.InventoryProjectVersions.Add(new InventoryProjectVersionRecord
        {
            Id = projectId,
            OrganizationId = organizationId,
            ProductVersionId = productVersionId,
            VersionNumber = 1,
            PeriodStart = new DateOnly(2026, 1, 1),
            PeriodEnd = new DateOnly(2026, 12, 31),
            FunctionalUnit = "1 piece",
            PcrVersion = "none",
            WorkflowStatus = status,
            PcrVersionId = pcrId
        });
        seed.LifecycleStageDeclarations.AddRange(stageIds.Select(pair => new LifecycleStageDeclarationRecord
        {
            Id = pair.Value,
            OrganizationId = organizationId,
            InventoryProjectVersionId = projectId,
            LifecycleStage = (int)pair.Key,
            IsApplicable = true
        }));
        if (withActivityOnManufacturing)
        {
            var factorId = Guid.NewGuid();
            seed.EmissionFactorVersions.Add(new EmissionFactorVersionRecord
            {
                Id = factorId,
                OrganizationId = organizationId,
                FactorId = Guid.NewGuid(),
                VersionNumber = 1,
                Name = "Energy",
                Value = 1m,
                NumeratorUnitCode = "kgCO2e",
                DenominatorUnitCode = "kWh",
                Geography = "TW",
                ValidFrom = new DateOnly(2026, 1, 1),
                PublicationStatus = "Published",
                SourceDatasetVersion = "v1",
                LicenseCode = "CC0",
                SourceType = "government-database",
                SourceName = "MOENV",
                SourceReference = "https://example.test/factor",
                DatasetName = "dataset",
                OriginalDocumentName = "factor.csv",
                OriginalDocumentSha256 = new string('a', 64),
                Applicability = "global",
                ReviewStatus = "Approved"
            });
            seed.ActivityData.Add(new ActivityDataRecord
            {
                Id = Guid.NewGuid(),
                OrganizationId = organizationId,
                InventoryProjectVersionId = projectId,
                LifecycleStage = (int)LifecycleStage.Manufacturing,
                Name = "Electricity",
                ActivityKind = "Energy",
                RawValue = 1m,
                RawUnitCode = "kWh",
                CanonicalValue = 1m,
                CanonicalUnitCode = "kWh",
                AmountFormulaId = CarbonFootprint.Domain.Modules.Calculations.ActivityAmountFormula.DirectFormulaId,
                FormulaInputsJson = "{}",
                ConversionRuleVersion = "units-p0-v2",
                PeriodStart = new DateOnly(2026, 1, 1),
                PeriodEnd = new DateOnly(2026, 12, 31),
                FactorVersionId = factorId,
                AllocationFactor = 1m,
                DataQuality = "measured"
            });
        }
        await seed.SaveChangesAsync();
        return new Fixture(organizationId, productVersionId, pcrId, projectId,
            stageIds[LifecycleStage.RawMaterial], stageIds[LifecycleStage.Manufacturing], stageIds[LifecycleStage.Use]);
    }

    private static DbContextOptions<CarbonFootprintDbContext> Options() => new DbContextOptionsBuilder<CarbonFootprintDbContext>()
        .UseNpgsql(Environment.GetEnvironmentVariable("CARBON_TEST_DB_CONNECTION") ?? throw new InvalidOperationException("Isolated database required"))
        .UseSnakeCaseNamingConvention().Options;
    private static CarbonFootprintDbContext Db(Guid organizationId) => new(Options(), new Scope(organizationId));
    private sealed record Scope(Guid Id) : IOrganizationScope { public Guid? OrganizationId => Id; }
    private sealed class Authorizer(bool allowed) : IOperationAuthorizer
    {
        public Task<bool> IsAllowedAsync(OperationContext context, OrganizationPermission permission, bool requireMfa) => Task.FromResult(allowed);
    }
}
