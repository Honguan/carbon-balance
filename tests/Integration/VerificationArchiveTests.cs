using System.IO.Compression;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Factors;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Standards;
using CarbonFootprint.Domain.Modules.Units;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Persistence;
using CarbonFootprint.Web.Pages;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using static CarbonFootprint.Integration.Tests.PostgreSqlPersistenceTests;

namespace CarbonFootprint.Integration.Tests;

/// <summary>Verification archive v2 and change-impact listing against a real calculated run.</summary>
public sealed class VerificationArchiveTests
{
    [Fact]
    public async Task Archive_ContainsEveryRunDerivedFile_HashListVerifies_AndIgnoresLaterProjectChanges()
    {
        var (organizationId, projectId, runId, activityId, _) = await SeedCalculatedAsync();
        AuditArchiveArtifact first;
        await using (var db = CreateContext(organizationId))
            first = (await new AuditArchive(db, new Scope(organizationId)).BuildAsync(runId, default))!;

        var files = Read(first.Bytes);
        foreach (var name in new[]
                 {
                     "archive-info.json", "report.md", "inventory-workbook.xlsx", "calculation-lines.csv", "stage-summaries.csv",
                     "factor-register.csv", "unit-conversion-trace.csv", "allocation-trace.csv", "evidence-index.csv",
                     "validation-report.csv", "review-records.json", "audit.json", "canonical-input-manifest.json", "hashes.sha256"
                 })
            Assert.True(files.ContainsKey(name), name);
        var listed = Encoding.UTF8.GetString(files["hashes.sha256"]).TrimEnd('\n').Split('\n')
            .Select(line => line.Split("  ", 2)).ToDictionary(parts => parts[1], parts => parts[0]);
        Assert.Equal(files.Keys.Where(name => name != "hashes.sha256").Order(StringComparer.Ordinal), listed.Keys);
        foreach (var (name, hash) in listed) Assert.Equal(hash, Convert.ToHexStringLower(SHA256.HashData(files[name])));
        Assert.Equal(first.ArchiveSha256, Convert.ToHexStringLower(SHA256.HashData(files["hashes.sha256"])));
        var info = Encoding.UTF8.GetString(files["archive-info.json"]);
        Assert.Contains("\"archiveSchemaVersion\":\"verification-archive-v2\"", info, StringComparison.Ordinal);
        Assert.Contains(ActivityAmountFormula.DirectFormulaId, info, StringComparison.Ordinal);
        Assert.Contains(activityId.ToString("D"), Encoding.UTF8.GetString(files["calculation-lines.csv"]), StringComparison.Ordinal);
        var factorRow = Encoding.UTF8.GetString(files["factor-register.csv"]).Split('\n')[1];
        Assert.Contains("\"Archive factor\"", factorRow, StringComparison.Ordinal);
        Assert.Contains("\"Published\"", factorRow, StringComparison.Ordinal);

        // Change current project data after the run; the archive must still describe the run, byte for byte.
        await using (var db = CreateContext(organizationId))
        {
            var activity = await db.ActivityData.SingleAsync(item => item.Id == activityId);
            activity.CanonicalValue = 99m;
            activity.Name = "Edited later";
            (await db.InventoryProjectVersions.SingleAsync(item => item.Id == projectId)).FunctionalUnit = "edited later";
            await db.SaveChangesAsync();
        }
        AuditArchiveArtifact replay;
        await using (var db = CreateContext(organizationId))
            replay = (await new AuditArchive(db, new Scope(organizationId)).BuildAsync(runId, default, first.CutoffTimestamp, first.CutoffId))!;
        Assert.Equal(first.Bytes, replay.Bytes);
        Assert.Equal(first.ArchiveSha256, replay.ArchiveSha256);
        Assert.DoesNotContain("Edited later", Encoding.UTF8.GetString(Read(replay.Bytes)["unit-conversion-trace.csv"]), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunEvidence_AppearsInReviewRecords_AndLeavesTheEvidenceIndexUnchanged()
    {
        var (organizationId, _, runId, _, _) = await SeedCalculatedAsync();
        await using var db = CreateContext(organizationId);
        var before = Read((await new AuditArchive(db, new Scope(organizationId)).BuildAsync(runId, default))!.Bytes);
        InventoryServices.AddEvidence(db, organizationId, runId, new string('7', 64), "workings.xlsx", targetType: "CalculationRun");
        await db.SaveChangesAsync();

        var after = Read((await new AuditArchive(db, new Scope(organizationId)).BuildAsync(runId, default))!.Bytes);
        Assert.Equal(before["evidence-index.csv"], after["evidence-index.csv"]);
        using var review = System.Text.Json.JsonDocument.Parse(after["review-records.json"]);
        var entry = Assert.Single(review.RootElement.GetProperty("supportingEvidence").EnumerateArray());
        Assert.Equal("CalculationRun", entry.GetProperty("targetType").GetString());
        Assert.Equal(new string('7', 64), entry.GetProperty("sha256").GetString());
    }

    [Fact]
    public async Task ArchiveDownload_IsAuthorizedAndAuditedWithTheArchiveDigest()
    {
        var (organizationId, _, runId, _, _) = await SeedCalculatedAsync();
        ReportsModel Page(CarbonFootprintDbContext db, bool allowed) => new(db, new Authorization(allowed), new Scope(organizationId),
            InventoryServices.Reports(db, new Authorization(allowed), new Scope(organizationId)))
        {
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };

        await using (var db = CreateContext(organizationId))
            Assert.IsType<ForbidResult>(await Page(db, allowed: false).OnPostVerificationArchiveAsync(runId, default));
        await using var context = CreateContext(organizationId);
        var page = Page(context, allowed: true);
        var file = Assert.IsType<FileContentResult>(await page.OnPostVerificationArchiveAsync(runId, default));

        var digest = page.Response.Headers["X-Archive-Sha256"].ToString();
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Read(file.FileContents)["hashes.sha256"])), digest);
        var audit = await context.AuditEvents.AsNoTracking().SingleAsync(item => item.Action == "report.verification-archive-exported");
        using var metadata = System.Text.Json.JsonDocument.Parse(audit.MetadataJson);
        Assert.Equal(digest, metadata.RootElement.GetProperty("archiveSha256").GetString());
        Assert.Equal("export", metadata.RootElement.GetProperty("operation").GetString());
    }

    [Fact]
    public async Task RunReports_RefuseDeniedCallers_OtherOrganizations_AndDamagedSnapshots_WithoutAnAuditEvent()
    {
        var (organizationId, _, runId, _, _) = await SeedCalculatedAsync();
        var damagedId = Guid.NewGuid();
        await using (var db = CreateContext(organizationId))
        {
            var damaged = await db.CalculationRuns.AsNoTracking().SingleAsync(item => item.Id == runId);
            (damaged.Id, damaged.InputSha256) = (damagedId, new string('0', 64));
            db.CalculationRuns.Add(damaged);
            await db.SaveChangesAsync();
        }
        async Task<OperationStatus[]> ExportAllAsync(Guid organization, Guid id, bool allowed)
        {
            await using var db = CreateContext(organization);
            var reports = InventoryServices.Reports(db, new Authorization(allowed), new Scope(organization));
            var caller = new OperationContext(new System.Security.Claims.ClaimsPrincipal(), Guid.NewGuid(), "run-reports", null);
            return
            [
                (await reports.ExportInventoryCsvAsync(caller, id, default)).Status,
                (await reports.ExportEvidenceIndexCsvAsync(caller, id, default)).Status,
                (await reports.ExportManifestAsync(caller, id, default)).Status,
                (await reports.ExportVerificationArchiveAsync(caller, id, null, null, default)).Status
            ];
        }

        Assert.All(await ExportAllAsync(organizationId, runId, allowed: false), status => Assert.Equal(OperationStatus.Forbidden, status));
        Assert.All(await ExportAllAsync(Guid.NewGuid(), runId, allowed: true), status => Assert.Equal(OperationStatus.NotFound, status));
        Assert.All(await ExportAllAsync(organizationId, damagedId, allowed: true), status => Assert.Equal(OperationStatus.Conflict, status));
        await using (var verify = CreateContext(organizationId))
            Assert.False(await verify.AuditEvents.AnyAsync(item => item.Action.StartsWith("report.")));

        Assert.All(await ExportAllAsync(organizationId, runId, allowed: true), status => Assert.Equal(OperationStatus.Succeeded, status));
        await using (var verify = CreateContext(organizationId))
            Assert.Equal(4, await verify.AuditEvents.CountAsync(item => item.Action.StartsWith("report.") && item.ResourceId == runId));
    }

    [Fact]
    public async Task ImpactList_NamesWithdrawnAndSupersededFactors_OldUnitsAndFormulas_AndInvalidEvidence_ButNotTerminalVersions()
    {
        var (organizationId, projectId, runId, activityId, factorId) = await SeedCalculatedAsync();
        Guid terminalProjectId;
        await using (var db = CreateContext(organizationId))
        {
            var factor = await db.EmissionFactorVersions.SingleAsync(item => item.Id == factorId);
            factor.PublicationStatus = FactorPublicationStatus.Withdrawn.ToString();
            var successor = CreateFactorVersion(organizationId, factor.FactorId, "Successor", 3m, FactorPublicationStatus.Published,
                FactorReviewStatus.Approved, "https://example.test/successor", "successor.csv", new string('e', 64));
            successor.VersionNumber = factor.VersionNumber + 1;
            successor.SupersedesVersionId = factor.Id;
            db.EmissionFactorVersions.Add(successor);
            var run = await db.CalculationRuns.SingleAsync(item => item.Id == runId);
            Assert.NotEqual(UnitCatalogue.CurrentVersion, run.UnitCatalogueVersion);
            // Published PCR versions are immutable: a formula change arrives as a newly bound PCR version.
            var newerPcr = CreatePcrVersion(organizationId, PcrPublicationStatus.Published);
            newerPcr.FormulaRuleSetVersion = "formula-rules-v9";
            db.PcrVersions.Add(newerPcr);
            (await db.InventoryProjectVersions.SingleAsync(item => item.Id == projectId)).PcrVersionId = newerPcr.Id;
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE app.activity_data_versions SET evidence_sha256 = {new string('f', 64)} WHERE id = {activityId}");
            var project = await db.InventoryProjectVersions.AsNoTracking().SingleAsync(item => item.Id == projectId);
            terminalProjectId = Guid.NewGuid();
            db.InventoryProjectVersions.Add(new InventoryProjectVersionRecord
            {
                Id = terminalProjectId,
                OrganizationId = organizationId,
                ProductVersionId = project.ProductVersionId,
                VersionNumber = 9,
                PeriodStart = project.PeriodStart,
                PeriodEnd = project.PeriodEnd,
                FunctionalUnit = "1 kg product",
                PcrVersionId = project.PcrVersionId,
                PcrVersion = project.PcrVersion,
                WorkflowStatus = nameof(InventoryWorkflowStatus.Revoked)
            });
            db.ActivityData.Add(new ActivityDataRecord
            {
                Id = Guid.NewGuid(),
                OrganizationId = organizationId,
                InventoryProjectVersionId = terminalProjectId,
                LifecycleStage = 0,
                Name = "Terminal",
                ActivityKind = "Material",
                RawValue = 1m,
                RawUnitCode = "kg",
                CanonicalValue = 1m,
                CanonicalUnitCode = "kg",
                AmountFormulaId = ActivityAmountFormula.DirectFormulaId,
                FormulaInputsJson = "{}",
                ConversionRuleVersion = "units-p0-v1",
                PeriodStart = project.PeriodStart,
                PeriodEnd = project.PeriodEnd,
                FactorVersionId = factorId,
                AllocationFactor = 1m,
                DataQuality = "measured"
            });
            await db.SaveChangesAsync();
        }

        await using var read = CreateContext(organizationId);
        var impacts = await ChangeImpactQuery.ListAsync(read, default);
        Assert.DoesNotContain(impacts, item => item.ProjectVersionId == terminalProjectId);
        Assert.Equal(
            [ChangeImpactReason.FactorWithdrawn, ChangeImpactReason.FactorSuperseded, ChangeImpactReason.FormulaChanged,
                ChangeImpactReason.UnitCatalogueChanged, ChangeImpactReason.EvidenceInvalid],
            impacts.Where(item => item.ProjectVersionId == projectId).Select(item => item.Reason).ToArray());
        Assert.All(impacts, item => Assert.Equal(runId, item.LatestRunId));
    }

    [Fact]
    public async Task ImpactList_ForOneProject_EqualsItsRowsInTheFullList()
    {
        var (organizationId, projectId, runId, activityId, factorId) = await SeedCalculatedAsync();
        await using (var db = CreateContext(organizationId))
        {
            (await db.EmissionFactorVersions.SingleAsync(item => item.Id == factorId)).PublicationStatus = FactorPublicationStatus.Withdrawn.ToString();
            var project = await db.InventoryProjectVersions.AsNoTracking().SingleAsync(item => item.Id == projectId);
            var activity = await db.ActivityData.AsNoTracking().SingleAsync(item => item.Id == activityId);
            (project.Id, project.VersionNumber) = (Guid.NewGuid(), 2);
            (activity.Id, activity.InventoryProjectVersionId) = (Guid.NewGuid(), project.Id);
            db.InventoryProjectVersions.Add(project);
            db.ActivityData.Add(activity);
            await db.SaveChangesAsync();
        }

        await using var read = CreateContext(organizationId);
        var all = await ChangeImpactQuery.ListAsync(read, default);
        Assert.Equal(2, all.Select(item => item.ProjectVersionId).Distinct().Count());
        foreach (var id in all.Select(item => item.ProjectVersionId).Distinct())
            Assert.Equal(all.Where(item => item.ProjectVersionId == id), await ChangeImpactQuery.ListAsync(read, default, id));
        Assert.Contains(await ChangeImpactQuery.ListAsync(read, default, projectId), item => item.LatestRunId == runId);
        Assert.Empty(await ChangeImpactQuery.ListAsync(read, default, Guid.NewGuid()));
    }

    [Fact]
    public async Task Reports_ShowTwentyRunsPerPageNewestFirst_AndValidateOnlyThose()
    {
        var (organizationId, _, runId, _, _) = await SeedCalculatedAsync();
        var newest = DateTimeOffset.UtcNow.AddDays(1);
        await using (var db = CreateContext(organizationId))
        {
            for (var index = 0; index < 44; index++)
            {
                var run = await db.CalculationRuns.AsNoTracking().SingleAsync(item => item.Id == runId);
                (run.Id, run.CreatedAt) = (Guid.NewGuid(), newest.AddMinutes(-index));
                if (index == 25) run.InputSha256 = new string('0', 64);
                db.CalculationRuns.Add(run);
            }
            await db.SaveChangesAsync();
        }
        async Task<ReportsModel> Page(int number)
        {
            await using var db = CreateContext(organizationId);
            var page = new ReportsModel(db, new Authorization(true), new Scope(organizationId), InventoryServices.Reports(db, new Authorization(true), new Scope(organizationId))) { RunPage = number, PageContext = new PageContext { HttpContext = new DefaultHttpContext() } };
            await page.OnGetAsync(default);
            return page;
        }

        var pages = new[] { await Page(1), await Page(2), await Page(3) };

        Assert.Equal([20, 20, 5], pages.Select(page => page.Runs.Count));
        Assert.Equal([0, 1, 0], pages.Select(page => page.InvalidRunIds.Count));
        Assert.All(pages, page => Assert.Equal((45, 3), (page.RunTotal, page.RunPageCount)));
        var shown = pages.SelectMany(page => page.Runs).ToArray();
        Assert.Equal(45, shown.Select(run => run.Id).Distinct().Count());
        Assert.Equal(shown.Select(run => run.CreatedAt).OrderDescending(), shown.Select(run => run.CreatedAt));
        Assert.Equal((1, 3), ((await Page(-1)).RunPage, (await Page(99)).RunPage));
    }

    private static Dictionary<string, byte[]> Read(byte[] archive)
    {
        using var zip = new ZipArchive(new MemoryStream(archive));
        return zip.Entries.ToDictionary(entry => entry.FullName, entry =>
        {
            using var buffer = new MemoryStream();
            using (var stream = entry.Open()) stream.CopyTo(buffer);
            return buffer.ToArray();
        });
    }

    private static async Task<(Guid OrganizationId, Guid ProjectId, Guid RunId, Guid ActivityId, Guid FactorId)> SeedCalculatedAsync()
    {
        var organizationId = Guid.NewGuid();
        var activityId = Guid.NewGuid();
        await using var db = CreateContext(organizationId);
        var product = new ProductRecord { Id = Guid.NewGuid(), OrganizationId = organizationId, Name = "Archive" };
        var productVersion = new ProductVersionRecord { Id = Guid.NewGuid(), OrganizationId = organizationId, ProductId = product.Id, VersionNumber = 1, NameZhTw = "Archive" };
        var pcr = CreatePcrVersion(organizationId, PcrPublicationStatus.Published);
        pcr.FormulaRuleSetVersion = ActivityEmissionFormula.PcrFormulaRuleSetV1;
        var factor = CreateFactorVersion(organizationId, Guid.NewGuid(), "Archive factor", 2m, FactorPublicationStatus.Published,
            FactorReviewStatus.Approved, "https://example.test/factor", "factor.csv", new string('a', 64));
        var project = new InventoryProjectVersionRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            ProductVersionId = productVersion.Id,
            VersionNumber = 1,
            PeriodStart = new DateOnly(2026, 1, 1),
            PeriodEnd = new DateOnly(2026, 12, 31),
            FunctionalUnit = "1 kg product",
            DeclaredUnit = "kg",
            SystemBoundary = "cradle-to-grave",
            PcrVersionId = pcr.Id,
            PcrVersion = "archive-pcr-v1",
            WorkflowStatus = "Draft"
        };
        db.Organizations.Add(new OrganizationRecord { Id = organizationId, Name = "Archive" });
        db.Products.Add(product);
        db.ProductVersions.Add(productVersion);
        db.PcrVersions.Add(pcr);
        db.EmissionFactorVersions.Add(factor);
        db.InventoryProjectVersions.Add(project);
        InventoryServices.AddEvidence(db, organizationId, activityId, new string('b', 64));
        db.ActivityData.Add(new ActivityDataRecord
        {
            Id = activityId,
            OrganizationId = organizationId,
            InventoryProjectVersionId = project.Id,
            LifecycleStage = (int)LifecycleStage.RawMaterial,
            Name = "Material",
            ActivityKind = "Material",
            RawValue = 1m,
            RawUnitCode = "kg",
            CanonicalValue = 1m,
            CanonicalUnitCode = "kg",
            AmountFormulaId = ActivityAmountFormula.DirectFormulaId,
            FormulaInputsJson = "{}",
            ConversionRuleVersion = "units-p0-v1",
            PeriodStart = project.PeriodStart,
            PeriodEnd = project.PeriodEnd,
            FactorVersionId = factor.Id,
            AllocationFactor = 1m,
            EvidenceSha256 = new string('b', 64),
            DataQuality = "measured"
        });
        db.LifecycleStageDeclarations.AddRange(Enum.GetValues<LifecycleStage>().Select(stage => new LifecycleStageDeclarationRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            InventoryProjectVersionId = project.Id,
            LifecycleStage = (int)stage,
            IsApplicable = stage == LifecycleStage.RawMaterial,
            Reason = stage == LifecycleStage.RawMaterial ? "" : "Test exclusion"
        }));
        await db.SaveChangesAsync();
        await using var snapshotContext = CreateContext(organizationId);
        var result = new CalculationEngine().Calculate(Guid.NewGuid(),
            await new InventorySnapshotReader(snapshotContext).ReadAsync(project.Id, default),
            CalculationBuildProvenance.Create("archive-test", new string('c', 40)));
        await new CalculationRunStore(db).SaveAsync(result, default);
        var runId = await db.CalculationRuns.Where(item => item.ProjectVersionId == project.Id).Select(item => item.Id).SingleAsync();
        return (organizationId, project.Id, runId, activityId, factor.Id);
    }

    private sealed class Authorization(bool allowed) : IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, IEnumerable<IAuthorizationRequirement> requirements) =>
            Task.FromResult(allowed ? AuthorizationResult.Success() : AuthorizationResult.Failed());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName) =>
            Task.FromResult(allowed ? AuthorizationResult.Success() : AuthorizationResult.Failed());
    }

    private sealed record Scope(Guid Id) : IOrganizationScope { public Guid? OrganizationId => Id; }
}
