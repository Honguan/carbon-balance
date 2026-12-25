using CarbonFootprint.Application.Operations;

namespace CarbonFootprint.Application.Exports;

/// <summary>
/// Report downloads of one immutable calculation run. Each export checks permission and MFA, verifies the stored snapshot
/// and records an audit event before the file is returned.
/// </summary>
public interface IRunReports
{
    Task<ExportOutcome> ExportInventoryCsvAsync(OperationContext context, Guid runId, CancellationToken cancellationToken);
    Task<ExportOutcome> ExportEvidenceIndexCsvAsync(OperationContext context, Guid runId, CancellationToken cancellationToken);
    Task<ExportOutcome> ExportManifestAsync(OperationContext context, Guid runId, CancellationToken cancellationToken);

    /// <summary>The cutoff pair selects the audit events to include, so an earlier archive can be reproduced; both null uses the latest event.</summary>
    Task<ExportOutcome> ExportVerificationArchiveAsync(
        OperationContext context, Guid runId, DateTimeOffset? cutoffTimestamp, Guid? cutoffId, CancellationToken cancellationToken);
}
