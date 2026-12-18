using CarbonFootprint.Application.Operations;

namespace CarbonFootprint.Application.Imports;

/// <param name="Committed">True only when every row passed and the batch was written; a dry run never writes inventory data.</param>
public sealed record ActivityImportOutcome(
    OperationStatus Status, Guid? BatchId, string? SourceSha256, int DataRows, int AcceptedRows, bool Committed,
    IReadOnlyList<ImportError> Errors, string? Message = null);

/// <summary>
/// Bulk activity import. Every row goes through the same validation and save path as interactive entry inside one
/// transaction: a dry run, or any failing row, rolls the whole batch back. The batch record keeps the file hash and outcome.
/// </summary>
public interface IActivityImport
{
    Task<ActivityImportOutcome> ImportAsync(
        OperationContext context, Guid projectVersionId, byte[] content, string fileName, bool commit, CancellationToken cancellationToken);
}
