using CarbonFootprint.Application.Governance;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Infrastructure.Governance;

/// <summary>Review and verification findings: raised and closed by independent reviewers or the assigned verifier, answered by editors.</summary>
public sealed partial class InventoryWorkflowService
{
    private const string FindingResource = "InventoryReviewFinding";

    public async Task<OperationResult> AddFindingAsync(
        OperationContext context, Guid projectVersionId, ReviewFindingInput input, CancellationToken cancellationToken)
    {
        var project = await db.InventoryProjectVersions.AsNoTracking().SingleOrDefaultAsync(item => item.Id == projectVersionId, cancellationToken);
        if (project is null) return OperationResult.NotFound;
        var (phase, failure) = await FindingPhaseAsync(context, project, cancellationToken);
        if (failure is not null) return failure;
        if (!ReviewFindingCodes.Severities.Contains(input.Severity) || !ReviewFindingCodes.Categories.Contains(input.Category)
            || !ReviewFindingCodes.TargetTypes.Contains(input.TargetType) || string.IsNullOrWhiteSpace(input.Description))
            return OperationResult.Invalid("finding", "請選擇嚴重度、類別、對象類型並填寫發現內容。");
        if (input.DueDate is { } due && due < DateOnly.FromDateTime(DateTime.UtcNow))
            return OperationResult.Invalid("finding", "改善期限不可早於今天。");
        var targetId = input.TargetType == "InventoryProjectVersion" ? project.Id : input.TargetId ?? Guid.Empty;
        if (!await BelongsToProjectAsync(input.TargetType!, targetId, project.Id, cancellationToken))
            return OperationResult.Invalid("finding", "發現所指的紀錄不屬於此盤查版本。");
        if (input.OwnerUserId is { } owner && !await db.OrganizationMemberships.AnyAsync(item => item.UserId == owner && item.RevokedAt == null, cancellationToken))
            return OperationResult.Invalid("finding", "負責人必須是本組織有效成員。");

        var cycle = await db.InventoryReviewCycles.Where(item => item.InventoryProjectVersionId == project.Id)
            .Select(item => (int?)item.CycleNumber).MaxAsync(cancellationToken) ?? 0;
        var finding = new InventoryReviewFindingRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = OrganizationId,
            InventoryProjectVersionId = project.Id,
            CycleNumber = cycle,
            Phase = phase!,
            Severity = input.Severity!,
            Category = input.Category!,
            TargetType = input.TargetType!,
            TargetId = targetId,
            Description = input.Description.Trim(),
            OwnerUserId = input.OwnerUserId,
            DueDate = input.DueDate,
            Status = ReviewFindingCodes.Open,
            CreatedBy = context.ActorId,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.InventoryReviewFindings.Add(finding);
        OperationAudit.AppendTracked(db, context, OrganizationId, "finding.created", FindingResource, finding.Id);
        await db.SaveChangesAsync(cancellationToken);
        return OperationResult.Success("已記錄發現。", project.Id, finding.Id);
    }

