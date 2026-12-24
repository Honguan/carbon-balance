using Microsoft.EntityFrameworkCore.ChangeTracking;
using System.Text.Json;

namespace CarbonFootprint.Infrastructure.Persistence;

/// <summary>Explicit safe field contract. Never enumerate all EF values or serialize persistence entities.</summary>
public static class AuditProjection
{
    private static readonly IReadOnlyDictionary<Type, string[]> Fields = new Dictionary<Type, string[]>
    {
        [typeof(OrganizationRecord)] = ["Id", "Name", "EvidenceRetentionYears", "CreatedAt"],
        [typeof(OrganizationMailSettingsRecord)] = ["Id", "OrganizationId", "Host", "Port", "EnableSsl", "UpdatedAt", "UpdatedBy"],
        [typeof(OrganizationMembershipRecord)] = ["Id", "OrganizationId", "UserId", "Role", "CreatedAt", "RevokedAt"],
        [typeof(OrganizationInvitationRecord)] = ["Id", "OrganizationId", "Role", "InvitedBy", "CreatedAt", "ExpiresAt", "AcceptedAt", "RevokedAt"],
        [typeof(FacilityRecord)] = ["Id", "OrganizationId", "Code", "Name", "CreatedAt"],
        [typeof(ProductRecord)] = ["Id", "OrganizationId", "Name", "CategoryCode", "FacilityId", "CreatedAt"],
        [typeof(ProductVersionRecord)] = ["Id", "OrganizationId", "ProductId", "VersionNumber", "NameZhTw", "CreatedAt"],
        [typeof(InventoryProjectVersionRecord)] = ["Id", "OrganizationId", "ProductVersionId", "VersionNumber", "PeriodStart", "PeriodEnd", "FunctionalUnit", "DeclaredUnit", "SystemBoundary", "AllocationMethod", "Exclusions", "Assumptions", "EstimationReason", "PcrVersionId", "PcrVersion", "WorkflowStatus", "CreatedAt", "SubmittedAt", "ReviewedAt", "ReviewedBy", "PublishedAt", "ValidUntil", "RevokedAt"],
        [typeof(PcrVersionRecord)] = ["Id", "OrganizationId", "RuleSetId", "RegistrationNumber", "VersionNumber", "Title", "ApprovalDate", "ValidFrom", "ValidTo", "PublicationStatus", "StandardCode", "CccClassification", "ProductCategoryPatterns", "FunctionalUnitPattern", "PermittedAllocationMethodsCsv", "DeclaredUnitCode", "SystemBoundaryCode", "CutoffThresholdPercent", "FormulaRuleSetVersion", "RoundingDecimalPlaces", "IsCustomRule", "CustomApprovalStatus", "SupersedesVersionId", "DeprecatedAt", "ReviewStatus", "CreatedBy", "ReviewedBy", "ReviewedAt", "CreatedAt", "PublishedAt", "WithdrawnAt"],
        [typeof(PcrStageRuleRecord)] = ["Id", "OrganizationId", "PcrVersionId", "LifecycleStage", "Requirement", "PermittedActivityKindsCsv", "RequiredFieldsCsv"],
        [typeof(LifecycleStageDeclarationRecord)] = ["Id", "OrganizationId", "InventoryProjectVersionId", "LifecycleStage", "IsApplicable", "Reason"],
        [typeof(EmissionFactorVersionRecord)] = ["Id", "OrganizationId", "FactorId", "VersionNumber", "Name", "Value", "NumeratorUnitCode", "DenominatorUnitCode", "Geography", "ValidFrom", "ValidTo", "PublicationStatus", "SourceDatasetVersion", "LicenseCode", "SourceType", "DatasetName", "ReviewStatus", "ReviewedBy", "ReviewedAt", "PublishedAt", "WithdrawnAt", "SupersedesVersionId", "SourceRecordKey"],
        [typeof(OrganizationFactorSettingRecord)] = ["Id", "OrganizationId", "FactorId", "Hidden", "Alias", "AllowedActivityKinds", "OverrideFactorId", "UpdatedAt"],
        [typeof(ActivityDataRecord)] = ["Id", "OrganizationId", "InventoryProjectVersionId", "LifecycleStage", "Name", "ActivityKind", "EquipmentCategory", "DataSourceType", "CollectionMethod", "RawValue", "RawUnitCode", "CanonicalValue", "CanonicalUnitCode", "ConversionRuleVersion", "AmountFormulaId", "ManagedFormulaId", "PeriodStart", "PeriodEnd", "FactorVersionId", "AllocationFactor", "AllocationPoolId", "TransportLegJson", "QualityAssessmentJson", "IsEstimated", "DataQuality", "RetiredAt"],
        [typeof(AllocationPoolRecord)] = ["Id", "OrganizationId", "PoolKey", "VersionNumber", "FacilityId", "Name", "ProcessDescription", "PeriodStart", "PeriodEnd", "Method", "BasisUnitCode", "Currency", "ValuationPeriod", "EvidenceReference", "CalculationBasis", "TotalBasis", "Status", "CreatedBy", "CreatedAt", "ApprovedBy", "ApprovedAt"],
        [typeof(AllocationPoolShareRecord)] = ["Id", "OrganizationId", "AllocationPoolId", "ProductVersionId", "BasisValue", "Share"],
        [typeof(ManagedFormulaRecord)] = ["Id", "OrganizationId", "FormulaKey", "VersionNumber", "Name", "ActivityKind", "Expression", "InputsJson", "OutputUnitCode", "Basis", "TestCasesJson", "Status", "CreatedBy", "CreatedAt", "ReviewedBy", "ReviewedAt", "WithdrawnBy", "WithdrawnAt"],
        [typeof(TransportRouteTemplateRecord)] = ["Id", "OrganizationId", "Name", "CreatedBy", "CreatedAt", "RetiredAt"],
        [typeof(ActivityImportBatchRecord)] = ["Id", "OrganizationId", "InventoryProjectVersionId", "TemplateVersion", "SourceFileName", "SourceFileSha256", "Mode", "Status", "DataRows", "AcceptedRows", "ErrorCount", "CreatedBy", "CreatedAt"],
        [typeof(InventoryReviewCycleRecord)] = ["Id", "OrganizationId", "InventoryProjectVersionId", "CycleNumber", "SubmittedBy", "SubmittedAt", "ReadinessReportSha256", "CalculationRunId", "InputSha256", "Outcome", "DecidedBy", "DecidedAt"],
        [typeof(InventoryReviewFindingRecord)] = ["Id", "OrganizationId", "InventoryProjectVersionId", "CycleNumber", "Phase", "Severity", "Category", "TargetType", "TargetId", "OwnerUserId", "DueDate", "Status", "RespondedBy", "RespondedAt", "ResolvedBy", "ResolvedAt", "CreatedBy", "CreatedAt"],
        [typeof(InventoryVerificationRecord)] = ["Id", "OrganizationId", "InventoryProjectVersionId", "VerifierUserId", "RequestedBy", "RequestedAt", "StartedAt", "Conclusion", "StatementSha256", "ConcludedAt"],
        [typeof(InventoryVerificationSampleRecord)] = ["Id", "OrganizationId", "VerificationId", "TargetType", "TargetId", "CreatedBy", "CreatedAt", "RemovedBy", "RemovedAt"],
        [typeof(EvidenceDocumentRecord)] = ["Id", "OrganizationId", "Category", "CoverageStart", "CoverageEnd", "CreatedBy", "CreatedAt"],
        [typeof(EvidenceDocumentVersionRecord)] = ["Id", "OrganizationId", "DocumentId", "VersionNumber", "ContentType", "SizeBytes", "ScanStatus", "ScanEngine", "ScanEngineVersion", "StorageStatus", "UploadedBy", "UploadedAt", "RetentionLockedAt"],
        [typeof(EvidenceDispositionRecord)] = ["Id", "OrganizationId", "DocumentVersionId", "Status", "RequestedBy", "RequestedAt", "DecidedBy", "DecidedAt"],
        [typeof(EvidenceLinkRecord)] = ["Id", "OrganizationId", "DocumentVersionId", "TargetType", "TargetId", "CreatedBy", "CreatedAt", "RemovedBy", "RemovedAt"],
        [typeof(CalculationRunRecord)] = ["Id", "OrganizationId", "ProjectVersionId", "SupersedesRunId", "EngineBuild", "RuleSetVersion", "UnitCatalogueVersion", "GwpVersion", "PcrVersion", "ProductTotal", "CreatedAt"],
        [typeof(LegacyImportBatchRecord)] = ["Id", "OrganizationId", "EntityType", "Status", "ParsedRows", "InvalidRows", "ConflictRows", "CreatedAt", "CompletedAt"]
    };

