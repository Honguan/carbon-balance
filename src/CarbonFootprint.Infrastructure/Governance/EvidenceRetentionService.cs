using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Evidence;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Infrastructure.Governance;

public sealed class EvidenceRetentionService(
    CarbonFootprintDbContext db, IOperationAuthorizer authorizer, IOrganizationScope scope, TimeProvider time) : IEvidenceRetention
{
    public const int MaxYears = 100;
    public const int MaxPerRequest = 200;
    private const string Resource = "EvidenceDisposition";
    private static readonly string[] ClosedInventoryStatuses = ["Superseded", "Expired", "Revoked", "Rejected"];
    private Guid OrganizationId => scope.OrganizationId ?? throw new InvalidOperationException("缺少目前組織範圍。");

    public async Task<OperationResult> SetPeriodAsync(OperationContext context, int? years, int? expectedYears, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.ManageOrganization, requireMfa: true)) return OperationResult.Forbidden;
        if (years is < 1 or > MaxYears) return Invalid($"保存期限必須是 1 至 {MaxYears} 年的整數；留空表示永久保存。");
        var organization = await db.Organizations.SingleAsync(item => item.Id == OrganizationId, cancellationToken);
        if (organization.EvidenceRetentionYears != expectedYears) return await StalePeriodAsync();
        organization.EvidenceRetentionYears = years;
        OperationAudit.AppendTracked(db, context, OrganizationId, "evidence.retention-period.set", "Organization", organization.Id);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return await StalePeriodAsync();
        }
        return OperationResult.Success(years is null ? "佐證改為永久保存。" : $"佐證保存期限已設為 {years} 年；到期不會自動刪除。");

        async Task<OperationResult> StalePeriodAsync()
        {
            await OperationAudit.RecordStaleRejectionAsync(db, context, OrganizationId, "SetRetentionPeriod", "Organization", OrganizationId, cancellationToken);
            return OperationResult.Conflict;
        }
    }

    public async Task<OperationResult> RequestAsync(
        OperationContext context, IReadOnlyList<Guid> documentVersionIds, string? reason, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.ManageOrganization, requireMfa: true)) return OperationResult.Forbidden;
        var ids = documentVersionIds.Distinct().ToArray();
        var text = reason?.Trim();
        if (ids.Length is 0 or > MaxPerRequest) return Invalid($"請選擇 1 至 {MaxPerRequest} 份到期佐證。");
        if (string.IsNullOrEmpty(text) || text.Length > 1000) return Invalid("處置理由為必填，最多 1000 個字元。");
        if (await (await EligibleAsync(cancellationToken)).CountAsync(item => ids.Contains(item.Id), cancellationToken) != ids.Length)
            return Invalid("所選佐證未到期、仍在使用或已有處置申請，請重新載入後再選擇。");
        var now = time.GetUtcNow();
        foreach (var id in ids)
        {
            var disposition = new EvidenceDispositionRecord
            {
                Id = Guid.NewGuid(),
                OrganizationId = OrganizationId,
                DocumentVersionId = id,
                Reason = text,
                Status = EvidenceDispositionStatus.Requested,
                RequestedBy = context.ActorId,
                RequestedAt = now
            };
            db.EvidenceDispositions.Add(disposition);
            OperationAudit.AppendTracked(db, context, OrganizationId, "evidence.disposition.requested", Resource, disposition.Id, text);
        }
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return OperationResult.Conflict;
        }
        return OperationResult.Success($"已申請處置 {ids.Length} 份佐證，待另一位管理者核准。");
    }

    public async Task<OperationResult> DecideAsync(
        OperationContext context, IReadOnlyList<Guid> dispositionIds, bool approve, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.ManageOrganization, requireMfa: true)) return OperationResult.Forbidden;
        var ids = dispositionIds.Distinct().ToArray();
        if (ids.Length is 0 or > MaxPerRequest) return Invalid($"請選擇 1 至 {MaxPerRequest} 筆申請。");
        var dispositions = await db.EvidenceDispositions.Where(item => ids.Contains(item.Id)).ToArrayAsync(cancellationToken);
        if (dispositions.Length != ids.Length) return OperationResult.NotFound;
        if (dispositions.FirstOrDefault(item => item.Status != EvidenceDispositionStatus.Requested) is { } decided) return await StaleDecisionAsync(decided.Id);
        if (approve)
        {
            if (context.ActorId is null || dispositions.Any(item => item.RequestedBy == context.ActorId))
                return Invalid("職責分離：申請處置的成員不可核准自己的申請。");
            var versionIds = dispositions.Select(item => item.DocumentVersionId).ToArray();
            if (await (await ExpiredAsync(cancellationToken)).Where(Unused(db)).CountAsync(item => versionIds.Contains(item.Id), cancellationToken) != ids.Length)
                return Invalid("部分佐證已不符合處置條件（保存期限變更或重新被使用），請退回該申請。");
        }
        foreach (var disposition in dispositions)
        {
            disposition.Status = approve ? EvidenceDispositionStatus.Approved : EvidenceDispositionStatus.Rejected;
            disposition.DecidedBy = context.ActorId;
            disposition.DecidedAt = time.GetUtcNow();
            OperationAudit.AppendTracked(db, context, OrganizationId,
                approve ? "evidence.disposition.approved" : "evidence.disposition.rejected", Resource, disposition.Id);
        }
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            return await StaleDecisionAsync(((EvidenceDispositionRecord)exception.Entries[0].Entity).Id);
        }
        return OperationResult.Success(approve
            ? $"已核准處置 {ids.Length} 份佐證；檔案不可再下載，實體檔案由維運人員清除。"
            : $"已退回 {ids.Length} 筆處置申請。");

        async Task<OperationResult> StaleDecisionAsync(Guid id)
        {
            await OperationAudit.RecordStaleRejectionAsync(db, context, OrganizationId, "DecideDisposition", Resource, id, cancellationToken);
            return OperationResult.Conflict;
        }
    }

    /// <summary>Versions past the retention period; empty when evidence is kept permanently.</summary>
    public async Task<IQueryable<EvidenceDocumentVersionRecord>> ExpiredAsync(CancellationToken cancellationToken)
    {
        var years = await db.Organizations.Where(item => item.Id == OrganizationId).Select(item => item.EvidenceRetentionYears).SingleAsync(cancellationToken);
        var cutoff = time.GetUtcNow().AddYears(-(years ?? 0));
        return db.EvidenceDocumentVersions.AsNoTracking()
            .Where(item => years != null && item.UploadedAt <= cutoff && (item.RetentionLockedAt == null || item.RetentionLockedAt <= cutoff));
    }

    /// <summary>Expired versions that no current record uses and that have no pending or approved disposition.</summary>
    public async Task<IQueryable<EvidenceDocumentVersionRecord>> EligibleAsync(CancellationToken cancellationToken) =>
        (await ExpiredAsync(cancellationToken)).Where(Unused(db)).Where(item => !db.EvidenceDispositions.Any(
            disposition => disposition.DocumentVersionId == item.Id && disposition.Status != EvidenceDispositionStatus.Rejected));

    /// <summary>
    /// True when no record in use was ever linked to the version. In use means: any inventory that is not closed, with its activities,
    /// calculations, findings and verifications, plus factors, PCRs and pools that are current or that such an inventory refers to.
    /// </summary>
    private static System.Linq.Expressions.Expression<Func<EvidenceDocumentVersionRecord, bool>> Unused(CarbonFootprintDbContext db)
    {
        var inventories = db.InventoryProjectVersions.Where(item => !ClosedInventoryStatuses.Contains(item.WorkflowStatus));
        var activities = db.ActivityData.Where(item => inventories.Any(owner => owner.Id == item.InventoryProjectVersionId));
        var verifications = db.InventoryVerifications.Where(item => inventories.Any(owner => owner.Id == item.InventoryProjectVersionId));
        return version => !db.EvidenceLinks.Any(link => link.DocumentVersionId == version.Id && (
            link.TargetType == EvidenceTargetTypes.Activity && activities.Any(item => item.Id == link.TargetId)
            || link.TargetType == EvidenceTargetTypes.Factor && (activities.Any(item => item.FactorVersionId == link.TargetId)
                || db.EmissionFactorVersions.Any(item => item.Id == link.TargetId && item.PublicationStatus != "Withdrawn"))
            || link.TargetType == EvidenceTargetTypes.PcrVersion && (inventories.Any(item => item.PcrVersionId == link.TargetId)
                || db.PcrVersions.Any(item => item.Id == link.TargetId && item.PublicationStatus != "Withdrawn"))
            || link.TargetType == EvidenceTargetTypes.AllocationPool && (activities.Any(item => item.AllocationPoolId == link.TargetId)
                || db.AllocationPools.Any(item => item.Id == link.TargetId && item.Status != "Superseded"))
            || link.TargetType == EvidenceTargetTypes.ReviewFinding
                && db.InventoryReviewFindings.Any(item => item.Id == link.TargetId && inventories.Any(owner => owner.Id == item.InventoryProjectVersionId))
            || link.TargetType == EvidenceTargetTypes.Verification && verifications.Any(item => item.Id == link.TargetId)
            || link.TargetType == EvidenceTargetTypes.VerificationSample
                && db.InventoryVerificationSamples.Any(item => item.Id == link.TargetId && verifications.Any(owner => owner.Id == item.VerificationId))
            || link.TargetType == EvidenceTargetTypes.CalculationRun
                && db.CalculationRuns.Any(item => item.Id == link.TargetId && inventories.Any(owner => owner.Id == item.ProjectVersionId))));
    }

    private static OperationResult Invalid(string message) => OperationResult.Invalid("retention", message);
}
