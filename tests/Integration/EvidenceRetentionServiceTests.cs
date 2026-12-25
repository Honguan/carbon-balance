using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Evidence;
using CarbonFootprint.Infrastructure.Evidence;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static CarbonFootprint.Integration.Tests.ActivityDataServiceTests;

namespace CarbonFootprint.Integration.Tests;

/// <summary>Evidence retention period, eligibility, two-person disposition and its effect on access and stored bytes.</summary>
public sealed class EvidenceRetentionServiceTests
{
    [Fact]
    public async Task Disposition_NeedsExpiryNoCurrentUseAndASecondManager_ThenEndsAccessAndReleasesTheBytes()
    {
        var fixture = await SeedAsync("Superseded", withActivity: true);
        var organizationId = fixture.OrganizationId;
        var old = await AddVersionAsync(fixture, yearsAgo: 6, EvidenceTargetTypes.Activity, fixture.ActivityId);
        var recent = await AddVersionAsync(fixture, yearsAgo: 4, EvidenceTargetTypes.Activity, fixture.ActivityId);
        var recentlyLocked = await AddVersionAsync(fixture, yearsAgo: 6, EvidenceTargetTypes.Activity, fixture.ActivityId, lockedYearsAgo: 1);
        var publishedFactor = await AddVersionAsync(fixture, yearsAgo: 6, EvidenceTargetTypes.Factor, fixture.FactorId);
        var requester = Context() with { ActorId = Guid.NewGuid() };
        var approver = Context() with { ActorId = Guid.NewGuid() };

        Assert.Empty(await EligibleAsync(organizationId));
        Assert.Equal(OperationStatus.Forbidden, (await RunAsync(organizationId, service => service.SetPeriodAsync(requester, 5, null, default), allowed: false)).Status);
        Assert.Equal(OperationStatus.Invalid, (await RunAsync(organizationId, service => service.SetPeriodAsync(requester, 0, null, default))).Status);
        Assert.True((await RunAsync(organizationId, service => service.SetPeriodAsync(requester, 5, null, default))).Succeeded);
        Assert.Equal([old], await EligibleAsync(organizationId));

        foreach (var protectedId in new[] { recent, recentlyLocked, publishedFactor })
            Assert.Equal(OperationStatus.Invalid, (await RunAsync(organizationId, service => service.RequestAsync(requester, [old, protectedId], "到期", default))).Status);
        Assert.Equal(OperationStatus.Invalid, (await RunAsync(organizationId, service => service.RequestAsync(requester, [old], " ", default))).Status);
        Assert.Equal(OperationStatus.Invalid, (await RunAsync(Guid.NewGuid(), service => service.RequestAsync(requester, [old], "到期", default), seedOrganization: true)).Status);
        Assert.True((await RunAsync(organizationId, service => service.RequestAsync(requester, [old], "到期", default))).Succeeded);
        Assert.Empty(await EligibleAsync(organizationId));
        var disposition = await PendingAsync(organizationId);
        Assert.Contains("不可再連結", await LinkMessageAsync(fixture, old));
        Assert.NotNull(await OpenAsync(organizationId, old));

        Assert.Contains("職責分離", (await RunAsync(organizationId, service => service.DecideAsync(requester, [disposition], true, default))).Message);
        // The inventory is current again, so approval is refused until the request is rejected and made anew.
        await SetStatusAsync(fixture, "Published");
        Assert.Equal(OperationStatus.Invalid, (await RunAsync(organizationId, service => service.DecideAsync(approver, [disposition], true, default))).Status);
        Assert.True((await RunAsync(organizationId, service => service.DecideAsync(requester, [disposition], false, default))).Succeeded);
        await SetStatusAsync(fixture, "Superseded");
        Assert.True((await RunAsync(organizationId, service => service.RequestAsync(requester, [old], "到期", default))).Succeeded);
        disposition = await PendingAsync(organizationId);
        Assert.Equal([Key(old), Key(recent)], await ReferencedAsync(old, recent));
        Assert.True((await RunAsync(organizationId, service => service.DecideAsync(approver, [disposition], true, default))).Succeeded);
        Assert.Equal(OperationStatus.Conflict, (await RunAsync(organizationId, service => service.DecideAsync(approver, [disposition], false, default))).Status);

        Assert.Null(await OpenAsync(organizationId, old));
        Assert.NotNull(await OpenAsync(organizationId, recent));
        Assert.Equal([Key(recent)], await ReferencedAsync(old, recent));
        await using var db = Db(organizationId);
        var rows = await EvidenceIndex.ReadAsync(db, EvidenceTargetTypes.Activity, [fixture.ActivityId], default);
        Assert.Equal("Disposed", rows.Single(row => row.DocumentVersionId == old).StorageStatus);
        Assert.Equal("Stored", rows.Single(row => row.DocumentVersionId == recent).StorageStatus);
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Database.ExecuteSqlAsync($"UPDATE app.evidence_dispositions SET status = 'Requested' WHERE id = {disposition}"));
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Database.ExecuteSqlAsync($"DELETE FROM app.evidence_dispositions WHERE id = {disposition}"));
        Assert.Equal(["evidence.disposition.approved", "evidence.disposition.rejected", "evidence.disposition.requested", "evidence.disposition.requested", "evidence.retention-period.set"],
            (await db.AuditEvents.Where(item => item.Action.StartsWith("evidence.disposition") || item.Action.StartsWith("evidence.retention"))
                .Select(item => item.Action).ToArrayAsync()).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task RetentionPeriod_ChangedByAnotherManager_IsNotOverwrittenAndTheRejectionIsAudited()
    {
        var organizationId = (await SeedAsync("Draft", withActivity: false)).OrganizationId;
        Assert.True((await RunAsync(organizationId, service => service.SetPeriodAsync(Context(), 5, null, default))).Succeeded);

        Assert.Equal(OperationStatus.Conflict, (await RunAsync(organizationId, service => service.SetPeriodAsync(Context(), 3, null, default))).Status);

        // Both requests saw five years; PostgreSQL lets exactly one of them win.
        var results = await Task.WhenAll(new[] { 7, 9 }.Select(years =>
            RunAsync(organizationId, service => service.SetPeriodAsync(Context(), years, 5, default))));
        Assert.Equal([OperationStatus.Succeeded, OperationStatus.Conflict], results.Select(result => result.Status).Order());
        await using var db = Db(organizationId);
        Assert.Equal(results[0].Succeeded ? 7 : 9, (await db.Organizations.SingleAsync()).EvidenceRetentionYears);
        Assert.Equal(2, await db.AuditEvents.CountAsync(item => item.Action == "concurrency.rejected" && item.ResourceId == organizationId));
    }

    [Theory]
    [InlineData("Draft")]
    [InlineData("Approved")]
    [InlineData("Published")]
    public async Task EvidenceOfACurrentInventory_AndOfAWithdrawnFactorItUses_IsKept(string status)
    {
        var fixture = await SeedAsync(status, withActivity: true);
        await AddVersionAsync(fixture, yearsAgo: 9, EvidenceTargetTypes.Activity, fixture.ActivityId);
        var factorEvidence = await AddVersionAsync(fixture, yearsAgo: 9, EvidenceTargetTypes.Factor, fixture.FactorId);
        await using (var db = Db(fixture.OrganizationId))
        {
            await db.EmissionFactorVersions.Where(item => item.Id == fixture.FactorId)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.PublicationStatus, "Withdrawn"));
        }
        Assert.True((await RunAsync(fixture.OrganizationId, service => service.SetPeriodAsync(Context(), 1, null, default))).Succeeded);
        Assert.Empty(await EligibleAsync(fixture.OrganizationId));

        await SetStatusAsync(fixture, "Revoked");
        Assert.Contains(factorEvidence, await EligibleAsync(fixture.OrganizationId));
    }

    private static string Key(Guid versionId) => $"organizations/{Guid.Empty:N}/evidence/{versionId:N}";

    private static async Task<Guid> AddVersionAsync(Fixture fixture, int yearsAgo, string targetType, Guid targetId, int? lockedYearsAgo = null)
    {
        await using var db = Db(fixture.OrganizationId);
        var (documentId, versionId, at) = (Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow.AddYears(-yearsAgo));
        db.EvidenceDocuments.Add(new EvidenceDocumentRecord { Id = documentId, OrganizationId = fixture.OrganizationId, Title = "old", Category = "Invoice", CreatedAt = at });
        db.EvidenceDocumentVersions.Add(new EvidenceDocumentVersionRecord
        {
            Id = versionId,
            OrganizationId = fixture.OrganizationId,
            DocumentId = documentId,
            VersionNumber = 1,
            ObjectKey = Key(versionId),
            OriginalFileName = "old.pdf",
            ContentType = "application/pdf",
            SizeBytes = 1,
            Sha256 = new string('b', 64),
            ScanStatus = "Clean",
            UploadedAt = at,
            RetentionLockedAt = lockedYearsAgo is { } years ? DateTimeOffset.UtcNow.AddYears(-years) : null
        });
        db.EvidenceLinks.Add(new EvidenceLinkRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = fixture.OrganizationId,
            DocumentVersionId = versionId,
            TargetType = targetType,
            TargetId = targetId,
            CreatedAt = at
        });
        await db.SaveChangesAsync();
        return versionId;
    }

    private static async Task SetStatusAsync(Fixture fixture, string status)
    {
        await using var db = Db(fixture.OrganizationId);
        await db.InventoryProjectVersions.ExecuteUpdateAsync(set => set.SetProperty(item => item.WorkflowStatus, status));
    }

    private static EvidenceRetentionService Service(CarbonFootprintDbContext db, Guid organizationId, bool allowed = true) =>
        new(db, new Authorizer(allowed), new Scope(organizationId), TimeProvider.System);

    private static async Task<OperationResult> RunAsync(
        Guid organizationId, Func<IEvidenceRetention, Task<OperationResult>> action, bool allowed = true, bool seedOrganization = false)
    {
        await using var db = Db(organizationId);
        if (seedOrganization)
        {
            db.Organizations.Add(new OrganizationRecord { Id = organizationId, Name = "Other", EvidenceRetentionYears = 1 });
            await db.SaveChangesAsync();
        }
        return await action(Service(db, organizationId, allowed));
    }

    private static async Task<Guid[]> EligibleAsync(Guid organizationId)
    {
        await using var db = Db(organizationId);
        return await (await Service(db, organizationId).EligibleAsync(default)).Select(item => item.Id).ToArrayAsync();
    }

    private static async Task<Guid> PendingAsync(Guid organizationId)
    {
        await using var db = Db(organizationId);
        return await db.EvidenceDispositions.Where(item => item.Status == EvidenceDispositionStatus.Requested).Select(item => item.Id).SingleAsync();
    }

    private static async Task<string[]> ReferencedAsync(params Guid[] versionIds)
    {
        await using var db = Db(Guid.NewGuid());
        var keys = await OrphanEvidenceCleanup.ReferencedKeys(db, [.. versionIds.Select(Key)]).ToArrayAsync();
        return [.. versionIds.Select(Key).Where(keys.Contains)];
    }

    private static async Task<string?> LinkMessageAsync(Fixture fixture, Guid versionId)
    {
        await SetStatusAsync(fixture, "Draft");
        await using var db = Db(fixture.OrganizationId);
        var result = await Documents(db, fixture.OrganizationId).LinkAsync(Context(), EvidenceTargetTypes.Activity, fixture.ActivityId, versionId, default);
        await SetStatusAsync(fixture, "Superseded");
        return result.Message;
    }

    private static async Task<EvidenceDownload?> OpenAsync(Guid organizationId, Guid versionId)
    {
        await using var db = Db(organizationId);
        return await Documents(db, organizationId).OpenAsync(Context(), versionId, default);
    }

    private static EvidenceDocumentService Documents(CarbonFootprintDbContext db, Guid organizationId) =>
        new(db, new Authorizer(true), new Scope(organizationId), new ReadableStore());

    private sealed class ReadableStore : IEvidenceStore
    {
        public Task<StoredEvidence> StoreAsync(Guid organizationId, Stream content, string originalFileName, string contentType,
            Func<string, Task<string?>>? findExistingObjectKey, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Stream> OpenReadAsync(string objectKey, CancellationToken cancellationToken) => Task.FromResult<Stream>(new MemoryStream([1]));
    }
}
