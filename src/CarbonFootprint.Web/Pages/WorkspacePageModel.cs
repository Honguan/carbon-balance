using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Infrastructure.Identity;
using CarbonFootprint.Infrastructure.Persistence;
using CarbonFootprint.Web.Security;
using CarbonFootprint.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Web.Pages;

/// <summary>Request services every workspace page needs, whatever feature it owns.</summary>
public sealed record WorkspaceShell(
    CarbonFootprintDbContext Db,
    IOrganizationScope OrganizationScope,
    UserManager<ApplicationUser> Users,
    IAuthorizationService Authorization);

/// <summary>
/// Shared frame of the workspace pages: organization context, project picker, permissions and the mapping of
/// operation results to HTTP. Each feature page owns its handlers and loads its own data.
/// </summary>
[Authorize]
public abstract class WorkspacePageModel(WorkspaceShell shell, string section) : PageModel
{
    protected CarbonFootprintDbContext Db => shell.Db;
    protected UserManager<ApplicationUser> Users => shell.Users;

    public string Section { get; protected set; } = section;

    [BindProperty(SupportsGet = true)]
    public string? Stage { get; set; }

    [BindProperty(SupportsGet = true)]
    public Guid? ProjectVersionId { get; set; }

    /// <summary>Product name filter of the project picker.</summary>
    [BindProperty(SupportsGet = true)]
    public string? ProjectQuery { get; set; }

    [TempData]
    public string? StatusMessage { get; set; }

    public Guid? OrganizationId => shell.OrganizationScope.OrganizationId;
    public string OrganizationName { get; private set; } = string.Empty;
    public bool CanManageOrganization { get; private set; }
    public bool CanEditData { get; private set; }
    public bool CanEditInventory { get; private set; }
    public bool HasVerifiedMfa { get; private set; }

    public IReadOnlyList<InventoryProjectVersionRecord> InventoryProjects { get; private set; } = [];
    public int InventoryProjectTotal { get; private set; }

    /// <summary>All versions on pages that list products; otherwise only those the project picker names.</summary>
    public IReadOnlyList<ProductVersionRecord> ProductVersions { get; private set; } = [];

    public InventoryProjectVersionRecord? SelectedProject => InventoryProjects.FirstOrDefault(item => item.Id == ProjectVersionId);

    protected virtual bool ListsAllProducts => false;

    protected bool IsSelectedProjectEditable => SelectedProject is { } project
        && InventoryWorkflow.AllowsEditing(Enum.Parse<InventoryWorkflowStatus>(project.WorkflowStatus));

    public static string StageSlug(LifecycleStage stage) => stage switch
    {
        LifecycleStage.Manufacturing => "manufacturing",
        LifecycleStage.Distribution => "distribution",
        LifecycleStage.Use => "use",
        LifecycleStage.EndOfLife => "end-of-life",
        _ => "raw-material"
    };

    public string InventoryLabel(InventoryProjectVersionRecord inventory) =>
        $"{ProductVersions.FirstOrDefault(item => item.Id == inventory.ProductVersionId)?.NameZhTw ?? "產品"} · 第 {inventory.VersionNumber} 版 · {inventory.PeriodStart:yyyy-MM-dd}～{inventory.PeriodEnd:yyyy-MM-dd}";

    public virtual async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        var requestedProjectId = ProjectVersionId;
        await LoadAsync(cancellationToken);
        return requestedProjectId.HasValue && InventoryProjects.All(project => project.Id != requestedProjectId)
            ? NotFound()
            : Page();
    }

    protected abstract Task LoadSectionAsync(CancellationToken cancellationToken);

    protected async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (!OrganizationId.HasValue)
        {
            return;
        }

        OrganizationName = await Db.Organizations.AsNoTracking()
            .Select(item => item.Name).SingleAsync(cancellationToken);
        HasVerifiedMfa = await IsMfaEnabledAsync();
        CanEditData = await IsAllowedAsync(OrganizationPermission.EditInventory);
        CanManageOrganization = await IsAllowedAsync(OrganizationPermission.ManageOrganization);

        var picker = await new WorkspaceQueries(Db).ListProjectsAsync(ProjectVersionId, ProjectQuery, cancellationToken);
        InventoryProjectTotal = picker.Total;
        InventoryProjects = picker.Projects;
        if (SelectedProject is null)
        {
            ProjectVersionId = InventoryProjects.FirstOrDefault()?.Id;
        }
        CanEditInventory = CanEditData && IsSelectedProjectEditable;

        var products = Db.ProductVersions.AsNoTracking();
        if (!ListsAllProducts)
        {
            var listedProductIds = InventoryProjects.Select(item => item.ProductVersionId).Distinct().ToArray();
            products = products.Where(item => listedProductIds.Contains(item.Id));
        }
        ProductVersions = await products.OrderBy(item => item.NameZhTw).ToArrayAsync(cancellationToken);

        await LoadSectionAsync(cancellationToken);
    }

    protected async Task<bool> IsAllowedAsync(OrganizationPermission permission) =>
        (await shell.Authorization.AuthorizeAsync(User, resource: null, new OrganizationPermissionRequirement(permission))).Succeeded;

    protected async Task<bool> IsMfaEnabledAsync() =>
        (await shell.Authorization.AuthorizeAsync(User, resource: null, new MfaEnabledRequirement())).Succeeded;

    protected OperationContext Operation() => new(
        User,
        Guid.TryParse(Users.GetUserId(User), out var actorId) ? actorId : null,
        HttpContext.TraceIdentifier,
        AuditWriter.RequestSessionReference(HttpContext));

    protected async Task<IActionResult> CompleteAsync(
        OperationResult result, CancellationToken cancellationToken, Guid? projectVersionId = null)
    {
        switch (result.Status)
        {
            case OperationStatus.Succeeded:
                if (!string.IsNullOrEmpty(result.Message))
                {
                    StatusMessage = result.Message;
                }
                return RedirectToPage(new { section = Section, stage = Stage, projectVersionId = result.ProjectVersionId ?? projectVersionId ?? ProjectVersionId });
            case OperationStatus.Forbidden:
                return Forbid();
            case OperationStatus.NotFound:
                return NotFound();
            case OperationStatus.Invalid:
                foreach (var detail in result.Details ?? [result.Message])
                {
                    ModelState.AddModelError(result.Key, detail);
                }
                await LoadAsync(cancellationToken);
                return Page();
            case OperationStatus.Conflict:
                Db.ChangeTracker.Clear();
                ModelState.AddModelError("concurrency", "此資料已被其他人變更，您的操作未套用。請重新載入並核對最新內容後再試。");
                Response.StatusCode = StatusCodes.Status409Conflict;
                await LoadAsync(cancellationToken);
                return Page();
            default:
                return BadRequest();
        }
    }
}
