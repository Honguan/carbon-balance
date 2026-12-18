using CarbonFootprint.Application.Factors;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Factors;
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

/// <summary>Global official factors with this organization's settings, and the active projects affected by factor changes.</summary>
[Authorize]
public sealed class FactorCatalogueModel(
    CarbonFootprintDbContext db, IFactorCatalogueSettings settings, IAuthorizationService authorization, UserManager<ApplicationUser> users) : PageModel
{
    private const int PageSize = 50;

    public sealed record Row(EmissionFactorVersionRecord Latest, OrganizationFactorSettingRecord? Setting);

    [TempData] public string? StatusMessage { get; set; }
    [BindProperty(SupportsGet = true)] public string? Search { get; set; }
    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public int Total { get; private set; }
    public IReadOnlyList<(Guid FactorId, string Name)> OwnFactors { get; private set; } = [];
    public IReadOnlyList<ChangeImpactRow> Impacts { get; private set; } = [];
    public bool CanManage { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        await LoadAsync(cancellationToken) ? Page() : Forbid();

    public async Task<IActionResult> OnPostSaveAsync(
        Guid factorId, bool hidden, string? alias, ActivityDataKind[] allowedKinds, Guid? overrideFactorId, uint? rowVersion,
        CancellationToken cancellationToken)
    {
        var result = await settings.SaveAsync(new OperationContext(
                User, Guid.TryParse(users.GetUserId(User), out var actorId) ? actorId : null,
                HttpContext.TraceIdentifier, AuditWriter.RequestSessionReference(HttpContext)),
            new FactorCatalogueSettingInput(factorId, hidden, alias, allowedKinds, overrideFactorId), rowVersion, cancellationToken);
        switch (result.Status)
        {
            case OperationStatus.Succeeded:
                StatusMessage = result.Message;
                return RedirectToPage(new { Search });
            case OperationStatus.Forbidden:
                return Forbid();
            case OperationStatus.NotFound:
                return NotFound();
            default:
                ModelState.AddModelError("factorSetting", result.Status == OperationStatus.Conflict
                    ? "此設定已被其他人變更，請重新載入後再操作。" : result.Message ?? string.Empty);
                return await LoadAsync(cancellationToken) ? Page() : Forbid();
        }
    }

    private async Task<bool> LoadAsync(CancellationToken cancellationToken)
    {
        if (!await IsAllowedAsync(OrganizationPermission.ViewInventory)) return false;
        CanManage = await IsAllowedAsync(OrganizationPermission.ManageFactors);
        var global = db.EmissionFactorVersions.AsNoTracking().Where(item => item.OrganizationId == null);
        if (!string.IsNullOrWhiteSpace(Search))
        {
            var pattern = "%" + Search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            global = global.Where(item => EF.Functions.ILike(item.Name, pattern, "\\") || EF.Functions.ILike(item.DenominatorUnitCode, pattern, "\\"));
        }
        var latest = global.Where(item => !global.Any(newer => newer.FactorId == item.FactorId && newer.VersionNumber > item.VersionNumber));
        Total = await latest.CountAsync(cancellationToken);
        var factors = await latest.OrderBy(item => item.Name).ThenBy(item => item.Id).Take(PageSize).ToArrayAsync(cancellationToken);
        var factorIds = factors.Select(item => item.FactorId).ToArray();
        var saved = await db.OrganizationFactorSettings.AsNoTracking().Where(item => factorIds.Contains(item.FactorId))
            .ToDictionaryAsync(item => item.FactorId, cancellationToken);
        Rows = factors.Select(item => new Row(item, saved.GetValueOrDefault(item.FactorId))).ToArray();
        OwnFactors = (await db.EmissionFactorVersions.AsNoTracking()
                .Where(item => item.OrganizationId != null && item.PublicationStatus == FactorPublicationStatus.Published.ToString())
                .OrderBy(item => item.Name).Select(item => new { item.FactorId, item.Name, item.DenominatorUnitCode }).Take(500).ToArrayAsync(cancellationToken))
            .Select(item => (item.FactorId, $"{item.Name}（/{item.DenominatorUnitCode}）")).ToArray();
        Impacts = (await ChangeImpactQuery.ListAsync(db, cancellationToken))
            .Where(item => item.Reason is ChangeImpactReason.FactorWithdrawn or ChangeImpactReason.FactorSuperseded).ToArray();
        return true;
    }

    private async Task<bool> IsAllowedAsync(OrganizationPermission permission) =>
        (await authorization.AuthorizeAsync(User, null, new OrganizationPermissionRequirement(permission))).Succeeded;
}
