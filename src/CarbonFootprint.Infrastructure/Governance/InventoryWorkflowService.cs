using CarbonFootprint.Application.Governance;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Application.Readiness;
using CarbonFootprint.Domain.Modules.Evidence;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Infrastructure.Governance;

/// <summary>Applies the transitions defined in <see cref="InventoryWorkflow.Transitions"/>; the only writer of WorkflowStatus.</summary>
public sealed partial class InventoryWorkflowService(
    CarbonFootprintDbContext db, IOperationAuthorizer authorizer, IOrganizationScope scope, IInventoryReadiness readiness) : IInventoryWorkflow
{
    private const string ResourceType = "InventoryProjectVersion";
    private const string NotIndependent = "您曾建立或編修此盤查版本，依職責分離不可審查、核准或查驗。";
    private Guid OrganizationId => scope.OrganizationId ?? throw new InvalidOperationException("缺少目前組織範圍。");

    public async Task<OperationResult> SubmitAsync(
        OperationContext context, Guid projectVersionId, uint rowVersion,
        IReadOnlyList<ReadinessAcknowledgement> acknowledgements, CancellationToken cancellationToken)
    {
        var current = await db.InventoryProjectVersions.AsNoTracking().Where(item => item.Id == projectVersionId)
            .Select(item => item.WorkflowStatus).SingleOrDefaultAsync(cancellationToken);
        var target = current == nameof(InventoryWorkflowStatus.ChangesRequested) ? InventoryWorkflowStatus.Resubmitted : InventoryWorkflowStatus.Submitted;
        var (failure, project, transition) = await BeginAsync(context, projectVersionId, target, rowVersion, "SubmitInventory", cancellationToken);
        if (failure is not null) return failure;

        var report = await readiness.BuildReportAsync(project!.Id, acknowledgements, cancellationToken);
        if (!report.CanSubmit)
        {
            return OperationResult.Invalid("review", report.Findings.Where(item => item.Severity == ReadinessSeverity.BlockingError)
                .Select(finding => $"{finding.Code}：{finding.Message}")
                .Concat(report.UnacknowledgedExplanations.Select(finding => $"{finding.Code}：{finding.Message}（須填寫說明並確認）"))
                .ToArray());
        }

        var now = DateTimeOffset.UtcNow;
        project.WorkflowStatus = target.ToString();
        project.SubmittedAt = now;
        var activityIds = await db.ActivityData.Where(item => item.InventoryProjectVersionId == project.Id && item.RetiredAt == null)
            .Select(item => item.Id).ToArrayAsync(cancellationToken);
        await EvidenceDocumentService.LockRetentionAsync(db, EvidenceTargetTypes.Activity, activityIds, cancellationToken);
        var runIds = await db.CalculationRuns.Where(item => item.ProjectVersionId == project.Id).Select(item => item.Id).ToArrayAsync(cancellationToken);
        await EvidenceDocumentService.LockRetentionAsync(db, EvidenceTargetTypes.CalculationRun, runIds, cancellationToken);
        // Each submission is preserved as a cycle tied to the exact calculation input it was submitted with.
        var run = await db.CalculationRuns.AsNoTracking().Where(item => item.ProjectVersionId == project.Id)
            .OrderByDescending(item => item.CreatedAt).Select(item => new { item.Id, item.InputSha256 }).FirstOrDefaultAsync(cancellationToken);
        var cycleNumber = await db.InventoryReviewCycles.Where(item => item.InventoryProjectVersionId == project.Id)
            .Select(item => (int?)item.CycleNumber).MaxAsync(cancellationToken) ?? 0;
        db.InventoryReviewCycles.Add(new InventoryReviewCycleRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = OrganizationId,
            InventoryProjectVersionId = project.Id,
            CycleNumber = cycleNumber + 1,
            SubmittedBy = context.ActorId,
            SubmittedAt = now,
            ReadinessReportSha256 = report.Sha256(),
            CalculationRunId = run?.Id,
            InputSha256 = run?.InputSha256
        });
        OperationAudit.AppendTracked(db, context, OrganizationId, transition!.Action, ResourceType, project.Id, metadata: new Dictionary<string, object?>
        {
            ["readinessReportSha256"] = report.Sha256(),
            ["readinessAsOf"] = report.AsOf.ToString("yyyy-MM-dd"),
            ["readinessFindingCounts"] = report.Findings.GroupBy(item => item.Severity.ToString())
                .OrderBy(group => group.Key, StringComparer.Ordinal).ToDictionary(group => group.Key, group => (object?)group.Count()),
            ["readinessAcknowledgements"] = acknowledgements
                .Where(ack => report.Findings.Any(item => item.Code == ack.Code && item.EntityKey == ack.EntityKey))
                .OrderBy(ack => ack.Code, StringComparer.Ordinal).ThenBy(ack => ack.EntityKey, StringComparer.Ordinal)
                .Select(ack => new Dictionary<string, object?> { ["code"] = ack.Code, ["entityKey"] = ack.EntityKey, ["justification"] = ack.Justification })
                .ToArray(),
            ["reviewCycle"] = cycleNumber + 1
        });
        return await SaveAsync(context, "SubmitInventory", project.Id,
            OperationResult.Success(target == InventoryWorkflowStatus.Resubmitted ? "盤查版本已補正後重新送審。" : "盤查版本已送審。"), cancellationToken);
    }

    public async Task<OperationResult> StartReviewAsync(OperationContext context, Guid projectVersionId, uint rowVersion, CancellationToken cancellationToken)
    {
        var (failure, project, transition) = await BeginAsync(context, projectVersionId, InventoryWorkflowStatus.InReview, rowVersion, "StartReview", cancellationToken);
        if (failure is not null) return failure;
        project!.WorkflowStatus = InventoryWorkflowStatus.InReview.ToString();
        OperationAudit.AppendTracked(db, context, OrganizationId, transition!.Action, ResourceType, project.Id);
        return await SaveAsync(context, "StartReview", project.Id, OperationResult.Success("已開始審查。"), cancellationToken);
    }

    public async Task<OperationResult> ReviewAsync(
        OperationContext context, Guid projectVersionId, InventoryWorkflowStatus decision, string? reviewComment,
        uint rowVersion, CancellationToken cancellationToken)
    {
        if (decision is not InventoryWorkflowStatus.Approved and not InventoryWorkflowStatus.ChangesRequested) return OperationResult.BadRequest;
        var (failure, project, transition) = await BeginAsync(context, projectVersionId, decision, rowVersion, "ReviewInventory", cancellationToken);
        if (failure is not null) return failure;
        if (decision == InventoryWorkflowStatus.ChangesRequested && string.IsNullOrWhiteSpace(reviewComment))
        {
            return OperationResult.Invalid("review", "要求補正時必須提供審查意見。");
        }
        if (decision == InventoryWorkflowStatus.Approved)
        {
            if (await OpenFindingsAsync(project!.Id, ReviewFindingCodes.Review, cancellationToken) is > 0 and var open)
                return OperationResult.Invalid("review", $"尚有 {open} 項審查發現未解決或未經明確接受，不可核准。");
            if (await readiness.GetCurrentRunErrorAsync(project.Id, cancellationToken) is { } currentRunError)
                return OperationResult.Invalid("review", currentRunError);
        }

        var now = DateTimeOffset.UtcNow;
        project!.WorkflowStatus = decision.ToString();
        project.ReviewedAt = now;
        project.ReviewedBy = context.ActorId;
        project.ReviewComment = reviewComment?.Trim();
        if (await db.InventoryReviewCycles.Where(item => item.InventoryProjectVersionId == project.Id && item.Outcome == null)
                .OrderByDescending(item => item.CycleNumber).FirstOrDefaultAsync(cancellationToken) is { } cycle)
        {
            cycle.Outcome = decision.ToString();
            cycle.DecidedAt = now;
            cycle.DecidedBy = context.ActorId;
            cycle.DecisionComment = project.ReviewComment;
        }
        if (decision == InventoryWorkflowStatus.Approved) await LockFindingEvidenceAsync(project.Id, cancellationToken);
        OperationAudit.AppendTracked(db, context, OrganizationId, transition!.Action, ResourceType, project.Id, reason: project.ReviewComment);
        return await SaveAsync(context, "ReviewInventory", project.Id,
            OperationResult.Success(decision == InventoryWorkflowStatus.Approved ? "盤查版本已核准。" : "盤查版本已退回補正。"), cancellationToken);
    }

    public async Task<OperationResult> RequestVerificationAsync(
        OperationContext context, Guid projectVersionId, VerificationRequest request, uint rowVersion, CancellationToken cancellationToken)
    {
        var (failure, project, transition) = await BeginAsync(
            context, projectVersionId, InventoryWorkflowStatus.VerificationRequested, rowVersion, "RequestVerification", cancellationToken);
        if (failure is not null) return failure;
        if (string.IsNullOrWhiteSpace(request.VerificationOrganization) || string.IsNullOrWhiteSpace(request.VerifierQualification)
            || string.IsNullOrWhiteSpace(request.EngagementReference) || string.IsNullOrWhiteSpace(request.Scope))
        {
            return OperationResult.Invalid("verification", "查驗機構、查驗人員資格、委任編號與查驗範圍皆為必填。");
        }
        var verifierRole = OrganizationRole.Verifier.ToString();
        if (!await db.OrganizationMemberships.AnyAsync(
                item => item.UserId == request.VerifierUserId && item.Role == verifierRole && item.RevokedAt == null, cancellationToken))
        {
            return OperationResult.Invalid("verification", "指定的查驗人員必須是本組織有效的外部查驗者成員。");
        }

        project!.WorkflowStatus = InventoryWorkflowStatus.VerificationRequested.ToString();
        var verification = new InventoryVerificationRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = OrganizationId,
            InventoryProjectVersionId = project.Id,
            VerificationOrganization = request.VerificationOrganization.Trim(),
            VerifierQualification = request.VerifierQualification.Trim(),
            EngagementReference = request.EngagementReference.Trim(),
            Scope = request.Scope.Trim(),
            VerifierUserId = request.VerifierUserId,
            RequestedBy = context.ActorId,
            RequestedAt = DateTimeOffset.UtcNow
        };
        db.InventoryVerifications.Add(verification);
        OperationAudit.AppendTracked(db, context, OrganizationId, transition!.Action, ResourceType, project.Id,
            metadata: new Dictionary<string, object?> { ["verificationId"] = verification.Id, ["verifierUserId"] = request.VerifierUserId });
        return await SaveAsync(context, "RequestVerification", project.Id, OperationResult.Success("已申請外部查驗。"), cancellationToken);
    }

    public async Task<OperationResult> StartVerificationAsync(OperationContext context, Guid projectVersionId, uint rowVersion, CancellationToken cancellationToken)
    {
        var (failure, project, transition) = await BeginAsync(
            context, projectVersionId, InventoryWorkflowStatus.UnderVerification, rowVersion, "StartVerification", cancellationToken);
        if (failure is not null) return failure;
        var verification = await CurrentVerificationAsync(project!.Id, cancellationToken);
        if (verification is null || verification.VerifierUserId != context.ActorId)
            return OperationResult.Invalid("verification", "只有被指派的查驗人員可以開始查驗。");

        project.WorkflowStatus = InventoryWorkflowStatus.UnderVerification.ToString();
        verification.StartedAt = DateTimeOffset.UtcNow;
        OperationAudit.AppendTracked(db, context, OrganizationId, transition!.Action, ResourceType, project.Id,
            metadata: new Dictionary<string, object?> { ["verificationId"] = verification.Id });
        return await SaveAsync(context, "StartVerification", project.Id, OperationResult.Success("已開始查驗。"), cancellationToken);
    }

    public async Task<OperationResult> ConcludeVerificationAsync(
        OperationContext context, Guid projectVersionId, VerificationConclusion conclusion, uint rowVersion, CancellationToken cancellationToken)
    {
        if (conclusion.Decision is not InventoryWorkflowStatus.Verified and not InventoryWorkflowStatus.Rejected
            and not InventoryWorkflowStatus.ChangesRequested) return OperationResult.BadRequest;
        var returning = conclusion.Decision == InventoryWorkflowStatus.ChangesRequested;
        var (failure, project, transition) = await BeginAsync(context, projectVersionId, conclusion.Decision, rowVersion, "ConcludeVerification",
            cancellationToken, OrganizationPermission.VerifyInventory);
        if (failure is not null) return failure;
        var verification = await CurrentVerificationAsync(project!.Id, cancellationToken);
        if (verification is null || verification.VerifierUserId != context.ActorId)
            return OperationResult.Invalid("verification", "只有被指派的查驗人員可以作成查驗結論。");
        if (returning && (string.IsNullOrWhiteSpace(conclusion.Statement) || conclusion.Statement.Trim().Length > 2000))
            return OperationResult.Invalid("verification", "退回補正時必須說明原因，最多 2000 個字元。");
        if (!returning && (string.IsNullOrWhiteSpace(conclusion.SamplingPlan)
            || string.IsNullOrWhiteSpace(conclusion.ChecklistSummary) || string.IsNullOrWhiteSpace(conclusion.Statement)))
            return OperationResult.Invalid("verification", "抽樣計畫、查核清單與查驗結論聲明皆為必填。");
        var sampleIds = await db.InventoryVerificationSamples.Where(item => item.VerificationId == verification.Id && item.RemovedAt == null)
            .Select(item => item.Id).ToArrayAsync(cancellationToken);
        if (!returning && sampleIds.Length == 0) return OperationResult.Invalid("verification", "作成查驗結論前必須至少記錄一筆抽樣項目。");

        string? statementSha256 = null;
        if (conclusion.Decision == InventoryWorkflowStatus.Verified)
        {
            if (await OpenFindingsAsync(project.Id, ReviewFindingCodes.Verification, cancellationToken) is > 0 and var open)
                return OperationResult.Invalid("verification", $"尚有 {open} 項查驗發現未解決或未經明確接受，不可作成查驗通過結論。");
            var statements = await EvidenceIndex.ReadAsync(db, EvidenceTargetTypes.Verification, [verification.Id], cancellationToken);
            var signed = statements.Where(item => item.Category == EvidenceCategories.VerificationStatement).ToArray();
            if (signed.Length == 0 || signed.Any(item => item.ScanStatus != MalwareScanStatus.Clean.ToString()))
                return OperationResult.Invalid("verification", "查驗通過前必須上傳並連結掃描通過的簽署查驗聲明文件。");
            statementSha256 = EvidenceSetDigest.Compute(signed.Select(item => item.Sha256));
        }

        var now = DateTimeOffset.UtcNow;
        project.WorkflowStatus = conclusion.Decision.ToString();
        verification.SamplingPlan = conclusion.SamplingPlan?.Trim() ?? string.Empty;
        verification.ChecklistSummary = conclusion.ChecklistSummary?.Trim() ?? string.Empty;
        verification.ConclusionStatement = conclusion.Statement!.Trim();
        if (returning)
        {
            project.ReviewComment = verification.ConclusionStatement;
            project.ReviewedAt = now;
            project.ReviewedBy = context.ActorId;
        }
        verification.Conclusion = conclusion.Decision.ToString();
        verification.StatementSha256 = statementSha256;
        verification.ConcludedAt = now;
        await EvidenceDocumentService.LockRetentionAsync(db, EvidenceTargetTypes.Verification, [verification.Id], cancellationToken);
        await EvidenceDocumentService.LockRetentionAsync(db, EvidenceTargetTypes.VerificationSample, sampleIds, cancellationToken);
        await LockFindingEvidenceAsync(project.Id, cancellationToken);
        OperationAudit.AppendTracked(db, context, OrganizationId, transition!.Action, ResourceType, project.Id,
            reason: verification.ConclusionStatement,
            metadata: new Dictionary<string, object?> { ["verificationId"] = verification.Id, ["statementSha256"] = statementSha256 });
        return await SaveAsync(context, "ConcludeVerification", project.Id,
            OperationResult.Success(conclusion.Decision switch
            {
                InventoryWorkflowStatus.Verified => "查驗通過。",
                InventoryWorkflowStatus.ChangesRequested => "已退回補正；補正後須重新送審、核准，再申請查驗。",
                _ => "查驗未通過；請建立新盤查版本修正。"
            }), cancellationToken);
    }

    public async Task<OperationResult> PublishAsync(
        OperationContext context, Guid projectVersionId, DateOnly validUntil, uint rowVersion, CancellationToken cancellationToken)
    {
        var (failure, project, transition) = await BeginAsync(context, projectVersionId, InventoryWorkflowStatus.Published, rowVersion, "PublishInventory", cancellationToken);
        if (failure is not null) return failure;
        if (validUntil <= DateOnly.FromDateTime(DateTime.UtcNow))
            return OperationResult.Invalid("publication", "有效期限必須晚於今天。");

        var now = DateTimeOffset.UtcNow;
        project!.WorkflowStatus = InventoryWorkflowStatus.Published.ToString();
        project.PublishedAt = now;
        project.ValidUntil = validUntil;
        OperationAudit.AppendTracked(db, context, OrganizationId, transition!.Action, ResourceType, project.Id,
            metadata: new Dictionary<string, object?> { ["validUntil"] = validUntil.ToString("yyyy-MM-dd") });
        // Earlier published footprints of the same product stay on record but are marked superseded.
        var productId = await db.ProductVersions.Where(item => item.Id == project.ProductVersionId).Select(item => item.ProductId).SingleAsync(cancellationToken);
        var published = InventoryWorkflowStatus.Published.ToString();
        var supersede = InventoryWorkflow.Find(InventoryWorkflowStatus.Published, InventoryWorkflowStatus.Superseded)!;
        foreach (var earlier in await db.InventoryProjectVersions
                     .Where(item => item.Id != project.Id && item.WorkflowStatus == published
                         && db.ProductVersions.Any(version => version.Id == item.ProductVersionId && version.ProductId == productId))
                     .ToArrayAsync(cancellationToken))
        {
            earlier.WorkflowStatus = InventoryWorkflowStatus.Superseded.ToString();
            OperationAudit.AppendTracked(db, context, OrganizationId, supersede.Action, ResourceType, earlier.Id,
                metadata: new Dictionary<string, object?> { ["supersededBy"] = project.Id });
        }
        return await SaveAsync(context, "PublishInventory", project.Id, OperationResult.Success("碳足跡已發布。"), cancellationToken);
    }

    public async Task<OperationResult> ExpireAsync(OperationContext context, Guid projectVersionId, uint rowVersion, CancellationToken cancellationToken)
    {
        var (failure, project, transition) = await BeginAsync(context, projectVersionId, InventoryWorkflowStatus.Expired, rowVersion, "ExpireInventory", cancellationToken);
        if (failure is not null) return failure;
        if (!InventoryWorkflow.IsPastValidity(project!.ValidUntil, DateOnly.FromDateTime(DateTime.UtcNow)))
            return OperationResult.Invalid("publication", "尚未超過有效期限，不可標示為過期。");
        project.WorkflowStatus = InventoryWorkflowStatus.Expired.ToString();
        OperationAudit.AppendTracked(db, context, OrganizationId, transition!.Action, ResourceType, project.Id);
        return await SaveAsync(context, "ExpireInventory", project.Id, OperationResult.Success("已標示為過期；歷史紀錄保留。"), cancellationToken);
    }

    public async Task<OperationResult> RevokeAsync(OperationContext context, Guid projectVersionId, string? reason, uint rowVersion, CancellationToken cancellationToken)
    {
        var (failure, project, transition) = await BeginAsync(context, projectVersionId, InventoryWorkflowStatus.Revoked, rowVersion, "RevokeInventory", cancellationToken);
        if (failure is not null) return failure;
        if (string.IsNullOrWhiteSpace(reason)) return OperationResult.Invalid("publication", "撤銷時必須說明原因。");
        project!.WorkflowStatus = InventoryWorkflowStatus.Revoked.ToString();
        project.RevokedAt = DateTimeOffset.UtcNow;
        project.RevocationReason = reason.Trim();
        OperationAudit.AppendTracked(db, context, OrganizationId, transition!.Action, ResourceType, project.Id, reason: project.RevocationReason);
        return await SaveAsync(context, "RevokeInventory", project.Id, OperationResult.Success("已撤銷；歷史紀錄保留。"), cancellationToken);
    }

    public async Task<bool> IsIndependentAsync(Guid? actorId, Guid projectVersionId, CancellationToken cancellationToken)
    {
        if (actorId is not { } actor) return false;
        var activityIds = db.ActivityData.Where(item => item.InventoryProjectVersionId == projectVersionId).Select(item => item.Id);
        var runIds = db.CalculationRuns.Where(item => item.ProjectVersionId == projectVersionId).Select(item => item.Id);
        var links = db.EvidenceLinks.Where(item => (item.TargetType == EvidenceTargetTypes.Activity && activityIds.Contains(item.TargetId))
            || (item.TargetType == EvidenceTargetTypes.CalculationRun && runIds.Contains(item.TargetId)));
        var resourceIds = activityIds
            .Concat(db.LifecycleStageDeclarations.Where(item => item.InventoryProjectVersionId == projectVersionId).Select(item => item.Id))
            .Concat(runIds)
            .Concat(links.Select(item => item.Id))
            .Concat(links.Select(item => item.DocumentVersionId));
        var actions = await db.AuditEvents.AsNoTracking()
            .Where(item => item.ActorId == actor && (item.ResourceId == projectVersionId || resourceIds.Contains(item.ResourceId)))
            .Select(item => item.Action).Distinct().ToArrayAsync(cancellationToken);
        return !actions.Any(InventoryWorkflow.IsAuthoringAction);
    }

    /// <summary>Looks the transition up in the central table and checks permission, MFA, freshness and independence.</summary>
    /// <param name="permission">Selects the transition when two roles can reach the same state.</param>
    private async Task<(OperationResult? Failure, InventoryProjectVersionRecord? Project, InventoryTransition? Transition)> BeginAsync(
        OperationContext context, Guid projectVersionId, InventoryWorkflowStatus target, uint rowVersion, string operation,
        CancellationToken cancellationToken, OrganizationPermission? permission = null)
    {
        var requirement = InventoryWorkflow.Transitions.First(item => item.To == target && (permission is null || item.Permission == permission));
        if (!await authorizer.IsAllowedAsync(context, requirement.Permission, requirement.RequiresMfa)) return (OperationResult.Forbidden, null, null);
        var project = await db.InventoryProjectVersions.SingleOrDefaultAsync(item => item.Id == projectVersionId, cancellationToken);
        if (project is null) return (OperationResult.NotFound, null, null);
        if (rowVersion != project.RowVersion) return (await StaleAsync(context, operation, project.Id, cancellationToken), null, null);
        var current = Enum.Parse<InventoryWorkflowStatus>(project.WorkflowStatus);
        if (InventoryWorkflow.Find(current, target) is not { } transition || transition.Permission != requirement.Permission)
            return (OperationResult.Invalid("review", $"盤查狀態不可由 {current} 轉為 {target}。"), null, null);
        if (transition.RequiresIndependence && !await IsIndependentAsync(context.ActorId, project.Id, cancellationToken))
            return (OperationResult.Invalid("review", NotIndependent), null, null);
        return (null, project, transition);
    }

    private Task<InventoryVerificationRecord?> CurrentVerificationAsync(Guid projectVersionId, CancellationToken cancellationToken) =>
        db.InventoryVerifications.Where(item => item.InventoryProjectVersionId == projectVersionId && item.ConcludedAt == null)
            .OrderByDescending(item => item.RequestedAt).FirstOrDefaultAsync(cancellationToken);

    private Task<int> OpenFindingsAsync(Guid projectVersionId, string phase, CancellationToken cancellationToken) =>
        db.InventoryReviewFindings.CountAsync(item => item.InventoryProjectVersionId == projectVersionId && item.Phase == phase
            && (item.Status == ReviewFindingCodes.Open || item.Status == ReviewFindingCodes.Responded), cancellationToken);

    private async Task LockFindingEvidenceAsync(Guid projectVersionId, CancellationToken cancellationToken)
    {
        var findingIds = await db.InventoryReviewFindings.Where(item => item.InventoryProjectVersionId == projectVersionId)
            .Select(item => item.Id).ToArrayAsync(cancellationToken);
        await EvidenceDocumentService.LockRetentionAsync(db, EvidenceTargetTypes.ReviewFinding, findingIds, cancellationToken);
    }

    private async Task<OperationResult> StaleAsync(OperationContext context, string operation, Guid id, CancellationToken cancellationToken)
    {
        await OperationAudit.RecordStaleRejectionAsync(db, context, OrganizationId, operation, ResourceType, id, cancellationToken);
        return OperationResult.Conflict;
    }

    private async Task<OperationResult> SaveAsync(
        OperationContext context, string operation, Guid id, OperationResult success, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return success;
        }
        catch (DbUpdateConcurrencyException)
        {
            return await StaleAsync(context, operation, id, cancellationToken);
        }
    }
}
