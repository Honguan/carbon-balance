using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Allocation;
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

/// <summary>Allocation pools for shared resources; all writes go through <see cref="IAllocationPools"/>.</summary>
[Authorize]
public sealed class AllocationModel(
    CarbonFootprintDbContext db, IAllocationPools pools, IAuthorizationService authorization, UserManager<ApplicationUser> users) : PageModel
{
    public const int ProductRows = 6;

    public sealed record PoolView(AllocationPoolRecord Pool, IReadOnlyList<(string Product, decimal Basis, decimal Share)> Shares);

    [TempData] public string? StatusMessage { get; set; }
    public IReadOnlyList<PoolView> Pools { get; private set; } = [];
    public IReadOnlyList<(Guid Id, string Name)> Products { get; private set; } = [];
    public IReadOnlyList<FacilityRecord> Facilities { get; private set; } = [];
    public bool CanEdit { get; private set; }
    public bool CanApprove { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        await LoadAsync(cancellationToken) ? Page() : Forbid();

    public async Task<IActionResult> OnPostCreateAsync(
        string? name, string? processDescription, Guid? facilityId, DateOnly periodStart, DateOnly periodEnd, AllocationMethod method,
        string? basisUnitCode, string? currency, string? valuationPeriod, string? evidenceReference, string? calculationBasis,
        Guid?[] productVersionId, decimal?[] basisValue, Guid? supersedesPoolId, CancellationToken cancellationToken)
    {
        var bases = productVersionId.Select((id, index) => (id, value: index < basisValue.Length ? basisValue[index] : null))
            .Where(item => item.id is not null).Select(item => new AllocationBasis(item.id!.Value, item.value ?? -1m)).ToArray();
        return await CompleteAsync(await pools.CreateDraftAsync(Operation(), new AllocationPoolInput(
            name, processDescription, facilityId, periodStart, periodEnd,
            new AllocationPoolDefinition(method, basisUnitCode ?? string.Empty, currency, valuationPeriod, evidenceReference, calculationBasis),
            bases, supersedesPoolId), cancellationToken), cancellationToken);
    }

    public async Task<IActionResult> OnPostApproveAsync(Guid poolId, uint rowVersion, CancellationToken cancellationToken) =>
        await CompleteAsync(await pools.ApproveAsync(Operation(), poolId, rowVersion, cancellationToken), cancellationToken);

    private async Task<IActionResult> CompleteAsync(OperationResult result, CancellationToken cancellationToken)
    {
        switch (result.Status)
        {
            case OperationStatus.Succeeded:
                StatusMessage = result.Message;
                return RedirectToPage();
            case OperationStatus.Forbidden:
                return Forbid();
            case OperationStatus.NotFound:
                return NotFound();
            default:
                foreach (var detail in result.Details ?? [result.Status == OperationStatus.Conflict ? "此資料已被其他人變更，請重新載入後再操作。" : result.Message])
                    ModelState.AddModelError("allocation", detail ?? string.Empty);
                return await LoadAsync(cancellationToken) ? Page() : Forbid();
        }
    }

    private async Task<bool> LoadAsync(CancellationToken cancellationToken)
    {
        if (!await IsAllowedAsync(OrganizationPermission.ViewInventory)) return false;
        CanEdit = await IsAllowedAsync(OrganizationPermission.EditInventory);
        CanApprove = await IsAllowedAsync(OrganizationPermission.ReviewInventory);
        Products = (await db.ProductVersions.AsNoTracking().OrderBy(item => item.NameZhTw).ThenBy(item => item.VersionNumber)
            .Select(item => new { item.Id, item.NameZhTw, item.VersionNumber }).ToArrayAsync(cancellationToken))
            .Select(item => (item.Id, $"{item.NameZhTw} 第 {item.VersionNumber} 版")).ToArray();
        Facilities = await db.Facilities.AsNoTracking().OrderBy(item => item.Code).ToArrayAsync(cancellationToken);
        var names = Products.ToDictionary(item => item.Id, item => item.Name);
        var records = await db.AllocationPools.AsNoTracking().OrderBy(item => item.Name).ThenByDescending(item => item.VersionNumber)
            .Take(200).ToArrayAsync(cancellationToken);
        var ids = records.Select(item => item.Id).ToArray();
        var shares = (await db.AllocationPoolShares.AsNoTracking().Where(item => ids.Contains(item.AllocationPoolId)).ToArrayAsync(cancellationToken))
            .ToLookup(item => item.AllocationPoolId);
        Pools = records.Select(pool => new PoolView(pool, shares[pool.Id]
            .Select(share => (names.GetValueOrDefault(share.ProductVersionId, share.ProductVersionId.ToString()), share.BasisValue, share.Share))
            .ToArray())).ToArray();
        return true;
    }

    private OperationContext Operation() => new(
        User, Guid.TryParse(users.GetUserId(User), out var actorId) ? actorId : null,
        HttpContext.TraceIdentifier, AuditWriter.RequestSessionReference(HttpContext));

    private async Task<bool> IsAllowedAsync(OrganizationPermission permission) =>
        (await authorization.AuthorizeAsync(User, null, new OrganizationPermissionRequirement(permission))).Succeeded;
}
