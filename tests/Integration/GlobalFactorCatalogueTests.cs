using System.Text.Json;
using CarbonFootprint.Application.Factors;
using CarbonFootprint.Application.Governance;
using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Factors;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Persistence;
using CarbonFootprint.Web.Services;
using Microsoft.EntityFrameworkCore;
using static CarbonFootprint.Integration.Tests.ActivityDataServiceTests;
using static CarbonFootprint.Integration.Tests.PostgreSqlPersistenceTests;

namespace CarbonFootprint.Integration.Tests;

/// <summary>
/// The global catalogue is shared database state, so tests that synchronize or read it share one sequential collection and use names
/// unique to each run; a synchronization withdraws every catalogue record missing from its download, including other
/// tests' records, so assertions only look at this test's own records.
/// </summary>
[Collection(Catalogue)]
public sealed class GlobalFactorCatalogueTests
{
    internal const string Catalogue = "global-factor-catalogue";

    private static string Unique(string name) => $"{name}-{Guid.NewGuid():N}";
    private static string Sha(char c) => new(c, 64);

    private static MoenvFactorSynchronizationService Service(params MoenvFactorRecord[] records) =>
        new(CreateOptions(), new StubMoenvFactorSource(new MoenvFactorDownload(records, 0)));

    private static async Task<Guid> OrganizationAsync()
    {
        var organizationId = Guid.NewGuid();
        await using var context = CreateContext(organizationId);
        context.Organizations.Add(new OrganizationRecord { Id = organizationId, Name = "全域係數目錄測試組織", CreatedAt = DateTimeOffset.UtcNow });
        await context.SaveChangesAsync();
        return organizationId;
    }

    [Fact]
    public async Task FirstAndRepeatedImport_StoreEachOfficialVersionOnceForAllOrganizations()
    {
        var (first, second) = (await OrganizationAsync(), await OrganizationAsync());
        var (electricity, gas) = (Unique("測試電力"), Unique("測試天然氣"));
        // A pre-global organization copy of the same record stays exactly as it was.
        var legacy = CreateFactorVersion(first, Guid.NewGuid(), gas, 2.5m, FactorPublicationStatus.Draft, FactorReviewStatus.Pending,
            MoenvFactorClient.DatasetReference, "CFP_P_02-record-bbbbbbbbbbbb.json", Sha('b'));
        await using (var context = CreateContext(first))
        {
            context.EmissionFactorVersions.Add(legacy);
            await context.SaveChangesAsync();
        }
        var records = new[]
        {
            new MoenvFactorRecord(electricity, 0.5m, "kWh", "環境部", 2026, Sha('a')),
            new MoenvFactorRecord(gas, 2.5m, "kg", "環境部", 2026, Sha('b'))
        };

        var (firstRun, repeatRun) = (Unique("global-first"), Unique("global-repeat"));
        var initial = await Service(records).SynchronizeOrganizationAsync(first, null, firstRun, CancellationToken.None);
        var repeated = await Service(records).SynchronizeOrganizationAsync(second, null, repeatRun, CancellationToken.None);

        Assert.Equal((2, 0), (initial.CreatedCount, initial.UnchangedCount));
        Assert.Equal((0, 2, 0), (repeated.CreatedCount, repeated.UnchangedCount, repeated.WithdrawnCount));
        await using var firstView = CreateContext(first);
        await using var secondView = CreateContext(second);
        var globals = await firstView.EmissionFactorVersions.Where(item => item.OrganizationId == null
            && (item.Name == electricity || item.Name == gas)).OrderBy(item => item.Name).ToArrayAsync();
        Assert.Equal(2, globals.Length);
        Assert.Equal(globals.Select(item => item.Id),
            await secondView.EmissionFactorVersions.Where(item => item.Name == electricity || item.Name == gas).OrderBy(item => item.Name).Select(item => item.Id).ToArrayAsync());
        Assert.All(globals, factor =>
        {
            Assert.Equal((FactorPublicationStatus.Published.ToString(), FactorReviewStatus.NotRequired.ToString(), 1),
                (factor.PublicationStatus, factor.ReviewStatus, factor.VersionNumber));
            Assert.NotEqual(string.Empty, factor.SourceRecordKey);
            Assert.NotNull(factor.PublishedAt);
        });
        var untouched = await firstView.EmissionFactorVersions.SingleAsync(item => item.Id == legacy.Id);
        Assert.Equal((first, "Draft", "Pending"), (untouched.OrganizationId!.Value, untouched.PublicationStatus, untouched.ReviewStatus));
        Assert.Empty(await secondView.EmissionFactorVersions.Where(item => item.Id == legacy.Id).ToArrayAsync());

        var audit = await firstView.SystemAuditEvents.SingleAsync(item => item.Action == "factor.version.synced" && item.ResourceId == globals[0].Id);
        Assert.Equal((null, firstRun, MoenvFactorClient.DatasetReference), (audit.ActorId, audit.CorrelationId, audit.Source));
        Assert.Null(audit.BeforeHash);
        Assert.NotNull(audit.AfterHash);
        using (var metadata = JsonDocument.Parse(audit.MetadataJson))
            Assert.Equal(AuditWriter.SchemaVersion, metadata.RootElement.GetProperty("schemaVersion").GetString());
        Assert.Single(await firstView.SystemAuditEvents.Where(item => item.Action == "factor.synchronization.applied" && item.CorrelationId == repeatRun).ToArrayAsync());
        Assert.Single(await firstView.SystemAuditEvents.Where(item => item.Action == "factor.synchronization.completed" && item.CorrelationId == repeatRun).ToArrayAsync());
    }

