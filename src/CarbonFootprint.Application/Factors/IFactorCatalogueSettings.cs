using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Inventories;

namespace CarbonFootprint.Application.Factors;

/// <summary>An organization's view of one global factor. Empty alias and no allowed kinds mean "as published".</summary>
public sealed record FactorCatalogueSettingInput(
    Guid FactorId,
    bool Hidden,
    string? Alias,
    IReadOnlyList<ActivityDataKind> AllowedActivityKinds,
    Guid? OverrideFactorId);

public interface IFactorCatalogueSettings
{
    Task<OperationResult> SaveAsync(OperationContext context, FactorCatalogueSettingInput input, uint? rowVersion, CancellationToken cancellationToken);
}
