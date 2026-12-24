using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Allocation;
using CarbonFootprint.Domain.Modules.Evidence;
using CarbonFootprint.Domain.Modules.Factors;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Domain.Modules.Standards;
using CarbonFootprint.Infrastructure.Evidence;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Infrastructure.Governance;

public sealed class EvidenceDocumentService(
    CarbonFootprintDbContext db, IOperationAuthorizer authorizer, IOrganizationScope scope, IEvidenceStore store) : IEvidenceDocuments
{
    private const string VersionResource = "EvidenceDocumentVersion";
    private const string LinkResource = "EvidenceLink";
    private Guid OrganizationId => scope.OrganizationId ?? throw new InvalidOperationException("缺少目前組織範圍。");

    public async Task<OperationResult> UploadAsync(
        OperationContext context, string targetType, Guid targetId, EvidenceUpload upload, CancellationToken cancellationToken)
    {
        var (failure, target) = await ResolveTargetAsync(context, targetType, targetId, cancellationToken);
        if (failure is not null) return failure;
        if (ValidateUpload(upload, requireCategory: true) is { } invalid) return invalid;

        var stored = await StoreAsync(context, upload, targetType, targetId, cancellationToken);
        if (stored.Failure is not null) return stored.Failure;
        var now = DateTimeOffset.UtcNow;
        var document = new EvidenceDocumentRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = OrganizationId,
            Title = stored.File!.OriginalFileName,
            Category = upload.Category!,
            CoverageStart = upload.CoverageStart,
            CoverageEnd = upload.CoverageEnd,
            CreatedBy = context.ActorId,
            CreatedAt = now
        };
        db.EvidenceDocuments.Add(document);
        var version = AddVersion(context, document.Id, 1, stored.File, now);
        AddLink(context, version.Id, targetType, targetId, now);
        await ApplyTargetDigestAsync(target!, [version.Sha256], [], cancellationToken);
        OperationAudit.AppendTracked(db, context, OrganizationId, "evidence.uploaded", VersionResource, version.Id);
        await db.SaveChangesAsync(cancellationToken);
        return OperationResult.Success("佐證檔案已通過惡意程式掃描、寫入物件儲存並綁定。", target!.RedirectId);
    }

    public async Task<OperationResult> LinkAsync(
        OperationContext context, string targetType, Guid targetId, Guid documentVersionId, CancellationToken cancellationToken)
    {
        var (failure, target) = await ResolveTargetAsync(context, targetType, targetId, cancellationToken);
        if (failure is not null) return failure;
        var version = await db.EvidenceDocumentVersions.SingleOrDefaultAsync(item => item.Id == documentVersionId, cancellationToken);
        if (version is null) return OperationResult.NotFound;
        if (version.ScanStatus != MalwareScanStatus.Clean.ToString())
            return OperationResult.Invalid("evidence", "只有通過惡意程式掃描的佐證版本可以連結。");
        if (await db.EvidenceDispositions.AnyAsync(item => item.DocumentVersionId == version.Id && item.Status != EvidenceDispositionStatus.Rejected, cancellationToken))
            return OperationResult.Invalid("evidence", "此佐證版本已申請或完成到期處置，不可再連結。");
        if (await ActiveLinks(targetType, targetId).AnyAsync(item => item.DocumentVersionId == version.Id, cancellationToken))
            return OperationResult.Invalid("evidence", "此佐證版本已連結到這筆資料。");

        var link = AddLink(context, version.Id, targetType, targetId, DateTimeOffset.UtcNow);
        await ApplyTargetDigestAsync(target!, [version.Sha256], [], cancellationToken);
        OperationAudit.AppendTracked(db, context, OrganizationId, "evidence.linked", LinkResource, link.Id);
        await db.SaveChangesAsync(cancellationToken);
        return OperationResult.Success("既有佐證已連結；檔案內容未重複儲存。", target!.RedirectId);
    }

    public async Task<OperationResult> ReplaceAsync(
        OperationContext context, Guid linkId, EvidenceUpload upload, CancellationToken cancellationToken)
    {
        var link = await db.EvidenceLinks.SingleOrDefaultAsync(item => item.Id == linkId && item.RemovedAt == null, cancellationToken);
        if (link is null) return OperationResult.NotFound;
        var (failure, target) = await ResolveTargetAsync(context, link.TargetType, link.TargetId, cancellationToken);
        if (failure is not null) return failure;
        if (ValidateUpload(upload, requireCategory: false) is { } invalid) return invalid;
        var previous = await db.EvidenceDocumentVersions.SingleAsync(item => item.Id == link.DocumentVersionId, cancellationToken);

        var stored = await StoreAsync(context, upload, link.TargetType, link.TargetId, cancellationToken);
        if (stored.Failure is not null) return stored.Failure;
        if (string.Equals(stored.File!.Sha256, previous.Sha256, StringComparison.Ordinal))
            return OperationResult.Invalid("evidence", "新檔案內容與目前版本相同，未建立新版本。");
        var now = DateTimeOffset.UtcNow;
        var nextNumber = await db.EvidenceDocumentVersions.Where(item => item.DocumentId == previous.DocumentId)
            .MaxAsync(item => item.VersionNumber, cancellationToken) + 1;
        var version = AddVersion(context, previous.DocumentId, nextNumber, stored.File, now);
        link.RemovedAt = now;
        link.RemovedBy = context.ActorId;
        AddLink(context, version.Id, link.TargetType, link.TargetId, now);
        await ApplyTargetDigestAsync(target!, [version.Sha256], [link.Id], cancellationToken);
        OperationAudit.AppendTracked(db, context, OrganizationId, "evidence.version.created", VersionResource, version.Id,
            metadata: new Dictionary<string, object?> { ["supersedesVersionId"] = previous.Id });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // The unique (document, version number) index rejects a concurrent replacement of the same document.
            db.ChangeTracker.Clear();
            return OperationResult.Conflict;
        }
        return OperationResult.Success($"已建立佐證第 {nextNumber} 版；舊版本與其雜湊保留不變。", target!.RedirectId);
    }

    public async Task<OperationResult> UnlinkAsync(OperationContext context, Guid linkId, CancellationToken cancellationToken)
    {
        var link = await db.EvidenceLinks.SingleOrDefaultAsync(item => item.Id == linkId && item.RemovedAt == null, cancellationToken);
        if (link is null) return OperationResult.NotFound;
        var (failure, target) = await ResolveTargetAsync(context, link.TargetType, link.TargetId, cancellationToken);
        if (failure is not null) return failure;

        link.RemovedAt = DateTimeOffset.UtcNow;
        link.RemovedBy = context.ActorId;
        await ApplyTargetDigestAsync(target!, [], [link.Id], cancellationToken);
        OperationAudit.AppendTracked(db, context, OrganizationId, "evidence.unlinked", LinkResource, link.Id);
        await db.SaveChangesAsync(cancellationToken);
        return OperationResult.Success("佐證連結已移除；文件版本與存取紀錄仍保留。", target!.RedirectId);
    }

    public async Task<EvidenceDownload?> OpenAsync(OperationContext context, Guid documentVersionId, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.ViewInventory, requireMfa: true)) return null;
        var version = await db.EvidenceDocumentVersions.AsNoTracking().SingleOrDefaultAsync(item => item.Id == documentVersionId, cancellationToken);
        if (version is null
            || await db.EvidenceDispositions.AnyAsync(item => item.DocumentVersionId == version.Id && item.Status == EvidenceDispositionStatus.Approved, cancellationToken))
            return null;

        // The access record is committed before any byte is served, so a download can never go unrecorded.
        new AuditWriter(db).Append("evidence.downloaded", VersionResource, version.Id, OrganizationId, context.ActorId, null, null,
            "Evidence file downloaded", context.CorrelationId, context.SessionReference, "export",
            new Dictionary<string, object?> { ["evidenceFileSha256"] = version.Sha256, ["versionNumber"] = version.VersionNumber });
        await db.SaveChangesAsync(cancellationToken);
        return new EvidenceDownload(await store.OpenReadAsync(version.ObjectKey, cancellationToken), version.OriginalFileName, version.ContentType);
    }

    /// <summary>Marks every version linked to the given records as retained; called when their owner is submitted or published.</summary>
    public static async Task LockRetentionAsync(
        CarbonFootprintDbContext db, string targetType, IReadOnlyCollection<Guid> targetIds, CancellationToken cancellationToken)
    {
        var versionIds = db.EvidenceLinks.Where(item => item.TargetType == targetType && targetIds.Contains(item.TargetId) && item.RemovedAt == null)
            .Select(item => item.DocumentVersionId);
        var now = DateTimeOffset.UtcNow;
        foreach (var version in await db.EvidenceDocumentVersions
                     .Where(item => versionIds.Contains(item.Id) && item.RetentionLockedAt == null).ToArrayAsync(cancellationToken))
        {
            version.RetentionLockedAt = now;
        }
    }

    private sealed record Target(ActivityDataRecord? Activity, EmissionFactorVersionRecord? Factor, Guid? RedirectId);

    private IQueryable<EvidenceLinkRecord> ActiveLinks(string targetType, Guid targetId) =>
        db.EvidenceLinks.Where(item => item.TargetType == targetType && item.TargetId == targetId && item.RemovedAt == null);

    private async Task<(OperationResult? Failure, Target? Target)> ResolveTargetAsync(
        OperationContext context, string targetType, Guid targetId, CancellationToken cancellationToken)
    {
        switch (targetType)
        {
            case EvidenceTargetTypes.Activity:
                if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.EditInventory, requireMfa: false)) return (OperationResult.Forbidden, null);
                var activity = await db.ActivityData.SingleOrDefaultAsync(item => item.Id == targetId && item.RetiredAt == null, cancellationToken);
                if (activity is null) return (OperationResult.NotFound, null);
                var project = await db.InventoryProjectVersions.AsNoTracking()
                    .SingleAsync(item => item.Id == activity.InventoryProjectVersionId, cancellationToken);
                return InventoryWorkflow.AllowsEditing(Enum.Parse<InventoryWorkflowStatus>(project.WorkflowStatus))
                    ? (null, new Target(activity, null, project.Id))
                    : (OperationResult.Invalid("evidence", "盤查已送審或核准，不可再變更佐證檔案。"), null);
            case EvidenceTargetTypes.Factor:
                if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.ManageFactors, requireMfa: false)) return (OperationResult.Forbidden, null);
                var factor = await db.EmissionFactorVersions.SingleOrDefaultAsync(item => item.Id == targetId, cancellationToken);
                if (factor is null) return (OperationResult.NotFound, null);
                return factor.PublicationStatus == FactorPublicationStatus.Draft.ToString()
                    ? (null, new Target(null, factor, null))
                    : (OperationResult.Invalid("evidence", "係數版本已發布或撤回，不可再變更來源文件。"), null);
            case EvidenceTargetTypes.ReviewFinding:
                // Editors attach supporting documents to their response; reviewers and verifiers to the finding itself.
                if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.EditInventory, requireMfa: false)
                    && !await authorizer.IsAllowedAsync(context, OrganizationPermission.ReviewInventory, requireMfa: false)
                    && !await authorizer.IsAllowedAsync(context, OrganizationPermission.VerifyInventory, requireMfa: false))
                    return (OperationResult.Forbidden, null);
                var finding = await db.InventoryReviewFindings.AsNoTracking().SingleOrDefaultAsync(item => item.Id == targetId, cancellationToken);
                if (finding is null) return (OperationResult.NotFound, null);
                return ReviewFindingCodes.IsOpen(finding.Status)
                    ? (null, new Target(null, null, finding.InventoryProjectVersionId))
                    : (OperationResult.Invalid("evidence", "發現已結案，不可再變更其佐證。"), null);
            case EvidenceTargetTypes.Verification:
                if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.VerifyInventory, requireMfa: true)) return (OperationResult.Forbidden, null);
                var verification = await db.InventoryVerifications.AsNoTracking().SingleOrDefaultAsync(item => item.Id == targetId, cancellationToken);
                if (verification is null) return (OperationResult.NotFound, null);
                return verification.ConcludedAt is null && verification.VerifierUserId == context.ActorId
                    ? (null, new Target(null, null, verification.InventoryProjectVersionId))
                    : (OperationResult.Invalid("evidence", "只有被指派的查驗人員可在作成結論前變更查驗文件。"), null);
            case EvidenceTargetTypes.VerificationSample:
                if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.VerifyInventory, requireMfa: true)) return (OperationResult.Forbidden, null);
                var sampled = await (from sample in db.InventoryVerificationSamples.AsNoTracking()
                                     join owner in db.InventoryVerifications.AsNoTracking() on sample.VerificationId equals owner.Id
                                     where sample.Id == targetId && sample.RemovedAt == null
                                     select owner).SingleOrDefaultAsync(cancellationToken);
                if (sampled is null) return (OperationResult.NotFound, null);
                return sampled.ConcludedAt is null && sampled.VerifierUserId == context.ActorId
                    ? (null, new Target(null, null, sampled.InventoryProjectVersionId))
                    : (OperationResult.Invalid("evidence", "只有被指派的查驗人員可在作成結論前變更抽樣佐證。"), null);
            case EvidenceTargetTypes.PcrVersion:
                if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.ManageFactors, requireMfa: false)) return (OperationResult.Forbidden, null);
                var pcrStatus = await db.PcrVersions.Where(item => item.Id == targetId).Select(item => item.PublicationStatus).SingleOrDefaultAsync(cancellationToken);
                if (pcrStatus is null) return (OperationResult.NotFound, null);
                return pcrStatus == PcrPublicationStatus.Draft.ToString()
                    ? (null, new Target(null, null, null))
                    : (OperationResult.Invalid("evidence", "PCR 版本已發布或撤回，不可再變更佐證文件。"), null);
            case EvidenceTargetTypes.AllocationPool:
                if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.EditInventory, requireMfa: false)) return (OperationResult.Forbidden, null);
                var poolStatus = await db.AllocationPools.Where(item => item.Id == targetId).Select(item => item.Status).SingleOrDefaultAsync(cancellationToken);
                if (poolStatus is null) return (OperationResult.NotFound, null);
                return poolStatus == AllocationPoolStatus.Draft.ToString()
                    ? (null, new Target(null, null, null))
                    : (OperationResult.Invalid("evidence", "分配池已核准或被取代，不可再變更佐證文件。"), null);
            case EvidenceTargetTypes.CalculationRun:
                if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.EditInventory, requireMfa: false)) return (OperationResult.Forbidden, null);
                var calculated = await (from run in db.CalculationRuns.AsNoTracking()
                                        join owner in db.InventoryProjectVersions.AsNoTracking() on run.ProjectVersionId equals owner.Id
                                        where run.Id == targetId
                                        select owner).SingleOrDefaultAsync(cancellationToken);
                if (calculated is null) return (OperationResult.NotFound, null);
                return InventoryWorkflow.AllowsEditing(Enum.Parse<InventoryWorkflowStatus>(calculated.WorkflowStatus))
                    ? (null, new Target(null, null, calculated.Id))
                    : (OperationResult.Invalid("evidence", "盤查已送審或核准，不可再變更計算版本的佐證文件。"), null);
            default:
                return (OperationResult.BadRequest, null);
        }
    }

    private static OperationResult? ValidateUpload(EvidenceUpload upload, bool requireCategory)
    {
        if (upload.Content is null || upload.Length <= 0) return OperationResult.Invalid("evidence", "請選擇非空白佐證檔案。");
        if (requireCategory && !EvidenceCategories.IsKnown(upload.Category)) return OperationResult.Invalid("evidence", "請選擇佐證類別。");
        return upload.CoverageStart > upload.CoverageEnd ? OperationResult.Invalid("evidence", "佐證涵蓋期間的起日不可晚於迄日。") : null;
    }

    private async Task<(OperationResult? Failure, StoredEvidence? File)> StoreAsync(
        OperationContext context, EvidenceUpload upload, string targetType, Guid targetId, CancellationToken cancellationToken)
    {
        try
        {
            // Identical clean bytes already stored for this organization are reused, never written twice.
            return (null, await store.StoreAsync(OrganizationId, upload.Content!, upload.FileName, upload.ContentType,
                async sha256 => await db.EvidenceDocumentVersions.AsNoTracking()
                    .Where(item => item.Sha256 == sha256 && item.ScanStatus == MalwareScanStatus.Clean.ToString()
                        && !db.EvidenceDispositions.Any(disposition => disposition.DocumentVersionId == item.Id && disposition.Status != EvidenceDispositionStatus.Rejected))
                    .OrderBy(item => item.UploadedAt).Select(item => item.ObjectKey).FirstOrDefaultAsync(cancellationToken),
                cancellationToken));
        }
        catch (EvidenceUploadException exception)
        {
            // Nothing was stored; the rejected attempt (failed scan, size, timeout) is still recorded.
            db.ChangeTracker.Clear();
            new AuditWriter(db).Append("evidence.upload.rejected", targetType switch
            {
                EvidenceTargetTypes.Activity => "ActivityDataVersion",
                EvidenceTargetTypes.Factor => "EmissionFactorVersion",
                EvidenceTargetTypes.ReviewFinding => "InventoryReviewFinding",
                EvidenceTargetTypes.Verification => "InventoryVerification",
                EvidenceTargetTypes.VerificationSample => "InventoryVerificationSample",
                _ => targetType
            },
                targetId, OrganizationId, context.ActorId, null, null, "Evidence upload rejected; no file stored",
                context.CorrelationId, context.SessionReference, "attempt",
                new Dictionary<string, object?> { ["rejection"] = exception.Message });
            await db.SaveChangesAsync(cancellationToken);
            return (OperationResult.Invalid("evidence", $"佐證檔案未保存：{exception.Message}"), null);
        }
    }

    private EvidenceDocumentVersionRecord AddVersion(OperationContext context, Guid documentId, int number, StoredEvidence file, DateTimeOffset now)
    {
        var version = new EvidenceDocumentVersionRecord
        {
            Id = file.Id,
            OrganizationId = OrganizationId,
            DocumentId = documentId,
            VersionNumber = number,
            ObjectKey = file.ObjectKey,
            OriginalFileName = file.OriginalFileName,
            ContentType = file.ContentType,
            SizeBytes = file.SizeBytes,
            Sha256 = file.Sha256,
            ScanStatus = file.ScanStatus.ToString(),
            ScanEngine = file.ScanEngine,
            ScanEngineVersion = file.ScanEngineVersion,
            UploadedBy = context.ActorId,
            UploadedAt = now
        };
        db.EvidenceDocumentVersions.Add(version);
        return version;
    }

    private EvidenceLinkRecord AddLink(OperationContext context, Guid versionId, string targetType, Guid targetId, DateTimeOffset now)
    {
        var link = new EvidenceLinkRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = OrganizationId,
            DocumentVersionId = versionId,
            TargetType = targetType,
            TargetId = targetId,
            CreatedBy = context.ActorId,
            CreatedAt = now
        };
        db.EvidenceLinks.Add(link);
        return link;
    }

    /// <summary>Recomputes the target's stored evidence hash from its saved links plus this operation's unsaved changes.</summary>
    private async Task ApplyTargetDigestAsync(
        Target target, IReadOnlyList<string> addedHashes, IReadOnlyList<Guid> removedLinkIds, CancellationToken cancellationToken)
    {
        if (target.Activity is null && target.Factor is null) return;
        var (type, id) = target.Activity is { } activity ? (EvidenceTargetTypes.Activity, activity.Id) : (EvidenceTargetTypes.Factor, target.Factor!.Id);
        var saved = await (from link in ActiveLinks(type, id).AsNoTracking()
                           join version in db.EvidenceDocumentVersions.AsNoTracking() on link.DocumentVersionId equals version.Id
                           where !removedLinkIds.Contains(link.Id)
                           select version.Sha256).ToArrayAsync(cancellationToken);
        var digest = EvidenceSetDigest.Compute(saved.Concat(addedHashes));
        if (target.Activity is not null) target.Activity.EvidenceSha256 = digest;
        else target.Factor!.OriginalDocumentSha256 = digest ?? string.Empty;
    }
}