    public static bool Supports(Type type) => Fields.ContainsKey(type);

    public static string ResourceType(Type type) => type == typeof(ActivityDataRecord) ? "ActivityDataVersion" : type.Name[..^"Record".Length];

    public static IReadOnlyDictionary<string, object?> Capture(EntityEntry entry, bool original = false)
    {
        object? Value(string field) => original ? entry.Property(field).OriginalValue : entry.Property(field).CurrentValue;
        var state = Fields[entry.Metadata.ClrType].ToDictionary(field => field, Value);
        if (entry.Entity is ActivityDataRecord)
        {
            using var formula = JsonDocument.Parse((string)Value("FormulaInputsJson")!);
            var inputs = new Dictionary<string, object?>();
            foreach (var field in new[] { "distanceKm", "weightKg", "lifetime", "frequency", "consumptionPerUse" })
                if (formula.RootElement.TryGetProperty(field, out var number)) inputs[field] = number.GetDecimal();
            // Names of a managed formula's inputs are validated identifiers and their values are numbers.
            if (Value("ManagedFormulaId") is not null)
                foreach (var input in formula.RootElement.EnumerateObject()) inputs[input.Name] = input.Value.GetDecimal();
            state["FormulaInputs"] = inputs;
            state["EvidenceAttached"] = Value("EvidenceSha256") is not null;
        }
        return state;
    }
}