    [Fact]
    public async Task ChangedAndRemovedRecords_AreVersionedOrWithdrawn_WhileHistoryKeepsItsVersion()
    {
        var organizationId = await OrganizationAsync();
        var (steel, dropped, kept) = (Unique("鋼"), Unique("移除"), Unique("保留"));
        await Service(new MoenvFactorRecord(steel, 1m, "kg", "環境部", 2025, Sha('1')),
                new MoenvFactorRecord(dropped, 3m, "kg", "環境部", 2025, Sha('3')))
            .SynchronizeOrganizationAsync(organizationId, null, "changed-1", CancellationToken.None);
        await using var view = CreateContext(organizationId);
        var original = await view.EmissionFactorVersions.AsNoTracking().SingleAsync(item => item.Name == steel);

        // Renamed formatting of the department is trimmed into the same stable key, so it is not a new factor.
        var changed = await Service(new MoenvFactorRecord(steel, 1.2m, "kg", " 環境部 ", 2026, Sha('2')),
                new MoenvFactorRecord(kept, 4m, "kg", "環境部", 2026, Sha('4')))
            .SynchronizeOrganizationAsync(organizationId, null, "changed-2", CancellationToken.None);
        Assert.Equal(2, changed.CreatedCount);
        Assert.True(changed.WithdrawnCount >= 1);
        var versions = await view.EmissionFactorVersions.AsNoTracking().Where(item => item.FactorId == original.FactorId)
            .OrderBy(item => item.VersionNumber).ToArrayAsync();
        Assert.Equal([1, 2], versions.Select(item => item.VersionNumber));
        Assert.Equal((FactorPublicationStatus.Withdrawn.ToString(), 1m), (versions[0].PublicationStatus, versions[0].Value));
        Assert.Equal((FactorPublicationStatus.Published.ToString(), 1.2m, original.Id), (versions[1].PublicationStatus, versions[1].Value, versions[1].SupersedesVersionId!.Value));
        var removed = await view.EmissionFactorVersions.AsNoTracking().SingleAsync(item => item.Name == dropped);
        Assert.Equal(FactorPublicationStatus.Withdrawn.ToString(), removed.PublicationStatus);
        Assert.NotNull(removed.WithdrawnAt);
        Assert.Single(await view.SystemAuditEvents.Where(item => item.Action == "factor.version.source-removed" && item.ResourceId == removed.Id).ToArrayAsync());

        // An empty download is treated as a source problem, never as "everything was removed".
        var empty = await Service().SynchronizeOrganizationAsync(organizationId, null, "changed-empty", CancellationToken.None);
        Assert.Equal(0, empty.WithdrawnCount);
        Assert.Equal(FactorPublicationStatus.Published.ToString(),
            (await view.EmissionFactorVersions.AsNoTracking().SingleAsync(item => item.Name == kept)).PublicationStatus);

        // Withdrawn versions cannot be chosen for new activities; the original row and value stay for history.
        var fixture = await SeedAsync("Draft");
        await using var db = Db(fixture.OrganizationId);
        var result = await new ActivityDataService(db, new Authorizer(true), new Scope(fixture.OrganizationId), null!)
            .SaveAsync(Context(), Input(fixture, original.Id, ActivityDataKind.Material), null, default);
        Assert.Equal(OperationStatus.Invalid, result.Status);
        Assert.Equal(1m, (await db.EmissionFactorVersions.AsNoTracking().SingleAsync(item => item.Id == original.Id)).Value);
    }

