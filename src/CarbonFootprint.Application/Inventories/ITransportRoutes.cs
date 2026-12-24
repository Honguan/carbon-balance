using CarbonFootprint.Application.Operations;

namespace CarbonFootprint.Application.Inventories;

/// <param name="ChainName">Name of the chain to create; it must not exist in the inventory yet.</param>
/// <param name="AllocationFactor">Applied to every created leg.</param>
public sealed record RouteApplication(
    Guid TemplateId, Guid InventoryProjectVersionId, string? ChainName, decimal? WeightKg, decimal? AllocationFactor, string? SourceReference);

/// <summary>
/// Reusable transport routes. A template holds a copy of a chain's legs, distances and factors; applying it adds new activities
/// under the same rules as manual entry and never changes existing ones.
/// </summary>
public interface ITransportRoutes
{
    /// <summary>Saves the inventory's chain as a template; cargo weight, allocation and source reference are left out.</summary>
    Task<OperationResult> SaveTemplateAsync(
        OperationContext context, Guid projectVersionId, string? chainName, string? templateName, CancellationToken cancellationToken);

    /// <summary>Creates one activity per leg; either all legs are created or none.</summary>
    Task<OperationResult> ApplyTemplateAsync(OperationContext context, RouteApplication application, CancellationToken cancellationToken);

    /// <summary>Withdraws a template from selection; activities created from it stay.</summary>
    Task<OperationResult> RetireTemplateAsync(OperationContext context, Guid templateId, CancellationToken cancellationToken);
}