    public async Task<OperationResult> RespondToFindingAsync(
        OperationContext context, Guid findingId, string? response, uint rowVersion, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.EditInventory, requireMfa: false)) return OperationResult.Forbidden;
        var finding = await db.InventoryReviewFindings.SingleOrDefaultAsync(item => item.Id == findingId, cancellationToken);
        if (finding is null) return OperationResult.NotFound;
        if (rowVersion != finding.RowVersion) return await StaleFindingAsync(context, "RespondToFinding", finding.Id, cancellationToken);
        if (!ReviewFindingCodes.IsOpen(finding.Status)) return OperationResult.Invalid("finding", "此發現已結案。");
        if (string.IsNullOrWhiteSpace(response)) return OperationResult.Invalid("finding", "請填寫回覆內容。");

        finding.Status = ReviewFindingCodes.Responded;
        finding.Response = response.Trim();
        finding.RespondedBy = context.ActorId;
        finding.RespondedAt = DateTimeOffset.UtcNow;
        OperationAudit.AppendTracked(db, context, OrganizationId, "finding.responded", FindingResource, finding.Id);
        return await SaveFindingAsync(context, "RespondToFinding", finding, OperationResult.Success("已回覆發現。", finding.InventoryProjectVersionId), cancellationToken);
    }

    public async Task<OperationResult> CloseFindingAsync(
        OperationContext context, Guid findingId, bool accept, string? resolution, uint rowVersion, CancellationToken cancellationToken)
    {
        var finding = await db.InventoryReviewFindings.SingleOrDefaultAsync(item => item.Id == findingId, cancellationToken);
        if (finding is null) return OperationResult.NotFound;
        var project = await db.InventoryProjectVersions.AsNoTracking().SingleAsync(item => item.Id == finding.InventoryProjectVersionId, cancellationToken);
        var (phase, failure) = await FindingPhaseAsync(context, project, cancellationToken);
        if (failure is not null) return failure;
        if (phase != finding.Phase) return OperationResult.Invalid("finding", "只能在發現所屬的審查或查驗階段結案。");
        if (rowVersion != finding.RowVersion) return await StaleFindingAsync(context, "CloseFinding", finding.Id, cancellationToken);
        if (!ReviewFindingCodes.IsOpen(finding.Status)) return OperationResult.Invalid("finding", "此發現已結案。");
        if (string.IsNullOrWhiteSpace(resolution))
            return OperationResult.Invalid("finding", accept ? "接受未改善的發現時必須說明理由。" : "結案時必須說明處理結果。");

        finding.Status = accept ? ReviewFindingCodes.Accepted : ReviewFindingCodes.Resolved;
        finding.Resolution = resolution.Trim();
        finding.ResolvedBy = context.ActorId;
        finding.ResolvedAt = DateTimeOffset.UtcNow;
        OperationAudit.AppendTracked(db, context, OrganizationId, accept ? "finding.accepted" : "finding.resolved", FindingResource, finding.Id);
        return await SaveFindingAsync(context, "CloseFinding", finding,
            OperationResult.Success(accept ? "已明確接受此發現。" : "發現已結案。", finding.InventoryProjectVersionId), cancellationToken);
    }

    /// <summary>Findings belong to the review or the verification in progress; both need an independent actor.</summary>
    private async Task<(string? Phase, OperationResult? Failure)> FindingPhaseAsync(
        OperationContext context, InventoryProjectVersionRecord project, CancellationToken cancellationToken)
    {
        var status = Enum.Parse<InventoryWorkflowStatus>(project.WorkflowStatus);
        string phase;
        if (InventoryWorkflow.IsUnderReview(status))
        {
            if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.ReviewInventory, requireMfa: true)) return (null, OperationResult.Forbidden);
            phase = ReviewFindingCodes.Review;
        }
        else if (status == InventoryWorkflowStatus.UnderVerification)
        {
            if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.VerifyInventory, requireMfa: true)) return (null, OperationResult.Forbidden);
            if ((await CurrentVerificationAsync(project.Id, cancellationToken))?.VerifierUserId != context.ActorId)
                return (null, OperationResult.Invalid("finding", "只有被指派的查驗人員可以記錄或結案查驗發現。"));
            phase = ReviewFindingCodes.Verification;
        }
        else
        {
            return (null, OperationResult.Invalid("finding", "只有審查中或查驗中的盤查版本可以記錄或結案發現。"));
        }
        return await IsIndependentAsync(context.ActorId, project.Id, cancellationToken)
            ? (phase, null)
            : (null, OperationResult.Invalid("finding", NotIndependent));
    }

    private Task<bool> BelongsToProjectAsync(string targetType, Guid targetId, Guid projectId, CancellationToken cancellationToken)
    {
        var activities = db.ActivityData.Where(item => item.InventoryProjectVersionId == projectId);
        return targetType switch
        {
            "InventoryProjectVersion" => Task.FromResult(targetId == projectId),
            "StageDeclaration" => db.LifecycleStageDeclarations.AnyAsync(item => item.Id == targetId && item.InventoryProjectVersionId == projectId, cancellationToken),
            "Activity" => activities.AnyAsync(item => item.Id == targetId, cancellationToken),
            "Factor" => activities.AnyAsync(item => item.FactorVersionId == targetId, cancellationToken),
            "CalculationRun" => db.CalculationRuns.AnyAsync(item => item.Id == targetId && item.ProjectVersionId == projectId, cancellationToken),
            "EvidenceDocumentVersion" => db.EvidenceLinks.AnyAsync(item => item.DocumentVersionId == targetId
                && item.TargetType == Domain.Modules.Evidence.EvidenceTargetTypes.Activity
                && activities.Any(activity => activity.Id == item.TargetId), cancellationToken),
            _ => Task.FromResult(false)
        };
    }

    private async Task<OperationResult> StaleFindingAsync(OperationContext context, string operation, Guid id, CancellationToken cancellationToken)
    {
        await OperationAudit.RecordStaleRejectionAsync(db, context, OrganizationId, operation, FindingResource, id, cancellationToken);
        return OperationResult.Conflict;
    }

    private async Task<OperationResult> SaveFindingAsync(
        OperationContext context, string operation, InventoryReviewFindingRecord finding, OperationResult success, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return success;
        }
        catch (DbUpdateConcurrencyException)
        {
            return await StaleFindingAsync(context, operation, finding.Id, cancellationToken);
        }
    }
}