    [Fact]
    public async Task OrganizationSettings_HideAliasRestrictAndOverride_WithoutChangingTheMaster()
    {
        var name = Unique("設定係數");
        var fixture = await SeedAsync("Draft");
        await Service(new MoenvFactorRecord(name, 2m, "kg", "環境部", 2026, Sha('c')))
            .SynchronizeOrganizationAsync(fixture.OrganizationId, null, "settings", CancellationToken.None);
        await using var db = Db(fixture.OrganizationId);
        var global = await db.EmissionFactorVersions.AsNoTracking().SingleAsync(item => item.Name == name);
        var settings = new FactorCatalogueSettingsService(db, new Authorizer(true), new Scope(fixture.OrganizationId));
        Task<OperationResult> Save(ActivityDataKind kind)
        {
            db.ChangeTracker.Clear();
            return new ActivityDataService(db, new Authorizer(true), new Scope(fixture.OrganizationId), null!)
                .SaveAsync(Context(), Input(fixture, global.Id, kind), null, default);
        }
        async Task<OperationResult> Set(bool hidden, string alias, ActivityDataKind[] kinds, Guid? overrideId)
        {
            db.ChangeTracker.Clear();
            var current = await db.OrganizationFactorSettings.AsNoTracking().SingleOrDefaultAsync(item => item.FactorId == global.FactorId);
            return await settings.SaveAsync(Context(), new FactorCatalogueSettingInput(global.FactorId, hidden, alias, kinds, overrideId),
                current?.RowVersion, default);
        }

        Assert.Equal(OperationStatus.Forbidden, (await new FactorCatalogueSettingsService(db, new Authorizer(false), new Scope(fixture.OrganizationId))
            .SaveAsync(Context(), new FactorCatalogueSettingInput(global.FactorId, true, null, [], null), null, default)).Status);
        Assert.True((await Set(false, "我們的鋼材係數", [ActivityDataKind.Material], null)).Succeeded);
        Assert.True((await Save(ActivityDataKind.Material)).Succeeded);
        Assert.True((await Set(false, "我們的鋼材係數", [ActivityDataKind.MaterialTransport], null)).Succeeded);
        Assert.Contains("限制", (await Save(ActivityDataKind.Material)).Message);
        Assert.True((await Set(true, "我們的鋼材係數", [], null)).Succeeded);
        Assert.Contains("隱藏", (await Save(ActivityDataKind.Material)).Message);
        // fixture.FactorId is a version id, not a logical factor id of this organization.
        Assert.Equal(OperationStatus.Invalid, (await Set(false, "", [], fixture.FactorId)).Status);

        // Override must be this organization's own published factor (the fixture factor is one).
        db.ChangeTracker.Clear();
        var own = await db.EmissionFactorVersions.AsNoTracking().SingleAsync(item => item.Id == fixture.FactorId);
        Assert.Equal(OperationStatus.Invalid, (await Set(false, "", [], global.FactorId)).Status);
        Assert.True((await Set(false, "", [], own.FactorId)).Succeeded);
        Assert.Contains("覆寫", (await Save(ActivityDataKind.Material)).Message);

        db.ChangeTracker.Clear();
        var master = await db.EmissionFactorVersions.AsNoTracking().SingleAsync(item => item.Id == global.Id);
        Assert.Equal((global.Name, global.Value, global.RowVersion), (master.Name, master.Value, master.RowVersion));
        Assert.Equal(4, await db.AuditEvents.CountAsync(item => item.Action == "factor.catalogue-setting.saved"));

        // Another organization neither sees these settings nor is limited by them.
        var other = await SeedAsync("Draft");
        await using var otherDb = Db(other.OrganizationId);
        Assert.Empty(await otherDb.OrganizationFactorSettings.ToArrayAsync());
        Assert.True((await new ActivityDataService(otherDb, new Authorizer(true), new Scope(other.OrganizationId), null!)
            .SaveAsync(Context(), Input(other, global.Id, ActivityDataKind.Material), null, default)).Succeeded);
    }

