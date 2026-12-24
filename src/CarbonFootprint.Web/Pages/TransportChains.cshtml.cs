using System.Text.Json;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Domain.Modules.Transport;
using CarbonFootprint.Infrastructure.Persistence;
using CarbonFootprint.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Web.Pages;

/// <summary>Read-only view of the current draft's transport chains: ordered legs, their assumptions and emissions.</summary>
[Authorize]
public sealed class TransportChainsModel(CarbonFootprintDbContext db, IAuthorizationService authorization) : PageModel
{
    public sealed record LegView(ActivityDataRecord Activity, TransportLeg Leg, string FactorName, decimal FactorValue, decimal Emissions);
    public sealed record ChainView(string Name, IReadOnlyList<LegView> Legs, decimal Total, IReadOnlyList<int> MissingSequences);

    [BindProperty(SupportsGet = true)] public Guid ProjectVersionId { get; set; }
    public IReadOnlyList<ChainView> Chains { get; private set; } = [];
    public int UnchainedTransportActivities { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!(await authorization.AuthorizeAsync(User, null, new OrganizationPermissionRequirement(OrganizationPermission.ViewInventory))).Succeeded)
            return Forbid();
        if (!await db.InventoryProjectVersions.AnyAsync(item => item.Id == ProjectVersionId, cancellationToken)) return NotFound();
        var activities = await db.ActivityData.AsNoTracking()
            .Where(item => item.InventoryProjectVersionId == ProjectVersionId && item.RetiredAt == null).ToArrayAsync(cancellationToken);
        var factorIds = activities.Select(item => item.FactorVersionId).Distinct().ToArray();
        var factors = await db.EmissionFactorVersions.AsNoTracking().Where(item => factorIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        UnchainedTransportActivities = activities.Count(item => item.TransportLegJson is null
            && ActivityAmountFormula.IsTransport(Enum.Parse<Domain.Modules.Inventories.ActivityDataKind>(item.ActivityKind)));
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
