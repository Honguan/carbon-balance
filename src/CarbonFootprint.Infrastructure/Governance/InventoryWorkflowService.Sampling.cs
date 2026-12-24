using CarbonFootprint.Application.Governance;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Infrastructure.Governance;

/// <summary>Verification samples: recorded and withdrawn by the assigned verifier until the conclusion.</summary>
public sealed partial class InventoryWorkflowService
{
    private const string SampleResource = "InventoryVerificationSample";

    public async Task<OperationResult> AddSampleAsync(
        OperationContext context, Guid projectVersionId, VerificationSampleInput input, CancellationToken cancellationToken)
    {
        var (failure, verification) = await SamplingAsync(context, projectVersionId, cancellationToken);
        if (failure is not null) return failure;
        if (!ReviewFindingCodes.TargetTypes.Contains(input.TargetType) || string.IsNullOrWhiteSpace(input.Reason)
            || string.IsNullOrWhiteSpace(input.Procedure) || string.IsNullOrWhiteSpace(input.Result))
            return OperationResult.Invalid("sample", "請選擇抽樣對象，並填寫抽樣理由、查驗程序與結果。");
        var targetId = input.TargetType == "InventoryProjectVersion" ? projectVersionId : input.TargetId ?? Guid.Empty;
        if (!await BelongsToProjectAsync(input.TargetType!, targetId, projectVersionId, cancellationToken))
            return OperationResult.Invalid("sample", "抽樣對象不屬於此盤查版本。");

        var sample = new InventoryVerificationSampleRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = OrganizationId,
            VerificationId = verification!.Id,
            TargetType = input.TargetType!,
            TargetId = targetId,
            Reason = input.Reason.Trim(),
            Procedure = input.Procedure.Trim(),
            Result = input.Result.Trim(),
            CreatedBy = context.ActorId,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.InventoryVerificationSamples.Add(sample);
        OperationAudit.AppendTracked(db, context, OrganizationId, "verification.sample.recorded", SampleResource, sample.Id);
        await db.SaveChangesAsync(cancellationToken);
        return OperationResult.Success("已記錄抽樣項目。", projectVersionId, sample.Id);
    }

    public async Task<OperationResult> RemoveSampleAsync(
        OperationContext context, Guid projectVersionId, Guid sampleId, CancellationToken cancellationToken)
    {
        var (failure, verification) = await SamplingAsync(context, projectVersionId, cancellationToken);
        if (failure is not null) return failure;
        var sample = await db.InventoryVerificationSamples.SingleOrDefaultAsync(
            item => item.Id == sampleId && item.VerificationId == verification!.Id && item.RemovedAt == null, cancellationToken);
        if (sample is null) return OperationResult.NotFound;

        sample.RemovedAt = DateTimeOffset.UtcNow;
        sample.RemovedBy = context.ActorId;
        OperationAudit.AppendTracked(db, context, OrganizationId, "verification.sample.removed", SampleResource, sample.Id);
        await db.SaveChangesAsync(cancellationToken);
        return OperationResult.Success("已撤除抽樣項目；原紀錄仍保留。", projectVersionId);
    }

    /// <summary>The verification in progress, provided the actor is its assigned, independent verifier.</summary>
    private async Task<(OperationResult? Failure, InventoryVerificationRecord? Verification)> SamplingAsync(
        OperationContext context, Guid projectVersionId, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.VerifyInventory, requireMfa: true)) return (OperationResult.Forbidden, null);
        var status = await db.InventoryProjectVersions.Where(item => item.Id == projectVersionId)
            .Select(item => item.WorkflowStatus).SingleOrDefaultAsync(cancellationToken);
        if (status is null) return (OperationResult.NotFound, null);
        var verification = await CurrentVerificationAsync(projectVersionId, cancellationToken);
        if (status != nameof(InventoryWorkflowStatus.UnderVerification) || verification?.VerifierUserId != context.ActorId)
            return (OperationResult.Invalid("sample", "只有被指派的查驗人員可在查驗中記錄抽樣項目。"), null);
        return await IsIndependentAsync(context.ActorId, projectVersionId, cancellationToken)
            ? (null, verification)
            : (OperationResult.Invalid("sample", NotIndependent), null);
    }
}