    [Fact]
    public async Task Organizations_CannotModifyGlobalVersions_ThroughGovernanceOrDirectWrites()
    {
        var name = Unique("唯讀係數");
        var organizationId = await OrganizationAsync();
        await Service(new MoenvFactorRecord(name, 5m, "kg", "環境部", 2026, Sha('e')))
            .SynchronizeOrganizationAsync(organizationId, null, "readonly", CancellationToken.None);
        await using var db = CreateContext(organizationId);
        var global = await db.EmissionFactorVersions.SingleAsync(item => item.Name == name);

        var governance = new FactorGovernanceService(db, new Authorizer(true), new Scope(organizationId));
        Assert.Equal(OperationStatus.Invalid, (await governance.SupersedeAsync(Context(), global.Id,
            new FactorSupersedeInput(9m, "v9", "https://example.test", "doc.pdf", "all"), global.RowVersion, default)).Status);

        global.Value = 9m;
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        db.EmissionFactorVersions.Add(CreateFactorVersion(organizationId, Guid.NewGuid(), name, 1m, FactorPublicationStatus.Draft,
            FactorReviewStatus.Pending, "manual", "manual.pdf", string.Empty));
        var stolen = db.ChangeTracker.Entries<EmissionFactorVersionRecord>().Single().Entity;
        stolen.OrganizationId = null;
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        Assert.Equal(5m, (await db.EmissionFactorVersions.AsNoTracking().SingleAsync(item => item.Id == global.Id)).Value);
    }

