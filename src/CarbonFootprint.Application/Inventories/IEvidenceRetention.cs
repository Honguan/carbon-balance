using CarbonFootprint.Application.Operations;

namespace CarbonFootprint.Application.Inventories;

/// <summary>
/// Evidence retention period and disposition of expired versions. Nothing is disposed automatically: one manager requests,
/// another approves, and the operator command then removes the stored bytes. Metadata and hashes stay.
/// </summary>
public interface IEvidenceRetention
{
    /// <summary>
    /// Sets the organization's retention period in whole years; null keeps evidence permanently.
    /// <paramref name="expectedYears"/> is the period the caller last saw; a different stored period is a conflict.
    /// </summary>
    Task<OperationResult> SetPeriodAsync(OperationContext context, int? years, int? expectedYears, CancellationToken cancellationToken);

    /// <summary>Requests disposition of versions that are past the period and not used by any current record.</summary>
    Task<OperationResult> RequestAsync(OperationContext context, IReadOnlyList<Guid> documentVersionIds, string? reason, CancellationToken cancellationToken);

    /// <summary>Approves or rejects pending requests. The requester cannot approve; approval checks eligibility again.</summary>
    Task<OperationResult> DecideAsync(OperationContext context, IReadOnlyList<Guid> dispositionIds, bool approve, CancellationToken cancellationToken);
}
