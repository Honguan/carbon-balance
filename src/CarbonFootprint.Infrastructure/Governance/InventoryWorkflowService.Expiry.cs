using System.Security.Claims;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Infrastructure.Governance;

/// <param name="SkippedVersionIds">Versions left untouched because someone else changed them during the run.</param>
public sealed record InventoryExpiryResult(int ExpiredCount, IReadOnlyList<Guid> SkippedVersionIds);

/// <summary>Cross-organization expiry behind the <c>--expire-inventories</c> command; never called by a web request.</summary>
public sealed partial class InventoryWorkflowService
{
    /// <summary>
    /// Expires every published version past its validity. Only the lookup spans organizations; each version is then
    /// changed and audited in its own transaction, inside its own organization's scope.
    /// </summary>
    public static async Task<InventoryExpiryResult> ExpireOverdueAsync(
        DbContextOptions<CarbonFootprintDbContext> options, string correlationId, CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var transition = InventoryWorkflow.Find(InventoryWorkflowStatus.Published, InventoryWorkflowStatus.Expired)!;
        var from = transition.From.ToString();
        await using var lookup = new CarbonFootprintDbContext(options, new UnscopedOrganizationScope());
        var published = await lookup.InventoryProjectVersions.IgnoreQueryFilters()
            .Where(item => item.WorkflowStatus == from).OrderBy(item => item.Id)
            .Select(item => new { item.Id, item.OrganizationId, item.ValidUntil }).ToArrayAsync(cancellationToken);

        var context = new OperationContext(new ClaimsPrincipal(), ActorId: null, correlationId, SessionReference: null);
        var expired = 0;
        var skipped = new List<Guid>();
        foreach (var candidate in published.Where(item => InventoryWorkflow.IsPastValidity(item.ValidUntil, today)))
        {
            await using var db = new CarbonFootprintDbContext(options, new ExplicitOrganizationScope(candidate.OrganizationId));
            var project = await db.InventoryProjectVersions
                .SingleOrDefaultAsync(item => item.Id == candidate.Id && item.WorkflowStatus == from, cancellationToken);
            if (project is null)
            {
                skipped.Add(candidate.Id);
                continue;
            }

            project.WorkflowStatus = transition.To.ToString();
            OperationAudit.AppendTracked(db, context, candidate.OrganizationId, transition.Action, ResourceType, project.Id,
                reason: "System expiry command: validity end date has passed",
                metadata: new Dictionary<string, object?> { ["initiator"] = "system", ["validUntil"] = project.ValidUntil });
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                expired++;
            }
            catch (DbUpdateConcurrencyException)
            {
                await OperationAudit.RecordStaleRejectionAsync(
                    db, context, candidate.OrganizationId, "ExpireOverdueInventories", ResourceType, candidate.Id, cancellationToken);
                skipped.Add(candidate.Id);
            }
        }
        return new InventoryExpiryResult(expired, skipped);
    }

    private sealed record ExplicitOrganizationScope(Guid Value) : IOrganizationScope
    {
        public Guid? OrganizationId => Value;
    }
}
