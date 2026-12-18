using CarbonFootprint.Application.Readiness;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Identity;
using CarbonFootprint.Infrastructure.Persistence;
using CarbonFootprint.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Web.Pages;

/// <summary>
/// Read-only project overview: where the inventory version stands, what blocks it and which actions the signed-in user may
/// take next, each linked to the page that performs it. The last opened project is remembered per user in a cookie.
/// </summary>
[Authorize]
public sealed class OverviewModel(
    CarbonFootprintDbContext db, IInventoryReadiness readiness, IAuthorizationService authorization, UserManager<ApplicationUser> users) : PageModel
{
    public const string LastProjectCookie = "cb-last-project";

    public sealed record StageRow(LifecycleStage Stage, bool? IsApplicable, int Activities, int WithEvidence);
    public sealed record NextAction(string Label, string Page, string? Section, bool RequiresMfa, string? Blocker);

    [BindProperty(SupportsGet = true)] public Guid? ProjectVersionId { get; set; }

    public InventoryProjectVersionRecord Project { get; private set; } = null!;
    public InventoryWorkflowStatus Status { get; private set; }
    public string ProductName { get; private set; } = string.Empty;
    public bool Resumed { get; private set; }
    public IReadOnlyList<StageRow> Stages { get; private set; } = [];
    public CalculationRunRecord? LatestRun { get; private set; }
    public string? RunIssue { get; private set; }
    public ReadinessReport? Readiness { get; private set; }
    public IReadOnlyList<InventoryReviewFindingRecord> OpenFindings { get; private set; } = [];
    public IReadOnlyList<ChangeImpactRow> Impacts { get; private set; } = [];
    public IReadOnlyList<NextAction> Actions { get; private set; } = [];
    public IReadOnlyList<(Guid Id, string Label)> Recent { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!await IsAllowedAsync(OrganizationPermission.ViewInventory)) return Forbid();
        var userId = users.GetUserId(User);
        if (ProjectVersionId is null && Request.Cookies[LastProjectCookie]?.Split(':') is [var owner, var saved]
            && owner == userId && Guid.TryParse(saved, out var savedId))
        {
            ProjectVersionId = savedId;
            Resumed = true;
        }
        Recent = (await (from item in db.InventoryProjectVersions.AsNoTracking()
                         join product in db.ProductVersions.AsNoTracking() on item.ProductVersionId equals product.Id
                         orderby item.CreatedAt descending
                         select new { item.Id, product.NameZhTw, item.VersionNumber, item.WorkflowStatus }).Take(30).ToArrayAsync(cancellationToken))
            .Select(item => (item.Id, $"{item.NameZhTw} 第 {item.VersionNumber} 版（{CarbonFootprint.Application.Exports.InventoryDisplayNames.WorkflowStatus(Enum.Parse<InventoryWorkflowStatus>(item.WorkflowStatus))}）")).ToArray();

        // Query filters scope this to the current organization; a stale or foreign cookie simply finds nothing.
        var project = ProjectVersionId is { } id
            ? await db.InventoryProjectVersions.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken)
            : null;
        if (project is null)
        {
            if (Resumed) Response.Cookies.Delete(LastProjectCookie);
            ProjectVersionId = null;
            return Page();
        }
        Response.Cookies.Append(LastProjectCookie, $"{userId}:{project.Id}", new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Lax,
            IsEssential = true,
            MaxAge = TimeSpan.FromDays(30)
        });

        Project = project;
        Status = Enum.Parse<InventoryWorkflowStatus>(project.WorkflowStatus);
        ProductName = await db.ProductVersions.AsNoTracking().Where(item => item.Id == project.ProductVersionId)
            .Select(item => item.NameZhTw).SingleAsync(cancellationToken);

        var declarations = await db.LifecycleStageDeclarations.AsNoTracking().Where(item => item.InventoryProjectVersionId == project.Id)
            .ToDictionaryAsync(item => item.LifecycleStage, item => item.IsApplicable, cancellationToken);
        var activities = await db.ActivityData.AsNoTracking().Where(item => item.InventoryProjectVersionId == project.Id && item.RetiredAt == null)
            .GroupBy(item => item.LifecycleStage)
            .Select(group => new { Stage = group.Key, Count = group.Count(), WithEvidence = group.Count(item => item.EvidenceSha256 != null) })
            .ToDictionaryAsync(item => item.Stage, cancellationToken);
        Stages = Enum.GetValues<LifecycleStage>().Select(stage => new StageRow(stage,
            declarations.TryGetValue((int)stage, out var applicable) ? applicable : null,
            activities.GetValueOrDefault((int)stage)?.Count ?? 0, activities.GetValueOrDefault((int)stage)?.WithEvidence ?? 0)).ToArray();

        LatestRun = await db.CalculationRuns.AsNoTracking().Where(item => item.ProjectVersionId == project.Id)
            .OrderByDescending(item => item.CreatedAt).FirstOrDefaultAsync(cancellationToken);
        if (InventoryWorkflow.AllowsEditing(Status))
        {
            var assessment = await readiness.AssessAsync(project.Id, [], cancellationToken);
            Readiness = assessment.Report;
            RunIssue = assessment.CurrentRunError;
        }
        OpenFindings = (await db.InventoryReviewFindings.AsNoTracking().Where(item => item.InventoryProjectVersionId == project.Id)
            .OrderBy(item => item.CreatedAt).ToArrayAsync(cancellationToken)).Where(item => ReviewFindingCodes.IsOpen(item.Status)).ToArray();
        Impacts = (await ChangeImpactQuery.ListAsync(db, cancellationToken)).Where(item => item.ProjectVersionId == project.Id).ToArray();
        Actions = await NextActionsAsync();
        return Page();
    }

    /// <summary>Workflow transitions from the current state that this user's role allows, with what still blocks them.</summary>
    private async Task<IReadOnlyList<NextAction>> NextActionsAsync()
    {
        var actions = new List<NextAction>();
        if (InventoryWorkflow.AllowsEditing(Status) && await IsAllowedAsync(OrganizationPermission.EditInventory))
        {
            actions.Add(new("補齊活動與佐證", "/Workspace", "lifecycle", false, null));
            actions.Add(new("批次匯入活動", "/Import", null, false, null));
        }
        foreach (var transition in InventoryWorkflow.Transitions.Where(item => item.From == Status))
        {
            if (!await IsAllowedAsync(transition.Permission)) continue;
            var blocker = transition.To switch
            {
                InventoryWorkflowStatus.Submitted or InventoryWorkflowStatus.Resubmitted when Readiness is { CanSubmit: false } =>
                    $"提交前檢查尚有 {Readiness.BlockingCount} 項阻擋、{Readiness.UnacknowledgedExplanations.Count} 項待說明",
                InventoryWorkflowStatus.Submitted or InventoryWorkflowStatus.Resubmitted when RunIssue is not null => RunIssue,
                InventoryWorkflowStatus.Approved or InventoryWorkflowStatus.Verified when OpenFindings.Count > 0 => $"尚有 {OpenFindings.Count} 項未結案的發現",
                _ => null
            };
            var isSubmit = transition.To is InventoryWorkflowStatus.Submitted or InventoryWorkflowStatus.Resubmitted;
            actions.Add(new($"轉為「{CarbonFootprint.Application.Exports.InventoryDisplayNames.WorkflowStatus(transition.To)}」", isSubmit ? "/Workspace" : "/Review", isSubmit ? "calculation" : null, transition.RequiresMfa, blocker));
        }
        if (LatestRun is not null && await IsAllowedAsync(OrganizationPermission.ViewInventory))
            actions.Add(new("下載報表與查驗封存包", "/Reports", null, false, null));
        return actions;
    }

    /// <summary>Deep link to where a readiness finding is fixed.</summary>
    public object FindingRoute(ReadinessFinding finding) => finding.EntityType switch
    {
        "ActivityData" => new { section = "lifecycle", stage = finding.Stage is { } s ? WorkspaceModel.StageSlug(s) : null, projectVersionId = Project.Id, activityId = finding.EntityKey },
        "LifecycleStage" => new { section = "lifecycle", stage = finding.Stage is { } s ? WorkspaceModel.StageSlug(s) : null, projectVersionId = Project.Id },
        "CalculationRun" => new { section = "calculation", projectVersionId = Project.Id },
        _ => (object)new { section = "inventory", projectVersionId = Project.Id }
    };

    private async Task<bool> IsAllowedAsync(OrganizationPermission permission) =>
        (await authorization.AuthorizeAsync(User, null, new OrganizationPermissionRequirement(permission))).Succeeded;
}
