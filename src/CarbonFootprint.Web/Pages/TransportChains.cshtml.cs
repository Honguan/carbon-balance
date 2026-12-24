using System.Text.Json;
using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Domain.Modules.Transport;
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

/// <summary>The current draft's transport chains (ordered legs, their assumptions and emissions) and the reusable route templates.</summary>
[Authorize]
public sealed class TransportChainsModel(
    CarbonFootprintDbContext db, ITransportRoutes routes, IAuthorizationService authorization, UserManager<ApplicationUser> users) : PageModel
{
    public sealed record LegView(ActivityDataRecord Activity, TransportLeg Leg, string FactorName, decimal FactorValue, decimal Emissions);
    public sealed record ChainView(string Name, IReadOnlyList<LegView> Legs, decimal Total, IReadOnlyList<int> MissingSequences);

    [BindProperty(SupportsGet = true)] public Guid ProjectVersionId { get; set; }
    public IReadOnlyList<ChainView> Chains { get; private set; } = [];
    public int UnchainedTransportActivities { get; private set; }
    public IReadOnlyList<(TransportRouteTemplateRecord Template, IReadOnlyList<ActivityInput> Legs)> Templates { get; private set; } = [];
    public bool CanEdit { get; private set; }
    [TempData] public string? StatusMessage { get; set; }

    public async Task<IActionResult> OnPostSaveTemplateAsync(string? chainName, string? templateName, CancellationToken cancellationToken) =>
        await CompleteAsync(await routes.SaveTemplateAsync(Operation(), ProjectVersionId, chainName, templateName, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostApplyTemplateAsync(
        Guid templateId, string? newChainName, decimal? weightKg, decimal? allocationFactor, string? sourceReference, CancellationToken cancellationToken) =>
        await CompleteAsync(await routes.ApplyTemplateAsync(Operation(),
            new RouteApplication(templateId, ProjectVersionId, newChainName, weightKg, allocationFactor, sourceReference), cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostRetireTemplateAsync(Guid templateId, CancellationToken cancellationToken) =>
        await CompleteAsync(await routes.RetireTemplateAsync(Operation(), templateId, cancellationToken), cancellationToken);

    private async Task<IActionResult> CompleteAsync(OperationResult result, CancellationToken cancellationToken)
    {
        switch (result.Status)
        {
            case OperationStatus.Succeeded:
                StatusMessage = result.Message;
                return RedirectToPage(new { ProjectVersionId });
            case OperationStatus.Forbidden:
                return Forbid();
            case OperationStatus.NotFound:
                return NotFound();
            default:
                foreach (var detail in result.Details ?? [result.Message ?? string.Empty]) ModelState.AddModelError("route", detail);
                return await OnGetAsync(cancellationToken);
        }
    }

    private OperationContext Operation() => new(
        User, Guid.TryParse(users.GetUserId(User), out var actorId) ? actorId : null,
        HttpContext.TraceIdentifier, AuditWriter.RequestSessionReference(HttpContext));

    private async Task<bool> IsAllowedAsync(OrganizationPermission permission) =>
        (await authorization.AuthorizeAsync(User, null, new OrganizationPermissionRequirement(permission))).Succeeded;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!await IsAllowedAsync(OrganizationPermission.ViewInventory)) return Forbid();
        var status = await db.InventoryProjectVersions.Where(item => item.Id == ProjectVersionId).Select(item => item.WorkflowStatus).SingleOrDefaultAsync(cancellationToken);
        if (status is null) return NotFound();
        CanEdit = InventoryWorkflow.AllowsEditing(Enum.Parse<InventoryWorkflowStatus>(status)) && await IsAllowedAsync(OrganizationPermission.EditInventory);
        Templates = (await db.TransportRouteTemplates.AsNoTracking().Where(item => item.RetiredAt == null).OrderBy(item => item.Name).ToArrayAsync(cancellationToken))
            .Select(item => (item, TransportRouteService.ReadLegs(item))).ToArray();
        var activities = await db.ActivityData.AsNoTracking()
            .Where(item => item.InventoryProjectVersionId == ProjectVersionId && item.RetiredAt == null).ToArrayAsync(cancellationToken);
        var factorIds = activities.Select(item => item.FactorVersionId).Distinct().ToArray();
        var factors = await db.EmissionFactorVersions.AsNoTracking().Where(item => factorIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        UnchainedTransportActivities = activities.Count(item => item.TransportLegJson is null
            && ActivityAmountFormula.IsTransport(Enum.Parse<ActivityDataKind>(item.ActivityKind)));
        Chains = activities.Where(item => item.TransportLegJson is not null)
            .Select(item =>
            {
                var factor = factors[item.FactorVersionId];
                return new LegView(item, JsonSerializer.Deserialize<TransportLeg>(item.TransportLegJson!)!, factor.Name, factor.Value,
                    ActivityEmissionFormula.Calculate(item.CanonicalValue, factor.Value, item.AllocationFactor));
            })
            .GroupBy(item => item.Leg.ChainName, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group =>
            {
                var legs = group.OrderBy(item => item.Leg.Sequence).ToArray();
                var max = Math.Min(legs[^1].Leg.Sequence, TransportLeg.MaxSequence);
                return new ChainView(group.Key, legs, legs.Sum(item => item.Emissions),
                    Enumerable.Range(1, max).Except(legs.Select(item => item.Leg.Sequence)).ToArray());
            }).ToArray();
        return Page();
    }
}
