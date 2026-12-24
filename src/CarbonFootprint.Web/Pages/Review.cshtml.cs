using CarbonFootprint.Application.Governance;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Application.Readiness;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Infrastructure.Identity;
using CarbonFootprint.Infrastructure.Persistence;
using CarbonFootprint.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Web.Pages;

/// <summary>Review, verification and publication of one inventory version. Reads only; every change goes through <see cref="IInventoryWorkflow"/>.</summary>
[Authorize]
public sealed class ReviewModel(
    CarbonFootprintDbContext db, IInventoryWorkflow workflow, IInventoryReadiness readiness,
    IAuthorizationService authorization, UserManager<ApplicationUser> users) : PageModel
{
    public sealed record CycleView(InventoryReviewCycleRecord Cycle, decimal? ProductTotal, CalculationRunDifference? ChangeFromPrevious);

    [BindProperty(SupportsGet = true)]
    public Guid ProjectVersionId { get; set; }

    [TempData]
    public string? StatusMessage { get; set; }

    public InventoryProjectVersionRecord Project { get; private set; } = null!;
    public InventoryWorkflowStatus Status { get; private set; }
    public string ProductName { get; private set; } = string.Empty;
    public bool? ReadyForReview { get; private set; }
    public bool IsIndependent { get; private set; }
    public bool CanReview { get; private set; }
    public bool CanVerify { get; private set; }
    public bool CanEdit { get; private set; }
    public bool CanManage { get; private set; }
    public Guid? ActorId { get; private set; }
    public IReadOnlyList<CycleView> Cycles { get; private set; } = [];
    public IReadOnlyList<InventoryVerificationSampleRecord> Samples { get; private set; } = [];
    public IReadOnlyList<(Guid UserId, string Email)> Members { get; private set; } = [];
    public IReadOnlyList<(Guid Id, string Name)> Activities { get; private set; } = [];
    public IReadOnlyList<InventoryReviewFindingRecord> Findings { get; private set; } = [];
    public InventoryVerificationRecord? Verification { get; private set; }
    /// <summary>Verifications that returned the version earlier, newest first.</summary>
    public IReadOnlyList<InventoryVerificationRecord> EarlierVerifications { get; private set; } = [];
    public IReadOnlyList<(Guid UserId, string Email)> Verifiers { get; private set; } = [];
    public IReadOnlyDictionary<Guid, string> UserNames { get; private set; } = new Dictionary<Guid, string>();

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        await LoadAsync(cancellationToken) ? Page() : NotFound();

    public async Task<IActionResult> OnPostStartReviewAsync(uint rowVersion, CancellationToken cancellationToken) =>
        await CompleteAsync(await workflow.StartReviewAsync(Operation(), ProjectVersionId, rowVersion, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostDecideAsync(InventoryWorkflowStatus decision, string? reviewComment, uint rowVersion, CancellationToken cancellationToken) =>
        await CompleteAsync(await workflow.ReviewAsync(Operation(), ProjectVersionId, decision, reviewComment, rowVersion, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostAddFindingAsync(
        string? severity, string? category, string? targetType, Guid? targetId, string? description, Guid? ownerUserId, DateOnly? dueDate,
        CancellationToken cancellationToken) =>
        await CompleteAsync(await workflow.AddFindingAsync(Operation(), ProjectVersionId,
            new ReviewFindingInput(severity, category, targetType, targetId, description, ownerUserId, dueDate), cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostRespondAsync(Guid findingId, string? response, uint rowVersion, CancellationToken cancellationToken) =>
        await CompleteAsync(await workflow.RespondToFindingAsync(Operation(), findingId, response, rowVersion, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostCloseFindingAsync(Guid findingId, bool accept, string? resolution, uint rowVersion, CancellationToken cancellationToken) =>
        await CompleteAsync(await workflow.CloseFindingAsync(Operation(), findingId, accept, resolution, rowVersion, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostRequestVerificationAsync(
        string? verificationOrganization, string? verifierQualification, string? engagementReference, string? scope, Guid verifierUserId,
        uint rowVersion, CancellationToken cancellationToken) =>
        await CompleteAsync(await workflow.RequestVerificationAsync(Operation(), ProjectVersionId,
            new VerificationRequest(verificationOrganization, verifierQualification, engagementReference, scope, verifierUserId), rowVersion, cancellationToken),
            cancellationToken);

    public async Task<IActionResult> OnPostStartVerificationAsync(uint rowVersion, CancellationToken cancellationToken) =>
        await CompleteAsync(await workflow.StartVerificationAsync(Operation(), ProjectVersionId, rowVersion, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostAddSampleAsync(
        string? targetType, Guid? targetId, string? reason, string? procedure, string? result, CancellationToken cancellationToken) =>
        await CompleteAsync(await workflow.AddSampleAsync(Operation(), ProjectVersionId,
            new VerificationSampleInput(targetType, targetId, reason, procedure, result), cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostRemoveSampleAsync(Guid sampleId, CancellationToken cancellationToken) =>
        await CompleteAsync(await workflow.RemoveSampleAsync(Operation(), ProjectVersionId, sampleId, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostConcludeAsync(
        InventoryWorkflowStatus decision, string? samplingPlan, string? checklistSummary, string? statement,
        uint rowVersion, CancellationToken cancellationToken) =>
        await CompleteAsync(await workflow.ConcludeVerificationAsync(Operation(), ProjectVersionId,
            new VerificationConclusion(decision, samplingPlan, checklistSummary, statement), rowVersion, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostPublishAsync(DateOnly validUntil, uint rowVersion, CancellationToken cancellationToken) =>
        await CompleteAsync(await workflow.PublishAsync(Operation(), ProjectVersionId, validUntil, rowVersion, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostExpireAsync(uint rowVersion, CancellationToken cancellationToken) =>
        await CompleteAsync(await workflow.ExpireAsync(Operation(), ProjectVersionId, rowVersion, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostRevokeAsync(string? reason, uint rowVersion, CancellationToken cancellationToken) =>
        await CompleteAsync(await workflow.RevokeAsync(Operation(), ProjectVersionId, reason, rowVersion, cancellationToken), cancellationToken);

    private OperationContext Operation() => new(
        User, Guid.TryParse(users.GetUserId(User), out var actorId) ? actorId : null,
        HttpContext.TraceIdentifier, AuditWriter.RequestSessionReference(HttpContext));

    private async Task<IActionResult> CompleteAsync(OperationResult result, CancellationToken cancellationToken)
    {
        switch (result.Status)
        {
            case OperationStatus.Succeeded:
                StatusMessage = result.Message;
                return RedirectToPage(new { projectVersionId = ProjectVersionId });
            case OperationStatus.Forbidden:
                return Forbid();
            case OperationStatus.NotFound:
                return NotFound();
            case OperationStatus.Invalid:
            case OperationStatus.Conflict:
                foreach (var detail in result.Details ?? [result.Status == OperationStatus.Conflict ? "此資料已被其他人變更，請重新載入後再操作。" : result.Message])
                {
                    ModelState.AddModelError(result.Key ?? "review", detail ?? string.Empty);
                }
                return await LoadAsync(cancellationToken) ? Page() : NotFound();
            default:
                return BadRequest();
        }
    }

    private async Task<bool> LoadAsync(CancellationToken cancellationToken)
    {
        if (!await IsAllowedAsync(OrganizationPermission.ViewInventory)) return false;
        var project = await db.InventoryProjectVersions.AsNoTracking().SingleOrDefaultAsync(item => item.Id == ProjectVersionId, cancellationToken);
        if (project is null) return false;
        Project = project;
        Status = Enum.Parse<InventoryWorkflowStatus>(project.WorkflowStatus);
        ProductName = await db.ProductVersions.AsNoTracking().Where(item => item.Id == project.ProductVersionId)
            .Select(item => item.NameZhTw).SingleAsync(cancellationToken);
        ActorId = Guid.TryParse(users.GetUserId(User), out var actor) ? actor : null;
        CanReview = await IsAllowedAsync(OrganizationPermission.ReviewInventory);
        CanVerify = await IsAllowedAsync(OrganizationPermission.VerifyInventory);
        CanEdit = await IsAllowedAsync(OrganizationPermission.EditInventory);
        CanManage = await IsAllowedAsync(OrganizationPermission.ManageOrganization);
        IsIndependent = await workflow.IsIndependentAsync(ActorId, project.Id, cancellationToken);
        // Derived states: a draft either fails readiness or is ready for review; nothing is written here.
        if (InventoryWorkflow.AllowsEditing(Status))
            ReadyForReview = (await readiness.BuildReportAsync(project.Id, [], cancellationToken)).CanSubmit;

        var cycles = await db.InventoryReviewCycles.AsNoTracking().Where(item => item.InventoryProjectVersionId == project.Id)
            .OrderBy(item => item.CycleNumber).ToArrayAsync(cancellationToken);
        var runIds = cycles.Where(item => item.CalculationRunId is not null).Select(item => item.CalculationRunId!.Value).Distinct().ToArray();
        var runs = await db.CalculationRuns.AsNoTracking().Where(item => runIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, item => item.ProductTotal, cancellationToken);
        var summaries = await db.CalculationStageSummaries.AsNoTracking().Where(item => runIds.Contains(item.CalculationRunId)).ToArrayAsync(cancellationToken);
        CalculationRunTotals? Totals(InventoryReviewCycleRecord cycle) => cycle.CalculationRunId is { } id && runs.TryGetValue(id, out var total)
            ? new(id, total, summaries.Where(item => item.CalculationRunId == id).ToDictionary(item => (LifecycleStage)item.LifecycleStage, item => item.Emissions))
            : null;
        Cycles = cycles.Select((cycle, index) =>
        {
            var current = Totals(cycle);
            var previous = index > 0 ? Totals(cycles[index - 1]) : null;
            return new CycleView(cycle, current?.ProductTotal,
                current is not null && previous is not null && previous.RunId != current.RunId ? CalculationRunDiff.Compare(previous, current) : null);
        }).ToArray();

        Findings = await db.InventoryReviewFindings.AsNoTracking().Where(item => item.InventoryProjectVersionId == project.Id)
            .OrderBy(item => item.CreatedAt).ToArrayAsync(cancellationToken);
        var verifications = await db.InventoryVerifications.AsNoTracking().Where(item => item.InventoryProjectVersionId == project.Id)
            .OrderByDescending(item => item.RequestedAt).ToArrayAsync(cancellationToken);
        Verification = verifications.FirstOrDefault();
        EarlierVerifications = verifications.Skip(1).ToArray();
        var verificationIds = verifications.Select(item => item.Id).ToArray();
        Samples = await db.InventoryVerificationSamples.AsNoTracking().Where(item => verificationIds.Contains(item.VerificationId) && item.RemovedAt == null)
            .OrderBy(item => item.CreatedAt).ToArrayAsync(cancellationToken);
        Members = (await (from membership in db.OrganizationMemberships.AsNoTracking()
                          join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
                          where membership.RevokedAt == null
                          orderby user.Email
                          select new { membership.UserId, user.Email }).ToArrayAsync(cancellationToken))
            .Select(item => (item.UserId, item.Email ?? item.UserId.ToString())).ToArray();
        Activities = (await db.ActivityData.AsNoTracking().Where(item => item.InventoryProjectVersionId == project.Id && item.RetiredAt == null)
            .OrderBy(item => item.LifecycleStage).ThenBy(item => item.Name).Select(item => new { item.Id, item.Name }).ToArrayAsync(cancellationToken))
            .Select(item => (item.Id, item.Name)).ToArray();
        var verifierRole = OrganizationRole.Verifier.ToString();
        Verifiers = (await (from membership in db.OrganizationMemberships.AsNoTracking()
                            join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
                            where membership.Role == verifierRole && membership.RevokedAt == null
                            orderby user.Email
                            select new { membership.UserId, user.Email }).ToArrayAsync(cancellationToken))
            .Select(item => (item.UserId, item.Email ?? item.UserId.ToString())).ToArray();
        var userIds = Findings.SelectMany(item => new[] { item.CreatedBy, item.OwnerUserId, item.RespondedBy, item.ResolvedBy })
            .Concat(cycles.SelectMany(item => new[] { item.SubmittedBy, item.DecidedBy }))
            .Concat(verifications.Select(item => (Guid?)item.VerifierUserId)).Where(id => id is not null).Select(id => id!.Value).Distinct().ToArray();
        UserNames = await db.Users.AsNoTracking().Where(item => userIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, item => item.Email ?? item.Id.ToString(), cancellationToken);
        return true;
    }

    private async Task<bool> IsAllowedAsync(OrganizationPermission permission) =>
        (await authorization.AuthorizeAsync(User, resource: null, new OrganizationPermissionRequirement(permission))).Succeeded;
}
