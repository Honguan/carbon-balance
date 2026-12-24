using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Inventories;

namespace CarbonFootprint.Application.Inventories;

/// <summary>One activity data entry as submitted; "__other__" selections carry their free-text value in the matching *Other field.
/// With <c>AllocationPoolId</c> the allocation factor is the pool share of the inventory's product, not the submitted value.
/// With <c>ManagedFormulaId</c> the amount and its unit come from that organization formula and <c>ManagedInputs</c>.</summary>
public sealed record ActivityInput(
    Guid InventoryProjectVersionId,
    LifecycleStage LifecycleStage,
    ActivityDataKind ActivityKind,
    string? ActivityName,
    string? ActivityNameOther,
    string? SupplierOrScenario,
    string? EquipmentCategory,
    string? EquipmentCategoryOther,
    string? DataSourceType,
    string? DataSourceTypeOther,
    string? DataProviderType,
    string? DataProviderOther,
    string? CollectionMethod,
    string? CollectionMethodOther,
    string? SourceReference,
    decimal? RawValue,
    decimal? TransportDistanceKm,
    decimal? TransportWeightKg,
    decimal? UseLifetime,
    decimal? UseFrequency,
    decimal? UseConsumptionPerUse,
    string? RawUnitCode,
    string? CanonicalUnitCode,
    Guid FactorVersionId,
    decimal? AllocationFactor,
    bool IsEstimated,
    string? EstimationReason,
    string? DataQuality,
    Guid? AllocationPoolId = null,
    CarbonFootprint.Domain.Modules.Transport.TransportLeg? TransportLeg = null,
    CarbonFootprint.Domain.Modules.Quality.DataQualityAssessment? QualityAssessment = null,
    Guid? ManagedFormulaId = null,
    IReadOnlyDictionary<string, decimal?>? ManagedInputs = null);

/// <summary>An uploaded evidence file; <see cref="Content"/> is null when nothing was chosen. Category is a controlled evidence category code.</summary>
public sealed record EvidenceUpload(
    Stream? Content, long Length, string FileName, string ContentType,
    string? Category = null, DateOnly? CoverageStart = null, DateOnly? CoverageEnd = null);

/// <summary>An opened evidence file for download; the caller disposes <see cref="Content"/>.</summary>
public sealed record EvidenceDownload(Stream Content, string FileName, string ContentType);

/// <summary>
/// Versioned evidence documents and their links to activities and factors. Bytes are immutable: a replacement is a new
/// version, links are removed by marking them, and every change and download is audited.
/// </summary>
public interface IEvidenceDocuments
{
    Task<OperationResult> UploadAsync(OperationContext context, string targetType, Guid targetId, EvidenceUpload upload, CancellationToken cancellationToken);

    /// <summary>Links an existing document version to another record without storing its bytes again.</summary>
    Task<OperationResult> LinkAsync(OperationContext context, string targetType, Guid targetId, Guid documentVersionId, CancellationToken cancellationToken);

    /// <summary>Uploads a new version of the linked document and moves this one link to it; other links keep their version.</summary>
    Task<OperationResult> ReplaceAsync(OperationContext context, Guid linkId, EvidenceUpload upload, CancellationToken cancellationToken);

    Task<OperationResult> UnlinkAsync(OperationContext context, Guid linkId, CancellationToken cancellationToken);

    /// <summary>Opens a version for download and records the access; null when missing or not permitted.</summary>
    Task<EvidenceDownload?> OpenAsync(OperationContext context, Guid documentVersionId, CancellationToken cancellationToken);
}

/// <summary>Lifecycle activity data and its evidence. Corrections retire the old version and create a new one; nothing is overwritten.</summary>
public interface IActivityData
{
    Task<OperationResult> SaveAsync(OperationContext context, ActivityInput input, Guid? supersedesActivityId, CancellationToken cancellationToken);

    /// <summary>Adds a batch of new activities under the same rules as <see cref="SaveAsync"/>, reading shared reference data once per call.
    /// Returns one result per input in order; accepted inputs are saved together.</summary>
    Task<IReadOnlyList<OperationResult>> SaveManyAsync(OperationContext context, IReadOnlyList<ActivityInput> inputs, CancellationToken cancellationToken);

    Task<OperationResult> RetireAsync(OperationContext context, Guid activityId, CancellationToken cancellationToken);

    Task<OperationResult> AttachEvidenceAsync(OperationContext context, Guid activityId, EvidenceUpload upload, CancellationToken cancellationToken);
}
