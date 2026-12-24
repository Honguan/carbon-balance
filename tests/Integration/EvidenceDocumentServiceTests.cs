using System.Security.Cryptography;
using System.Text;
using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Evidence;
using CarbonFootprint.Domain.Modules.Standards;
using CarbonFootprint.Infrastructure.Evidence;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CarbonFootprint.Integration.Tests.ActivityDataServiceTests;

namespace CarbonFootprint.Integration.Tests;

/// <summary>Issue #28: multi-document evidence chains with immutable versions, deduplicated storage and retention.</summary>
public sealed class EvidenceDocumentServiceTests
{
    [Fact]
    public async Task OneActivity_TakesSeveralDocuments_AndRecordsHashScanAndSetDigest()
    {
        var fixture = await SeedAsync("Draft", withActivity: true);
        var store = new FakeStore();
        await using (var db = Db(fixture.OrganizationId))
        {
            var service = Service(db, fixture, store);
            Assert.True((await service.UploadAsync(Context(), EvidenceTargetTypes.Activity, fixture.ActivityId, Upload("invoice", "Invoice"), default)).Succeeded);
            Assert.True((await service.UploadAsync(Context(), EvidenceTargetTypes.Activity, fixture.ActivityId,
                Upload("meter", "MeterRecord") with { CoverageStart = new DateOnly(2026, 1, 1), CoverageEnd = new DateOnly(2026, 6, 30) }, default)).Succeeded);
            Assert.Equal("請選擇佐證類別。",
                (await service.UploadAsync(Context(), EvidenceTargetTypes.Activity, fixture.ActivityId, Upload("x", "NotACategory"), default)).Message);
        }

        await using var verify = Db(fixture.OrganizationId);
        var rows = await EvidenceIndex.ReadAsync(verify, EvidenceTargetTypes.Activity, [fixture.ActivityId], default);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row =>
        {
            Assert.Equal("Clean", row.ScanStatus);
            Assert.Equal("ClamAV", row.ScanEngine);
            Assert.Equal("fake 1.0", row.ScanEngineVersion);
            Assert.Equal(1, row.VersionNumber);
        });
        Assert.Equal(new[] { Sha("invoice"), Sha("meter") }.Order(), rows.Select(row => row.Sha256).Order());
        Assert.Equal(new DateOnly(2026, 6, 30), rows.Single(row => row.Category == "MeterRecord").CoverageEnd);
        var activity = await verify.ActivityData.AsNoTracking().SingleAsync(item => item.Id == fixture.ActivityId);
        Assert.Equal(EvidenceSetDigest.Compute([Sha("invoice"), Sha("meter")]), activity.EvidenceSha256);
        Assert.Equal(2, await verify.AuditEvents.AsNoTracking().CountAsync(item => item.Action == "evidence.uploaded"));
    }

    [Fact]
    public async Task IdenticalBytes_AreStoredOnce_AndAVersionLinksToOtherRecordsWithoutCopying()
    {
        var fixture = await SeedAsync("Draft", withActivity: true);
        var factorId = await AddDraftFactorAsync(fixture);
        var store = new FakeStore();
        await using (var db = Db(fixture.OrganizationId))
        {
            var service = Service(db, fixture, store);
            Assert.True((await service.UploadAsync(Context(), EvidenceTargetTypes.Activity, fixture.ActivityId, Upload("shared", "SupplierDeclaration"), default)).Succeeded);
            // The same bytes uploaded for another record become a separate logical document on the same stored object.
            Assert.True((await service.UploadAsync(Context(), EvidenceTargetTypes.Factor, factorId, Upload("shared", "FactorSource"), default)).Succeeded);
        }
        Assert.Equal(1, store.Puts);

        await using (var db = Db(fixture.OrganizationId))
        {
            var versions = await db.EvidenceDocumentVersions.AsNoTracking().ToArrayAsync();
            Assert.Equal(2, versions.Length);
            Assert.Single(versions.Select(item => item.ObjectKey).Distinct());
            Assert.Equal(2, versions.Select(item => item.DocumentId).Distinct().Count());

            var other = await AddDraftFactorAsync(fixture);
            var service = Service(db, fixture, store);
            var linked = await service.LinkAsync(Context(), EvidenceTargetTypes.Factor, other, versions[0].Id, default);
            Assert.True(linked.Succeeded);
            Assert.Equal("此佐證版本已連結到這筆資料。",
                (await service.LinkAsync(Context(), EvidenceTargetTypes.Factor, other, versions[0].Id, default)).Message);
            Assert.Equal(1, store.Puts);
            Assert.Equal(Sha("shared"), (await db.EmissionFactorVersions.AsNoTracking().SingleAsync(item => item.Id == other)).OriginalDocumentSha256);
            Assert.Equal(1, await db.AuditEvents.AsNoTracking().CountAsync(item => item.Action == "evidence.linked"));
        }
    }

    [Fact]
    public async Task Replacement_CreatesANewVersion_AndHistoricalReferencesKeepTheOldBytes()
    {
        var fixture = await SeedAsync("Draft", withActivity: true);
        var store = new FakeStore();
        Guid firstVersionId;
        DateTimeOffset beforeReplacement;
        await using (var db = Db(fixture.OrganizationId))
        {
            var service = Service(db, fixture, store);
            await service.UploadAsync(Context(), EvidenceTargetTypes.Activity, fixture.ActivityId, Upload("v1", "Invoice"), default);
            var link = await db.EvidenceLinks.AsNoTracking().SingleAsync();
            firstVersionId = link.DocumentVersionId;
            beforeReplacement = DateTimeOffset.UtcNow;
            await Task.Delay(20);

            Assert.Equal("新檔案內容與目前版本相同，未建立新版本。", (await service.ReplaceAsync(Context(), link.Id, Upload("v1", null), default)).Message);
            Assert.True((await service.ReplaceAsync(Context(), link.Id, Upload("v2", null), default)).Succeeded);
            Assert.Equal(OperationStatus.NotFound, (await service.ReplaceAsync(Context(), link.Id, Upload("v3", null), default)).Status);
        }

        await using var verify = Db(fixture.OrganizationId);
        var versions = await verify.EvidenceDocumentVersions.AsNoTracking().OrderBy(item => item.VersionNumber).ToArrayAsync();
        Assert.Equal([1, 2], versions.Select(item => item.VersionNumber));
        Assert.Single(versions.Select(item => item.DocumentId).Distinct());
        Assert.Equal(Sha("v1"), versions[0].Sha256);
        Assert.Equal("v1", Encoding.UTF8.GetString(store.Objects[versions[0].ObjectKey]));
        Assert.Equal(Sha("v2"), (await verify.ActivityData.AsNoTracking().SingleAsync(item => item.Id == fixture.ActivityId)).EvidenceSha256);
        // A calculation taken before the replacement still resolves to the first version and its hash.
        var historical = await EvidenceIndex.ReadAsync(verify, EvidenceTargetTypes.Activity, [fixture.ActivityId], default, beforeReplacement,
            new Dictionary<Guid, string> { [fixture.ActivityId] = Sha("v1") });
        var row = Assert.Single(historical);
        Assert.Equal(firstVersionId, row.DocumentVersionId);
        Assert.True(row.MatchesReference);
        Assert.Equal(2, Assert.Single(await EvidenceIndex.ReadAsync(verify, EvidenceTargetTypes.Activity, [fixture.ActivityId], default)).VersionNumber);
    }

    [Fact]
    public async Task ManualFactor_NeedsAnUploadedSourceDocumentWithVerifiedHash_BeforeReviewAndPublication()
    {
        var fixture = await SeedAsync("Draft");
        var factorId = await AddDraftFactorAsync(fixture);
        var store = new FakeStore();
        await using var db = Db(fixture.OrganizationId);
        var factors = new FactorGovernanceService(db, new Authorizer(true), new Scope(fixture.OrganizationId));
        async Task<uint> RowVersion() => (await db.EmissionFactorVersions.AsNoTracking().SingleAsync(item => item.Id == factorId)).RowVersion;

        var blocked = await factors.ReviewAsync(Context(), factorId, await RowVersion(), default);
        Assert.Equal(OperationStatus.Invalid, blocked.Status);
        Assert.Contains("請先上傳來源文件", blocked.Message);

        Assert.True((await Service(db, fixture, store).UploadAsync(Context(), EvidenceTargetTypes.Factor, factorId, Upload("factor-source", "FactorSource"), default)).Succeeded);
        Assert.True((await factors.ReviewAsync(Context(), factorId, await RowVersion(), default)).Succeeded);

        // A recorded hash that no longer matches the linked clean documents blocks publication.
        await db.Database.ExecuteSqlAsync($"UPDATE app.emission_factor_versions SET original_document_sha256 = {new string('f', 64)} WHERE id = {factorId}");
        db.ChangeTracker.Clear();
        Assert.Contains("雜湊與係數記錄不符", (await factors.PublishAsync(Context(), factorId, await RowVersion(), default)).Message);
        await db.Database.ExecuteSqlAsync($"UPDATE app.emission_factor_versions SET original_document_sha256 = {Sha("factor-source")} WHERE id = {factorId}");
        db.ChangeTracker.Clear();

        Assert.True((await factors.PublishAsync(Context(), factorId, await RowVersion(), default)).Succeeded);
        db.ChangeTracker.Clear();
        Assert.NotNull((await db.EvidenceDocumentVersions.AsNoTracking().SingleAsync()).RetentionLockedAt);
        // Published factors no longer accept source-document changes.
        Assert.Equal("係數版本已發布或撤回，不可再變更來源文件。",
            (await Service(db, fixture, store).UploadAsync(Context(), EvidenceTargetTypes.Factor, factorId, Upload("late", "FactorSource"), default)).Message);
    }

    [Fact]
    public async Task FailedScan_StoresNothing_AndRecordsTheRejectedAttempt()
    {
        var fixture = await SeedAsync("Draft", withActivity: true);
        var store = new FakeStore { Reject = true };
        await using var db = Db(fixture.OrganizationId);

        var result = await Service(db, fixture, store).UploadAsync(Context(), EvidenceTargetTypes.Activity, fixture.ActivityId, Upload("eicar", "Other"), default);

        Assert.Equal(OperationStatus.Invalid, result.Status);
        Assert.Contains("未通過惡意程式掃描", result.Message);
        Assert.Empty(store.Objects);
        Assert.False(await db.EvidenceDocumentVersions.AsNoTracking().AnyAsync());
        Assert.False(await db.EvidenceLinks.AsNoTracking().AnyAsync());
        Assert.Null((await db.ActivityData.AsNoTracking().SingleAsync(item => item.Id == fixture.ActivityId)).EvidenceSha256);
        var attempt = await db.AuditEvents.AsNoTracking().SingleAsync(item => item.Action == "evidence.upload.rejected");
        Assert.Equal(fixture.ActivityId, attempt.ResourceId);
    }

    [Fact]
    public async Task Permissions_AndLockedInventories_BlockChanges_AndDownloadsAreRecorded()
    {
        var fixture = await SeedAsync("Draft", withActivity: true);
        var store = new FakeStore();
        Guid versionId, linkId;
        await using (var db = Db(fixture.OrganizationId))
        {
            await Service(db, fixture, store).UploadAsync(Context(), EvidenceTargetTypes.Activity, fixture.ActivityId, Upload("bill", "UtilityBill"), default);
            var link = await db.EvidenceLinks.AsNoTracking().SingleAsync();
            (versionId, linkId) = (link.DocumentVersionId, link.Id);

            var denied = Service(db, fixture, store, allowed: false);
            Assert.Equal(OperationStatus.Forbidden, (await denied.UploadAsync(Context(), EvidenceTargetTypes.Activity, fixture.ActivityId, Upload("x", "Other"), default)).Status);
            Assert.Equal(OperationStatus.Forbidden, (await denied.LinkAsync(Context(), EvidenceTargetTypes.Activity, fixture.ActivityId, versionId, default)).Status);
            Assert.Equal(OperationStatus.Forbidden, (await denied.ReplaceAsync(Context(), linkId, Upload("y", null), default)).Status);
            Assert.Equal(OperationStatus.Forbidden, (await denied.UnlinkAsync(Context(), linkId, default)).Status);
            Assert.Null(await denied.OpenAsync(Context(), versionId, default));
            Assert.Equal(OperationStatus.BadRequest, (await Service(db, fixture, store).UploadAsync(Context(), "Product", fixture.ActivityId, Upload("x", "Other"), default)).Status);
        }

        await using (var db = Db(fixture.OrganizationId))
        {
            // Another organization's scope cannot see or download the version.
            await using var foreign = Db(Guid.NewGuid());
            Assert.Null(await new EvidenceDocumentService(foreign, new Authorizer(true), new Scope(Guid.NewGuid()), store).OpenAsync(Context(), versionId, default));

            var actor = Context();
            var download = await Service(db, fixture, store).OpenAsync(actor, versionId, default);
            Assert.NotNull(download);
            await using (download!.Content)
            {
                using var reader = new StreamReader(download.Content);
                Assert.Equal("bill", await reader.ReadToEndAsync());
            }
            var access = await db.AuditEvents.AsNoTracking().SingleAsync(item => item.Action == "evidence.downloaded");
            Assert.Equal(versionId, access.ResourceId);
            Assert.Equal(actor.ActorId, access.ActorId);
            Assert.Contains(Sha("bill"), access.MetadataJson);

            await db.Database.ExecuteSqlAsync($"UPDATE app.inventory_project_versions SET workflow_status = 'Submitted' WHERE id = {fixture.ProjectId}");
            var service = Service(db, fixture, store);
            const string locked = "盤查已送審或核准，不可再變更佐證檔案。";
            Assert.Equal(locked, (await service.UploadAsync(Context(), EvidenceTargetTypes.Activity, fixture.ActivityId, Upload("z", "Other"), default)).Message);
            Assert.Equal(locked, (await service.ReplaceAsync(Context(), linkId, Upload("z", null), default)).Message);
            Assert.Equal(locked, (await service.UnlinkAsync(Context(), linkId, default)).Message);
            Assert.NotNull(await db.EvidenceLinks.AsNoTracking().SingleOrDefaultAsync(item => item.Id == linkId && item.RemovedAt == null));
        }
    }

    [Fact]
    public async Task Database_RefusesToDeleteOrRewriteEvidence_AndRetentionLocksOnlyOnce()
    {
        var fixture = await SeedAsync("Draft", withActivity: true);
        var store = new FakeStore();
        await using var db = Db(fixture.OrganizationId);
        var service = Service(db, fixture, store);
        await service.UploadAsync(Context(), EvidenceTargetTypes.Activity, fixture.ActivityId, Upload("locked", "Invoice"), default);
        var link = await db.EvidenceLinks.AsNoTracking().SingleAsync();
        var versionId = link.DocumentVersionId;
        var documentId = (await db.EvidenceDocumentVersions.AsNoTracking().SingleAsync()).DocumentId;

        await EvidenceDocumentService.LockRetentionAsync(db, EvidenceTargetTypes.Activity, [fixture.ActivityId], default);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var lockedAt = (await db.EvidenceDocumentVersions.AsNoTracking().SingleAsync()).RetentionLockedAt;
        Assert.NotNull(lockedAt);

        async Task AssertRefused(FormattableString sql) =>
            Assert.Equal("55000", (await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync(sql))).SqlState);
        await AssertRefused($"DELETE FROM app.evidence_links WHERE id = {link.Id}");
        await AssertRefused($"DELETE FROM app.evidence_document_versions WHERE id = {versionId}");
        await AssertRefused($"DELETE FROM app.evidence_documents WHERE id = {documentId}");
        await AssertRefused($"UPDATE app.evidence_document_versions SET sha256 = {new string('0', 64)} WHERE id = {versionId}");
        await AssertRefused($"UPDATE app.evidence_document_versions SET object_key = 'elsewhere' WHERE id = {versionId}");
        await AssertRefused($"UPDATE app.evidence_document_versions SET retention_locked_at = NULL WHERE id = {versionId}");
        await AssertRefused($"UPDATE app.evidence_links SET target_id = {Guid.NewGuid()} WHERE id = {link.Id}");

        // Removing a link is allowed once, as a mark; the removed link can never be revived or changed.
        Assert.True((await service.UnlinkAsync(Context(), link.Id, default)).Succeeded);
        await AssertRefused($"UPDATE app.evidence_links SET removed_at = NULL WHERE id = {link.Id}");
        db.ChangeTracker.Clear();
        Assert.Equal(lockedAt, (await db.EvidenceDocumentVersions.AsNoTracking().SingleAsync()).RetentionLockedAt);
        Assert.Null((await db.ActivityData.AsNoTracking().SingleAsync(item => item.Id == fixture.ActivityId)).EvidenceSha256);
        Assert.Equal(1, await db.AuditEvents.AsNoTracking().CountAsync(item => item.Action == "evidence.unlinked"));
    }

    [Fact]
    public async Task PcrPoolAndSampleEvidence_IsEditableOnlyWhileTheRecordIs_AndLockedWithIt()
    {
        var fixture = await SeedAsync("UnderVerification", withActivity: true);
        var store = new FakeStore();
        var (verifier, poolId, sampleId) = (Context(), Guid.NewGuid(), Guid.NewGuid());
        await using var db = Db(fixture.OrganizationId);
        var pcr = PostgreSqlPersistenceTests.CreatePcrVersion(fixture.OrganizationId, PcrPublicationStatus.Draft);
        var verification = new InventoryVerificationRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = fixture.OrganizationId,
            InventoryProjectVersionId = fixture.ProjectId,
            VerificationOrganization = "Verifier Ltd",
            VerifierQualification = "Lead",
            EngagementReference = "ENG-1",
            Scope = "all",
            VerifierUserId = verifier.ActorId!.Value,
            RequestedAt = DateTimeOffset.UtcNow
        };
        db.AddRange(pcr, verification, new InventoryVerificationSampleRecord
        {
            Id = sampleId,
            OrganizationId = fixture.OrganizationId,
            VerificationId = verification.Id,
            TargetType = "Activity",
            TargetId = fixture.ActivityId,
            Reason = "reason",
            Procedure = "procedure",
            Result = "result",
            CreatedAt = DateTimeOffset.UtcNow
        }, new AllocationPoolRecord
        {
            Id = poolId,
            OrganizationId = fixture.OrganizationId,
            PoolKey = Guid.NewGuid(),
            VersionNumber = 1,
            Name = "Steam",
            Method = "Mass",
            BasisUnitCode = "kg",
            Status = "Draft",
            TotalBasis = 1m,
            CreatedAt = DateTimeOffset.UtcNow
        }, new AllocationPoolShareRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = fixture.OrganizationId,
            AllocationPoolId = poolId,
            ProductVersionId = await db.ProductVersions.Select(item => item.Id).SingleAsync(),
            BasisValue = 1m,
            Share = 1m
        });
        await db.SaveChangesAsync();

        var targets = new[]
        {
            (EvidenceTargetTypes.PcrVersion, pcr.Id), (EvidenceTargetTypes.AllocationPool, poolId), (EvidenceTargetTypes.VerificationSample, sampleId)
        };
        foreach (var (type, id) in targets)
        {
            Assert.Equal(OperationStatus.Forbidden, (await Service(db, fixture, store, allowed: false).UploadAsync(verifier, type, id, Upload(type, "Other"), default)).Status);
            Assert.Equal(OperationStatus.NotFound, (await Service(db, fixture, store).UploadAsync(verifier, type, Guid.NewGuid(), Upload(type, "Other"), default)).Status);
            Assert.True((await Service(db, fixture, store).UploadAsync(verifier, type, id, Upload(type, "Other"), default)).Succeeded);
            Assert.Equal(Sha(type), Assert.Single(await EvidenceIndex.ReadAsync(db, type, [id], default)).Sha256);
        }
        Assert.Equal(OperationStatus.Invalid,
            (await Service(db, fixture, store).UploadAsync(Context(), EvidenceTargetTypes.VerificationSample, sampleId, Upload("other", "Other"), default)).Status);

        Assert.True((await new AllocationPoolService(db, new Authorizer(true), new Scope(fixture.OrganizationId))
            .ApproveAsync(Context(), poolId, (await db.AllocationPools.AsNoTracking().SingleAsync()).RowVersion, default)).Succeeded);
        Assert.NotNull(Assert.Single(await EvidenceIndex.ReadAsync(db, EvidenceTargetTypes.AllocationPool, [poolId], default)).RetentionLockedAt);
        pcr.PublicationStatus = nameof(PcrPublicationStatus.Published);
        verification.ConcludedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        foreach (var (type, id) in targets)
            Assert.Equal(OperationStatus.Invalid, (await Service(db, fixture, store).UploadAsync(verifier, type, id, Upload("late", "Other"), default)).Status);
    }

    private static EvidenceDocumentService Service(CarbonFootprintDbContext db, Fixture fixture, FakeStore store, bool allowed = true) =>
        new(db, new Authorizer(allowed), new Scope(fixture.OrganizationId), store);

    private static EvidenceUpload Upload(string content, string? category)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        return new EvidenceUpload(new MemoryStream(bytes), bytes.Length, $"{content}.pdf", "application/pdf", category);
    }

    private static string Sha(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    /// <summary>A manually entered draft: no source hash until a source document is uploaded.</summary>
    private static async Task<Guid> AddDraftFactorAsync(Fixture fixture)
    {
        await using var db = Db(fixture.OrganizationId);
        var id = Guid.NewGuid();
        db.EmissionFactorVersions.Add(new EmissionFactorVersionRecord
        {
            Id = id,
            OrganizationId = fixture.OrganizationId,
            FactorId = Guid.NewGuid(),
            VersionNumber = 1,
            Name = "Manual draft",
            Value = 1m,
            NumeratorUnitCode = "kgCO2e",
            DenominatorUnitCode = "kg",
            Geography = "TW",
            ValidFrom = new DateOnly(2026, 1, 1),
            PublicationStatus = "Draft",
            SourceDatasetVersion = "v1",
            LicenseCode = "CC0",
            SourceType = "supplier",
            SourceName = "Supplier",
            SourceReference = "supplier-letter",
            DatasetName = "manual",
            OriginalDocumentName = "letter.pdf",
            OriginalDocumentSha256 = string.Empty,
            Applicability = "fixture",
            ReviewStatus = "Pending"
        });
        await db.SaveChangesAsync();
        return id;
    }

    private sealed class FakeStore : IEvidenceStore
    {
        public Dictionary<string, byte[]> Objects { get; } = [];
        public int Puts { get; private set; }
        public bool Reject { get; init; }

        public async Task<StoredEvidence> StoreAsync(Guid organizationId, Stream content, string originalFileName, string contentType,
            Func<string, Task<string?>>? findExistingObjectKey, CancellationToken cancellationToken)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            if (Reject) throw new EvidenceUploadException("Evidence 檔案未通過惡意程式掃描。");
            var bytes = buffer.ToArray();
            var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var id = Guid.NewGuid();
            var key = findExistingObjectKey is null ? null : await findExistingObjectKey(sha256);
            if (key is null)
            {
                key = $"organizations/{organizationId:N}/evidence/{id:N}";
                Objects[key] = bytes;
                Puts++;
            }
            return new StoredEvidence(id, key, Path.GetFileName(originalFileName), contentType, bytes.Length, sha256, MalwareScanStatus.Clean, "ClamAV", "fake 1.0");
        }

        public Task<Stream> OpenReadAsync(string objectKey, CancellationToken cancellationToken) =>
            Task.FromResult<Stream>(new MemoryStream(Objects[objectKey]));
    }
}
