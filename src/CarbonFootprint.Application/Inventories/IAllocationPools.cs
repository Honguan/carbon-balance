using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Allocation;

namespace CarbonFootprint.Application.Inventories;

/// <param name="SupersedesPoolId">Approved pool this draft will replace; null for a new pool.</param>
public sealed record AllocationPoolInput(
    string? Name,
    string? ProcessDescription,
    Guid? FacilityId,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    AllocationPoolDefinition Definition,
    IReadOnlyList<AllocationBasis> Bases,
    Guid? SupersedesPoolId);

/// <summary>
/// Allocation pools: drafted with basis values, approved by a different member than the author, then applied to
/// activities as their allocation factor. Approving a new version supersedes the previous one; activities that still
/// use it are blocked by readiness until corrected.
/// </summary>
public interface IAllocationPools
{
    Task<OperationResult> CreateDraftAsync(OperationContext context, AllocationPoolInput input, CancellationToken cancellationToken);

    Task<OperationResult> ApproveAsync(OperationContext context, Guid poolId, uint rowVersion, CancellationToken cancellationToken);
}
