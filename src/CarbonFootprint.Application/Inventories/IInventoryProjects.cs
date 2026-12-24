using CarbonFootprint.Application.Operations;

namespace CarbonFootprint.Application.Inventories;

public sealed record InventoryInput(
    Guid ProductVersionId,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    string? FunctionalUnit,
    string? DeclaredUnit,
    string? SystemBoundary,
    string? AllocationMethod,
    string? AllocationReason,
    string? Exclusions,
    string? Assumptions,
    string? EstimationReason,
    Guid PcrVersionId);

/// <summary>The wanted applicability of one stage declaration, as last seen at <paramref name="RowVersion"/>.</summary>
public sealed record StageApplicabilityInput(Guid Id, bool IsApplicable, string? Reason, uint RowVersion);

/// <summary>Inventory project versions, their free-text declarations and lifecycle stage declarations.</summary>
public interface IInventoryProjects
{
    /// <summary>Creates the next inventory version of a product, bound to a PCR, with stage declarations defaulted from that PCR.</summary>
    Task<OperationResult> CreateAsync(OperationContext context, InventoryInput input, CancellationToken cancellationToken);

    /// <summary>Replaces the exclusions, assumptions and estimation reason of an editable inventory version.</summary>
    Task<OperationResult> UpdateDeclarationsAsync(
        OperationContext context, Guid projectVersionId, string? exclusions, string? assumptions, string? estimationReason,
        uint rowVersion, CancellationToken cancellationToken);

    /// <summary>Applies all given declarations of one inventory version, or none of them. Unchanged ones are left alone.</summary>
    Task<OperationResult> SetStageApplicabilityAsync(
        OperationContext context, Guid projectVersionId, IReadOnlyList<StageApplicabilityInput> stages, CancellationToken cancellationToken);
}