    [Fact]
    public async Task Retries_AreAuditedAndKeepTheLastGoodCatalogue()
    {
        var organizationId = await OrganizationAsync();
        var name = Unique("Known good");
        var download = new MoenvFactorDownload([new MoenvFactorRecord(name, 2m, "kg", "Test source", 2026, Sha('a'))], 0);
        await new MoenvFactorSynchronizationService(CreateOptions(), new StubMoenvFactorSource(download))
            .SynchronizeOrganizationAsync(organizationId, null, $"seed-{organizationId:N}", CancellationToken.None);
        await using var context = CreateContext(organizationId);
        var original = await context.EmissionFactorVersions.AsNoTracking().SingleAsync(item => item.Name == name);

        var correlation = $"outage-{organizationId:N}";
        var source = new SequenceMoenvFactorSource(attempt => attempt <= 3
            ? throw new HttpRequestException("secret-api-key-must-not-be-audited", null, System.Net.HttpStatusCode.ServiceUnavailable)
            : download);
        var service = new MoenvFactorSynchronizationService(CreateOptions(), source);
        await Assert.ThrowsAsync<HttpRequestException>(() => service.SynchronizeOrganizationAsync(organizationId, null, correlation, CancellationToken.None));
        Assert.Equal(3, source.Attempts);
        var preserved = await context.EmissionFactorVersions.AsNoTracking().SingleAsync(item => item.Name == name);
        Assert.Equal((original.Id, original.Value, "Published"), (preserved.Id, preserved.Value, preserved.PublicationStatus));
        var attempts = await context.SystemAuditEvents.Where(item => item.CorrelationId == correlation).OrderBy(item => item.Timestamp).ToArrayAsync();
        Assert.Equal(6, attempts.Length);
        foreach (var attempt in attempts)
        {
            Assert.Null(attempt.BeforeHash); Assert.Null(attempt.AfterHash);
            using var attemptMetadata = JsonDocument.Parse(attempt.MetadataJson);
            Assert.Equal("attempt", attemptMetadata.RootElement.GetProperty("operation").GetString());
            Assert.False(string.IsNullOrWhiteSpace(attemptMetadata.RootElement.GetProperty("noMutationReason").GetString()));
        }
        Assert.Single(attempts.Select(item => item.ResourceId).Distinct());
        Assert.All(attempts, item => Assert.DoesNotContain("secret-api-key", item.MetadataJson, StringComparison.Ordinal));
        Assert.Equal([1, 2, 0], attempts.Where(item => item.Action == "factor.synchronization.failed")
            .Select(item => JsonDocument.Parse(item.MetadataJson).RootElement.GetProperty("RetryAfterSeconds").GetInt32()));

        var retryCorrelation = $"retry-{organizationId:N}";
        var retry = await service.SynchronizeOrganizationAsync(organizationId, null, retryCorrelation, CancellationToken.None);
        Assert.Equal((0, 1), (retry.CreatedCount, retry.UnchangedCount));
        Assert.Equal(1, await context.EmissionFactorVersions.CountAsync(item => item.Name == name));
        var success = await context.SystemAuditEvents.SingleAsync(item => item.CorrelationId == retryCorrelation
            && item.Action == "factor.synchronization.completed");
        Assert.Equal(MoenvFactorClient.DatasetReference, success.Source);
        using var metadata = JsonDocument.Parse(success.MetadataJson);
        Assert.Equal(64, metadata.RootElement.GetProperty("InputSha256").GetString()!.Length);
        Assert.Equal("CFP_P_02-2026", metadata.RootElement.GetProperty("SourceVersions")[0].GetString());

        var invalidCorrelation = $"invalid-{organizationId:N}";
        var invalid = new SequenceMoenvFactorSource(_ => throw new InvalidOperationException("secret source payload")
        {
            Data = { ["MoenvErrorCode"] = "source-schema-invalid" }
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => new MoenvFactorSynchronizationService(CreateOptions(), invalid)
            .SynchronizeOrganizationAsync(organizationId, null, invalidCorrelation, CancellationToken.None));
        Assert.Equal(1, invalid.Attempts);
        var invalidAudit = await context.SystemAuditEvents.SingleAsync(item => item.CorrelationId == invalidCorrelation
            && item.Action == "factor.synchronization.failed");
        using var invalidMetadata = JsonDocument.Parse(invalidAudit.MetadataJson);
        Assert.Equal("source-schema-invalid", invalidMetadata.RootElement.GetProperty("ErrorCode").GetString());
        Assert.DoesNotContain("secret", invalidAudit.MetadataJson, StringComparison.Ordinal);
    }

    private static ActivityInput Input(Fixture fixture, Guid factorVersionId, ActivityDataKind kind) => new(
        fixture.ProjectId, LifecycleStage.RawMaterial, kind, "Global factor use", null, "supplier", null, null,
        "measured", null, "supplier", null, "meter", null, "invoice-1", 1m, null, null, null, null, null,
        "kg", "kg", factorVersionId, 1m, false, null, "primary");
}
