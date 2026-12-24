namespace CarbonFootprint.Infrastructure.Persistence;

public interface IOrganizationOwned
{
    Guid OrganizationId { get; }
}

public sealed class OrganizationRecord : IOrganizationOwned
{
    public Guid Id { get; set; }
    Guid IOrganizationOwned.OrganizationId => Id;
    public required string Name { get; set; }

    /// <summary>Evidence retention period in years; null keeps evidence permanently.</summary>
    public int? EvidenceRetentionYears { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class OrganizationMailSettingsRecord : IOrganizationOwned
{
    /// <summary>PostgreSQL xmin; optimistic concurrency token for mutable drafts and workflow state.</summary>
    public uint RowVersion { get; set; }
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public required string Host { get; set; }
    public int Port { get; set; }
    public bool EnableSsl { get; set; }
    public string Username { get; set; } = string.Empty;
    public string EncryptedPassword { get; set; } = string.Empty;
    public required string FromAddress { get; set; }
    public required string FromName { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
}

public sealed class OrganizationMembershipRecord : IOrganizationOwned
{
    /// <summary>PostgreSQL xmin; optimistic concurrency token for mutable drafts and workflow state.</summary>
    public uint RowVersion { get; set; }
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid UserId { get; set; }
    public required string Role { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public sealed class OrganizationInvitationRecord : IOrganizationOwned
{
    /// <summary>PostgreSQL xmin; optimistic concurrency token for mutable drafts and workflow state.</summary>
    public uint RowVersion { get; set; }
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public required string Email { get; set; }
    public required string Role { get; set; }
    public required string TokenSha256 { get; set; }
    public Guid InvitedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? AcceptedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public sealed class FacilityRecord : IOrganizationOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public required string Code { get; set; }
    public required string Name { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ProductRecord : IOrganizationOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public required string Name { get; set; }
    public string CategoryCode { get; set; } = string.Empty;
    public Guid? FacilityId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ProductVersionRecord : IOrganizationOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid ProductId { get; set; }
    public int VersionNumber { get; set; }
    public required string NameZhTw { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class InventoryProjectVersionRecord : IOrganizationOwned
{
    /// <summary>PostgreSQL xmin; optimistic concurrency token for mutable drafts and workflow state.</summary>
    public uint RowVersion { get; set; }
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid ProductVersionId { get; set; }
    public int VersionNumber { get; set; }
    public DateOnly PeriodStart { get; set; }
    public DateOnly PeriodEnd { get; set; }
    public required string FunctionalUnit { get; set; }
    public string DeclaredUnit { get; set; } = string.Empty;
    public string SystemBoundary { get; set; } = string.Empty;
    public string AllocationMethod { get; set; } = string.Empty;
    public string AllocationReason { get; set; } = string.Empty;
    public string Exclusions { get; set; } = string.Empty;
    public string Assumptions { get; set; } = string.Empty;
    public string EstimationReason { get; set; } = string.Empty;
    public Guid? PcrVersionId { get; set; }
    public required string PcrVersion { get; set; }
    public required string WorkflowStatus { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? SubmittedAt { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public Guid? ReviewedBy { get; set; }
    public string? ReviewComment { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public DateOnly? ValidUntil { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public string? RevocationReason { get; set; }
}

/// <summary>One submission and its decision. Rows are never deleted; the decision fields are set once.</summary>
public sealed class InventoryReviewCycleRecord : IOrganizationOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid InventoryProjectVersionId { get; set; }
    public int CycleNumber { get; set; }
    public Guid? SubmittedBy { get; set; }
    public DateTimeOffset SubmittedAt { get; set; }
    public required string ReadinessReportSha256 { get; set; }
    public Guid? CalculationRunId { get; set; }
    public string? InputSha256 { get; set; }
    public string? Outcome { get; set; }
    public Guid? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string? DecisionComment { get; set; }
}

/// <summary>A structured review or verification finding about the version or one of its records.</summary>
public sealed class InventoryReviewFindingRecord : IOrganizationOwned
{
    public uint RowVersion { get; set; }
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid InventoryProjectVersionId { get; set; }
    public int CycleNumber { get; set; }
    public required string Phase { get; set; }
    public required string Severity { get; set; }
    public required string Category { get; set; }
    public required string TargetType { get; set; }
    public Guid TargetId { get; set; }
    public required string Description { get; set; }
    public Guid? OwnerUserId { get; set; }
    public DateOnly? DueDate { get; set; }
    public required string Status { get; set; }
    public string? Response { get; set; }
    public Guid? RespondedBy { get; set; }
    public DateTimeOffset? RespondedAt { get; set; }
    public string? Resolution { get; set; }
    public Guid? ResolvedBy { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>An external verification engagement for one inventory version.</summary>
public sealed class InventoryVerificationRecord : IOrganizationOwned
{
    public uint RowVersion { get; set; }
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid InventoryProjectVersionId { get; set; }
    public required string VerificationOrganization { get; set; }
    public required string VerifierQualification { get; set; }
    public required string EngagementReference { get; set; }
    public required string Scope { get; set; }
    public Guid VerifierUserId { get; set; }
    public Guid? RequestedBy { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public string SamplingPlan { get; set; } = string.Empty;
    public string SamplingRecords { get; set; } = string.Empty;
    public string ChecklistSummary { get; set; } = string.Empty;
    public string? Conclusion { get; set; }
    public string? ConclusionStatement { get; set; }
    public string? StatementSha256 { get; set; }
    public DateTimeOffset? ConcludedAt { get; set; }
}

/// <summary>One record sampled during a verification; append-only apart from its withdrawal.</summary>
public sealed class InventoryVerificationSampleRecord : IOrganizationOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid VerificationId { get; set; }
    public required string TargetType { get; set; }
    public Guid TargetId { get; set; }
    public required string Reason { get; set; }
    public required string Procedure { get; set; }
    public required string Result { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? RemovedBy { get; set; }
    public DateTimeOffset? RemovedAt { get; set; }
}

public sealed class PcrVersionRecord : IOrganizationOwned
{
    /// <summary>PostgreSQL xmin; optimistic concurrency token for mutable drafts and workflow state.</summary>
    public uint RowVersion { get; set; }
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RuleSetId { get; set; }
    public required string RegistrationNumber { get; set; }
    public int VersionNumber { get; set; }
    public required string Title { get; set; }
    public DateOnly? ApprovalDate { get; set; }
    public DateOnly? ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
    public required string PublicationStatus { get; set; }
    public required string SourceReference { get; set; }
    public string StandardCode { get; set; } = string.Empty;
    public string CccClassification { get; set; } = string.Empty;
    public string Applicability { get; set; } = string.Empty;
    public string RuleRequirements { get; set; } = string.Empty;
    public string OriginalDocumentName { get; set; } = string.Empty;
    public string OriginalDocumentObjectKey { get; set; } = string.Empty;
    public string OriginalDocumentContentType { get; set; } = string.Empty;
    public long OriginalDocumentSizeBytes { get; set; }
    public string OriginalDocumentSha256 { get; set; } = string.Empty;
    public string OriginalDocumentScanStatus { get; set; } = string.Empty;
    public string ProductCategoryPatterns { get; set; } = "*";
    public string FunctionalUnitPattern { get; set; } = "*";
    public string DeclaredUnitCode { get; set; } = string.Empty;
    public string SystemBoundaryCode { get; set; } = string.Empty;
    public string PermittedAllocationMethodsCsv { get; set; } = string.Empty;
    public decimal CutoffThresholdPercent { get; set; }
    public string FormulaRuleSetVersion { get; set; } = string.Empty;
    public int RoundingDecimalPlaces { get; set; } = 3;
    public string ReportingRequirements { get; set; } = string.Empty;
    public bool IsCustomRule { get; set; }
    public string CustomRuleJustification { get; set; } = string.Empty;
    public string CustomApprovalStatus { get; set; } = "NotRequired";
    public Guid? SupersedesVersionId { get; set; }
    public DateTimeOffset? DeprecatedAt { get; set; }
    public string DeprecationReason { get; set; } = string.Empty;
    public string ReviewStatus { get; set; } = "Pending";
    public Guid? CreatedBy { get; set; }
    public Guid? ReviewedBy { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public DateTimeOffset? WithdrawnAt { get; set; }
}

public sealed class PcrStageRuleRecord : IOrganizationOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid PcrVersionId { get; set; }
    public int LifecycleStage { get; set; }
    public required string Requirement { get; set; }
    public string PermittedActivityKindsCsv { get; set; } = string.Empty;
    public string RequiredFieldsCsv { get; set; } = string.Empty;
}

public sealed class LifecycleStageDeclarationRecord : IOrganizationOwned
{
    /// <summary>PostgreSQL xmin; optimistic concurrency token for mutable drafts and workflow state.</summary>
    public uint RowVersion { get; set; }
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid InventoryProjectVersionId { get; set; }
    public int LifecycleStage { get; set; }
    public bool IsApplicable { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public sealed class UnitRecord
{
    public Guid Id { get; set; }
    public required string Code { get; set; }
    public required string Symbol { get; set; }
    public required string Dimension { get; set; }
    public decimal ScaleToCanonical { get; set; }
    public decimal OffsetToCanonical { get; set; }
    public required string CanonicalCode { get; set; }
    public required string CatalogueVersion { get; set; }
    public string AliasesCsv { get; set; } = string.Empty;
    public string CompositeExpression { get; set; } = string.Empty;
}

/// <summary>
/// A factor version. <see cref="OrganizationId"/> null marks a global official version, stored once and shared read-only
/// by every organization; otherwise it is the organization's own (custom or override) factor.
/// </summary>
public sealed class EmissionFactorVersionRecord
{
    /// <summary>PostgreSQL xmin; optimistic concurrency token for mutable drafts and workflow state.</summary>
    public uint RowVersion { get; set; }
    public Guid Id { get; set; }
    public Guid? OrganizationId { get; set; }
    /// <summary>Stable identity of the source record within <see cref="SourceReference"/>, used to match re-imports.</summary>
    public string SourceRecordKey { get; set; } = string.Empty;
    public Guid FactorId { get; set; }
    public int VersionNumber { get; set; }
    public required string Name { get; set; }
    public decimal Value { get; set; }
    public required string NumeratorUnitCode { get; set; }
    public required string DenominatorUnitCode { get; set; }
    public required string Geography { get; set; }
    public DateOnly? ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
    public required string PublicationStatus { get; set; }
    public required string SourceDatasetVersion { get; set; }
    public required string LicenseCode { get; set; }
    public string SourceType { get; set; } = string.Empty;
    public string SourceName { get; set; } = string.Empty;
    public string SourceReference { get; set; } = string.Empty;
    public string DatasetName { get; set; } = string.Empty;
    public string OriginalDocumentName { get; set; } = string.Empty;
    public string OriginalDocumentSha256 { get; set; } = string.Empty;
    public string Applicability { get; set; } = string.Empty;
    public string ReviewStatus { get; set; } = "Pending";
    public Guid? ReviewedBy { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public DateTimeOffset? WithdrawnAt { get; set; }
    public Guid? SupersedesVersionId { get; set; }
}

/// <summary>An organization's view of one global factor (by logical FactorId); the global master is never modified.</summary>
public sealed class OrganizationFactorSettingRecord : IOrganizationOwned
{
    public uint RowVersion { get; set; }
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid FactorId { get; set; }
    public bool Hidden { get; set; }
    public string Alias { get; set; } = string.Empty;
    /// <summary>Comma-separated <c>ActivityDataKind</c> names the factor may be used for; empty allows all.</summary>
    public string AllowedActivityKinds { get; set; } = string.Empty;
    /// <summary>Logical id of the organization's own reviewed factor that replaces this global factor for new use.</summary>
    public Guid? OverrideFactorId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class ActivityDataRecord : IOrganizationOwned
{
    public DateTimeOffset? RetiredAt { get; set; }
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid InventoryProjectVersionId { get; set; }
    public int LifecycleStage { get; set; }
    public required string Name { get; set; }
    public required string ActivityKind { get; set; }
    public string SupplierOrScenario { get; set; } = string.Empty;
    public string EquipmentCategory { get; set; } = string.Empty;
    public string DataSourceType { get; set; } = string.Empty;
    public string DataProvider { get; set; } = string.Empty;
    public string CollectionMethod { get; set; } = string.Empty;
    public string SourceReference { get; set; } = string.Empty;
    public decimal RawValue { get; set; }
    public required string RawUnitCode { get; set; }
    public decimal CanonicalValue { get; set; }
    public required string CanonicalUnitCode { get; set; }
    public required string ConversionRuleVersion { get; set; }
    public required string AmountFormulaId { get; set; }

    /// <summary>Organization formula that derived the amount; null for a built-in formula.</summary>
    public Guid? ManagedFormulaId { get; set; }
    public required string FormulaInputsJson { get; set; }
    public DateOnly PeriodStart { get; set; }
    public DateOnly PeriodEnd { get; set; }
    public Guid FactorVersionId { get; set; }
    public decimal AllocationFactor { get; set; }
    public Guid? AllocationPoolId { get; set; }
    public string? TransportLegJson { get; set; }
    public string? QualityAssessmentJson { get; set; }
    public bool IsEstimated { get; set; }
    public string EstimationReason { get; set; } = string.Empty;
    public string DataQuality { get; set; } = string.Empty;
    public string? EvidenceSha256 { get; set; }
}

/// <summary>A logical evidence document; its bytes live in immutable <see cref="EvidenceDocumentVersionRecord"/> rows.</summary>
public sealed class EvidenceDocumentRecord : IOrganizationOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public required string Title { get; set; }
    public required string Category { get; set; }
    public DateOnly? CoverageStart { get; set; }
    public DateOnly? CoverageEnd { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Immutable uploaded bytes. Only <see cref="RetentionLockedAt"/> may be set once, enforced by a database trigger.</summary>
public sealed class EvidenceDocumentVersionRecord : IOrganizationOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid DocumentId { get; set; }
    public int VersionNumber { get; set; }
    public required string ObjectKey { get; set; }
    public required string OriginalFileName { get; set; }
    public required string ContentType { get; set; }
    public long SizeBytes { get; set; }
    public required string Sha256 { get; set; }
    public required string ScanStatus { get; set; }
    public string ScanEngine { get; set; } = string.Empty;
    public string ScanEngineVersion { get; set; } = string.Empty;
    public string StorageStatus { get; set; } = "Stored";
    public Guid? UploadedBy { get; set; }
    public DateTimeOffset UploadedAt { get; set; }
    public DateTimeOffset? RetentionLockedAt { get; set; }
}

/// <summary>A decision to dispose of an expired document version. Approval ends access to the bytes; the version row stays.</summary>
public sealed class EvidenceDispositionRecord : IOrganizationOwned
{
    public uint RowVersion { get; private set; }

    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid DocumentVersionId { get; set; }
    public required string Reason { get; set; }
    public required string Status { get; set; }
    public Guid? RequestedBy { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public Guid? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
}

/// <summary>Links one document version to a record. Links are never deleted; removal sets <see cref="RemovedAt"/>.</summary>
public sealed class EvidenceLinkRecord : IOrganizationOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid DocumentVersionId { get; set; }
    public required string TargetType { get; set; }
    public Guid TargetId { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? RemovedBy { get; set; }
    public DateTimeOffset? RemovedAt { get; set; }
}

public sealed class CalculationRunRecord : IOrganizationOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid ProjectVersionId { get; set; }
    public Guid? SupersedesRunId { get; set; }
    public required string CanonicalInputManifest { get; set; }
    public required string InputSha256 { get; set; }
    public required string EngineBuild { get; set; }
    public required string RuleSetVersion { get; set; }
    public required string UnitCatalogueVersion { get; set; }
    public required string GwpVersion { get; set; }
    public required string PcrVersion { get; set; }
    public required string DataQualitySummaryJson { get; set; }
    public decimal ProductTotal { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class CalculationLineRecord : IOrganizationOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid CalculationRunId { get; set; }
    public Guid ActivityId { get; set; }
    public int LifecycleStage { get; set; }
    public required string FormulaId { get; set; }
    public required string ActivityAmountFormulaId { get; set; }
    public required string FormulaInputsJson { get; set; }
    public decimal CanonicalActivityValue { get; set; }
    public required string ActivityUnitCode { get; set; }
    public Guid FactorVersionId { get; set; }
    public decimal FactorValue { get; set; }
    public required string FactorUnit { get; set; }
    public decimal AllocationFactor { get; set; }
    public decimal Emissions { get; set; }
    public required string EmissionsUnitCode { get; set; }
}

public sealed class CalculationStageSummaryRecord : IOrganizationOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid CalculationRunId { get; set; }
    public int LifecycleStage { get; set; }
    public decimal Emissions { get; set; }
}

public sealed class CalculationWarningRecord : IOrganizationOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid CalculationRunId { get; set; }
    public required string Code { get; set; }
    public required string Message { get; set; }
}

public sealed class AuditEventRecord : IOrganizationOwned
{
    public Guid Id { get; set; }
    public DateTimeOffset Timestamp { get; set; }
    public Guid? ActorId { get; set; }
    public Guid OrganizationId { get; set; }
    public required string Action { get; set; }
    public required string ResourceType { get; set; }
    public Guid ResourceId { get; set; }
    public string? BeforeHash { get; set; }
    public string? AfterHash { get; set; }
    public required string CorrelationId { get; set; }
    public required string MetadataJson { get; set; }
}

public sealed class AdministratorBootstrapRecord
{
    public int Id { get; set; }
    public Guid ClaimedByUserId { get; set; }
    public DateTimeOffset ClaimedAt { get; set; }
    public required string Source { get; set; }
    public required string CorrelationId { get; set; }
}

public sealed class SystemAuditEventRecord
{
    public Guid Id { get; set; }
    public DateTimeOffset Timestamp { get; set; }
    public Guid? ActorId { get; set; }
    public required string Action { get; set; }
    public required string ResourceType { get; set; }
    public Guid ResourceId { get; set; }
    public required string Source { get; set; }
    public required string CorrelationId { get; set; }
    public required string MetadataJson { get; set; }
    public string? BeforeHash { get; set; }
    public string? AfterHash { get; set; }
}

/// <summary>A shared resource partitioned across products. Approved versions are immutable; a change is a new version.</summary>
public sealed class AllocationPoolRecord : IOrganizationOwned
{
    public uint RowVersion { get; set; }
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid PoolKey { get; set; }
    public int VersionNumber { get; set; }
    public Guid? FacilityId { get; set; }
    public required string Name { get; set; }
    public string ProcessDescription { get; set; } = string.Empty;
    public DateOnly PeriodStart { get; set; }
    public DateOnly PeriodEnd { get; set; }
    public required string Method { get; set; }
    public required string BasisUnitCode { get; set; }
    public string? Currency { get; set; }
    public string? ValuationPeriod { get; set; }
    public string? EvidenceReference { get; set; }
    public string? CalculationBasis { get; set; }
    public decimal TotalBasis { get; set; }
    public required string Status { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? ApprovedBy { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
}

public sealed class AllocationPoolShareRecord : IOrganizationOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid AllocationPoolId { get; set; }
    public Guid ProductVersionId { get; set; }
    public decimal BasisValue { get; set; }
    public decimal Share { get; set; }
}

/// <summary>One immutable version of an organization's activity-amount formula; only its status and decision fields change.</summary>
public sealed class ManagedFormulaRecord : IOrganizationOwned
{
    public uint RowVersion { get; private set; }

    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid FormulaKey { get; set; }
    public int VersionNumber { get; set; }
    public required string Name { get; set; }
    public required string ActivityKind { get; set; }
    public required string Expression { get; set; }
    public required string InputsJson { get; set; }
    public required string OutputUnitCode { get; set; }
    public required string Basis { get; set; }
    public required string TestCasesJson { get; set; }
    public required string Status { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? ReviewedBy { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public string ReviewComment { get; set; } = string.Empty;
    public Guid? WithdrawnBy { get; set; }
    public DateTimeOffset? WithdrawnAt { get; set; }
    public string WithdrawalReason { get; set; } = string.Empty;
}

/// <summary>A reusable transport route; <c>LegsJson</c> holds the legs as activity inputs without weight, allocation or source.</summary>
public sealed class TransportRouteTemplateRecord : IOrganizationOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public required string Name { get; set; }
    public required string LegsJson { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? RetiredAt { get; set; }
}

/// <summary>One activity import attempt (dry run or commit) with its source-file hash and row outcome.</summary>
public sealed class ActivityImportBatchRecord : IOrganizationOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid InventoryProjectVersionId { get; set; }
    public required string TemplateVersion { get; set; }
    public required string SourceFileName { get; set; }
    public required string SourceFileSha256 { get; set; }
    public required string Mode { get; set; }
    public required string Status { get; set; }
    public int DataRows { get; set; }
    public int AcceptedRows { get; set; }
    public int ErrorCount { get; set; }
    public string ErrorsJson { get; set; } = "[]";
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class LegacyImportBatchRecord : IOrganizationOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public required string SourceFileName { get; set; }
    public required string SourceFileSha256 { get; set; }
    public required string EntityType { get; set; }
    public required string Status { get; set; }
    public int ParsedRows { get; set; }
    public int InvalidRows { get; set; }
    public int ConflictRows { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

public sealed class LegacyStagingRowRecord : IOrganizationOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid ImportBatchId { get; set; }
    public long SourceRowNumber { get; set; }
    public required string RawPayloadJson { get; set; }
    public required string RawSha256 { get; set; }
    public required string ParseStatus { get; set; }
    public string? ValidationErrorsJson { get; set; }
}

public sealed class LegacyImportConflictRecord : IOrganizationOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid ImportBatchId { get; set; }
    public Guid StagingRowId { get; set; }
    public required string ConflictKey { get; set; }
    public required string DetailsJson { get; set; }
}
