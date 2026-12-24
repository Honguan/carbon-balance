using System.Globalization;
using System.Text;
using System.Text.Json;
using CarbonFootprint.Application.Exports;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Evidence;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Infrastructure.Governance;
using Microsoft.EntityFrameworkCore;
using static CarbonFootprint.Application.Exports.SpreadsheetCsv;

namespace CarbonFootprint.Infrastructure.Persistence;

/// <summary>
/// The run-derived files of a verification archive (schema <see cref="SchemaVersion"/>). Inputs and results come only from the
/// run's canonical manifest and its persisted lines, summaries and warnings; current project data is never substituted.
/// </summary>
internal static class VerificationArchiveContent
{
    public const string SchemaVersion = "verification-archive-v2";

    public static async Task<IReadOnlyList<(string Name, byte[] Content)>> BuildAsync(
        CarbonFootprintDbContext db, CalculationRunRecord run, IReadOnlyList<CalculationLineRecord> lines,
        DateTimeOffset? auditCutoff, Guid? auditCutoffId, CancellationToken cancellationToken)
    {
        using var manifest = JsonDocument.Parse(run.CanonicalInputManifest);
        var root = manifest.RootElement;
        var activities = root.TryGetProperty("activities", out var listed) ? listed.EnumerateArray().ToArray() : [];
        var orderedLines = lines.OrderBy(item => item.LifecycleStage).ThenBy(item => item.ActivityId).ToArray();
        var summaries = await db.CalculationStageSummaries.AsNoTracking().Where(item => item.CalculationRunId == run.Id)
            .OrderBy(item => item.LifecycleStage).ToArrayAsync(cancellationToken);
        var warnings = await db.CalculationWarnings.AsNoTracking().Where(item => item.CalculationRunId == run.Id)
            .OrderBy(item => item.Code).ThenBy(item => item.Message).ToArrayAsync(cancellationToken);
        var factorIds = activities.Select(item => item.GetProperty("factorVersionId").GetGuid()).Distinct().ToArray();
        var factors = await db.EmissionFactorVersions.AsNoTracking().Where(item => factorIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        var references = activities.Where(item => item.GetProperty("evidenceSha256").ValueKind == JsonValueKind.String)
            .ToDictionary(item => item.GetProperty("id").GetGuid(), item => item.GetProperty("evidenceSha256").GetString()!);
        var evidence = await EvidenceIndex.ReadAsync(db, EvidenceTargetTypes.Activity, references.Keys.ToArray(), cancellationToken,
            run.CreatedAt, references);

        string S(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;
        string A(JsonElement activity, string name) => activity.GetProperty(name).ValueKind switch
        {
            JsonValueKind.String => activity.GetProperty(name).GetString()!,
            JsonValueKind.Null => string.Empty,
            _ => activity.GetProperty(name).GetRawText()
        };

        var info = AuditWriter.Canonical(new Dictionary<string, object?>
        {
            ["archiveSchemaVersion"] = SchemaVersion,
            ["exportSchemaVersion"] = SchemaVersion,
            ["organizationId"] = run.OrganizationId,
            ["runId"] = run.Id,
            ["runCreatedAt"] = run.CreatedAt,
            ["supersedesRunId"] = run.SupersedesRunId,
            ["projectVersionId"] = run.ProjectVersionId,
            ["productVersionId"] = S("productVersionId"),
            ["inputManifestSha256"] = run.InputSha256,
            ["manifestSchemaVersion"] = S("manifestSchemaVersion"),
            ["applicationVersion"] = S("applicationVersion"),
            ["sourceRevision"] = S("sourceRevision"),
            ["engineBuild"] = run.EngineBuild,
            ["ruleSetVersion"] = run.RuleSetVersion,
            ["pcrVersion"] = run.PcrVersion,
            ["gwpVersion"] = run.GwpVersion,
            ["unitCatalogueVersion"] = run.UnitCatalogueVersion,
            ["formulaVersions"] = orderedLines.SelectMany(item => new[] { item.FormulaId, item.ActivityAmountFormulaId })
                .Distinct().Order(StringComparer.Ordinal).ToArray(),
            ["factorVersionIds"] = factorIds.Select(id => id.ToString("D")).Order(StringComparer.Ordinal).ToArray(),
            ["productTotal"] = run.ProductTotal,
            ["auditCutoffTimestamp"] = auditCutoff,
            ["auditCutoffId"] = auditCutoffId,
            ["hashProcedure"] = "SHA-256 of each file's bytes, lowercase hex, listed in hashes.sha256 sorted by file name; archive digest = SHA-256 of hashes.sha256"
        });

        var lineCsv = Table.Create(["run_id", "activity_id", "stage", "formula_id", "amount_formula_id", "formula_inputs", "canonical_activity_value",
                "activity_unit", "factor_version_id", "factor_value", "factor_unit", "allocation_factor", "emissions", "emissions_unit"],
            orderedLines.Select(line => new object?[]
            {
                run.Id, line.ActivityId, (LifecycleStage)line.LifecycleStage, line.FormulaId, line.ActivityAmountFormulaId, line.FormulaInputsJson,
                line.CanonicalActivityValue, line.ActivityUnitCode, line.FactorVersionId, line.FactorValue, line.FactorUnit,
                line.AllocationFactor, line.Emissions, line.EmissionsUnitCode
            }));
        var stageCsv = Table.Create(["run_id", "stage", "emissions"],
            summaries.Select(item => new object?[] { run.Id, (LifecycleStage)item.LifecycleStage, item.Emissions })
                .Append([run.Id, "Product", run.ProductTotal]));
        var factorCsv = Table.Create(["factor_version_id", "value_in_snapshot", "numerator_unit", "denominator_unit", "name", "factor_id", "version",
                "geography", "valid_from", "valid_to", "source_type", "source_name", "source_reference", "dataset", "dataset_version",
                "license", "original_document_sha256", "publication_status_at_export"],
            activities.GroupBy(item => item.GetProperty("factorVersionId").GetGuid()).OrderBy(group => group.Key).Select(group =>
            {
                var snapshot = group.First();
                var record = factors.GetValueOrDefault(group.Key);
                return new object?[]
                {
                    group.Key, A(snapshot, "factorValue"), A(snapshot, "factorNumeratorUnit"), A(snapshot, "factorDenominatorUnit"),
                    record?.Name, record?.FactorId, record?.VersionNumber, record?.Geography, record?.ValidFrom?.ToString("yyyy-MM-dd"),
                    record?.ValidTo?.ToString("yyyy-MM-dd"), record?.SourceType, record?.SourceName, record?.SourceReference,
                    record?.DatasetName, record?.SourceDatasetVersion, record?.LicenseCode, record?.OriginalDocumentSha256,
                    record?.PublicationStatus
                };
            }));
        var unitCsv = Table.Create(["activity_id", "stage", "name", "raw_value", "raw_unit", "canonical_value", "canonical_unit",
                "conversion_rule_version", "amount_formula_id", "formula_inputs"],
            activities.Select(item => new object?[]
            {
                A(item, "id"), A(item, "stage"), A(item, "name"), A(item, "rawValue"), A(item, "rawUnitCode"), A(item, "canonicalValue"),
                A(item, "canonicalUnitCode"), A(item, "conversionRuleVersion"), A(item, "amountFormulaId"), A(item, "formulaInputs")
            }));
        var allocationCsv = Table.Create(["activity_id", "stage", "name", "allocation_method", "allocation_reason", "allocation_factor",
                "is_estimated", "estimation_reason", "data_quality", "pool_id", "pool_version", "pool_method", "pool_basis_unit",
                "pool_basis_value", "pool_total_basis"],
            activities.Select(item =>
            {
                var pool = item.TryGetProperty("allocationPool", out var value) && value.ValueKind == JsonValueKind.Object ? value : (JsonElement?)null;
                string? P(string name) => pool is { } p ? A(p, name) : null;
                return new object?[]
                {
                    A(item, "id"), A(item, "stage"), A(item, "name"), S("allocationMethod"), S("allocationReason"), A(item, "allocationFactor"),
                    A(item, "isEstimated"), A(item, "estimationReason"), A(item, "dataQuality"), P("poolId"), P("poolVersion"), P("method"),
                    P("basisUnitCode"), P("basisValue"), P("totalBasis")
                };
            }));
        var legActivities = activities.Where(item => item.TryGetProperty("transportLeg", out var leg) && leg.ValueKind == JsonValueKind.Object)
            .Select(item => (Activity: item, Leg: item.GetProperty("transportLeg"))).ToArray();
        var transportCsv = Table.Create(["chain_name", "sequence", "activity_id", "origin", "destination", "mode", "vehicle_class", "fuel_type",
                "distance_source", "load_factor", "empty_return_ratio", "refrigerated", "transshipment", "custom_mode_description",
                "formula_inputs", "canonical_value", "canonical_unit", "factor_version_id", "factor_value", "allocation_factor", "evidence_sha256"],
            legActivities.OrderBy(item => A(item.Leg, "chainName"), StringComparer.Ordinal).ThenBy(item => item.Leg.GetProperty("sequence").GetInt32())
                .Select(item => new object?[]
                {
                    A(item.Leg, "chainName"), A(item.Leg, "sequence"), A(item.Activity, "id"), A(item.Leg, "origin"), A(item.Leg, "destination"),
                    A(item.Leg, "mode"), A(item.Leg, "vehicleClass"), A(item.Leg, "fuelType"), A(item.Leg, "distanceSource"), A(item.Leg, "loadFactor"),
                    A(item.Leg, "emptyReturnRatio"), A(item.Leg, "refrigerated"), A(item.Leg, "transshipment"), A(item.Leg, "customModeDescription"),
                    A(item.Activity, "formulaInputs"), A(item.Activity, "canonicalValue"), A(item.Activity, "canonicalUnitCode"),
                    A(item.Activity, "factorVersionId"), A(item.Activity, "factorValue"), A(item.Activity, "allocationFactor"), A(item.Activity, "evidenceSha256")
                }));
        var evidenceCsv = Table.Create(["activity_id", "document_id", "document_version_id", "version", "category", "file_name", "content_type",
                "size_bytes", "sha256", "scan_status", "scan_engine", "coverage_start", "coverage_end", "retention_locked_at", "matches_snapshot"],
            evidence.OrderBy(item => item.TargetId).ThenBy(item => item.DocumentVersionId).Select(item => new object?[]
            {
                item.TargetId, item.DocumentId, item.DocumentVersionId, item.VersionNumber, item.Category, item.OriginalFileName,
                item.ContentType, item.SizeBytes, item.Sha256, item.ScanStatus, $"{item.ScanEngine} {item.ScanEngineVersion}".Trim(),
                item.CoverageStart?.ToString("yyyy-MM-dd"), item.CoverageEnd?.ToString("yyyy-MM-dd"), item.RetentionLockedAt?.ToString("O"),
                item.MatchesReference == true
            }));
        var cycles = await db.InventoryReviewCycles.AsNoTracking().Where(item => item.InventoryProjectVersionId == run.ProjectVersionId)
            .OrderBy(item => item.CycleNumber).ToArrayAsync(cancellationToken);
        var validationCsv = Table.Create(["source", "code", "message", "detail"],
            warnings.Select(item => new object?[] { "calculation-warning", item.Code, item.Message, null })
                .Append(["data-quality-summary", null, null, run.DataQualitySummaryJson])
                .Concat(cycles.Where(item => item.CalculationRunId == run.Id).Select(item => new object?[]
                    { "submission-readiness-report", $"cycle-{item.CycleNumber}", "readinessReportSha256", item.ReadinessReportSha256 })));

        var findings = await db.InventoryReviewFindings.AsNoTracking().Where(item => item.InventoryProjectVersionId == run.ProjectVersionId)
            .OrderBy(item => item.CreatedAt).ThenBy(item => item.Id).ToArrayAsync(cancellationToken);
        var verifications = await db.InventoryVerifications.AsNoTracking().Where(item => item.InventoryProjectVersionId == run.ProjectVersionId)
            .OrderBy(item => item.RequestedAt).ThenBy(item => item.Id).ToArrayAsync(cancellationToken);
        var verificationIds = verifications.Select(item => item.Id).ToArray();
        var samples = await db.InventoryVerificationSamples.AsNoTracking().Where(item => verificationIds.Contains(item.VerificationId))
            .OrderBy(item => item.CreatedAt).ThenBy(item => item.Id).ToArrayAsync(cancellationToken);
        var project = await db.InventoryProjectVersions.AsNoTracking().SingleAsync(item => item.Id == run.ProjectVersionId, cancellationToken);
        var poolIds = activities.Select(item => item.TryGetProperty("allocationPool", out var pool) && pool.ValueKind == JsonValueKind.Object
            ? pool.GetProperty("poolId").GetGuid() : (Guid?)null).Where(id => id is not null).Select(id => id!.Value).Distinct().ToArray();
        var pcrIds = project.PcrVersionId is { } pcrId ? new[] { pcrId } : [];
        var supporting = new List<Dictionary<string, object?>>();
        foreach (var (type, ids) in new (string, Guid[])[]
                 {
                     (EvidenceTargetTypes.AllocationPool, poolIds), (EvidenceTargetTypes.CalculationRun, [run.Id]),
                     (EvidenceTargetTypes.PcrVersion, pcrIds), (EvidenceTargetTypes.VerificationSample, samples.Select(item => item.Id).ToArray())
                 })
        {
            supporting.AddRange((await EvidenceIndex.ReadAsync(db, type, ids, cancellationToken))
                .OrderBy(item => item.TargetId).ThenBy(item => item.DocumentVersionId).Select(item => new Dictionary<string, object?>
                {
                    ["targetType"] = type,
                    ["targetId"] = item.TargetId,
                    ["documentVersionId"] = item.DocumentVersionId,
                    ["version"] = item.VersionNumber,
                    ["category"] = item.Category,
                    ["fileName"] = item.OriginalFileName,
                    ["sha256"] = item.Sha256,
                    ["scanStatus"] = item.ScanStatus,
                    ["retentionLockedAt"] = item.RetentionLockedAt
                }));
        }
        var review = AuditWriter.Canonical(new Dictionary<string, object?>
        {
            ["note"] = "Review and verification process records as stored at generation time; they describe the inventory version, not calculation inputs.",
            ["workflowStatus"] = project.WorkflowStatus,
            ["publishedAt"] = project.PublishedAt,
            ["validUntil"] = project.ValidUntil?.ToString("yyyy-MM-dd"),
            ["revokedAt"] = project.RevokedAt,
            ["revocationReason"] = project.RevocationReason,
            ["cycles"] = cycles.Select(item => new Dictionary<string, object?>
            {
                ["cycleNumber"] = item.CycleNumber,
                ["submittedBy"] = item.SubmittedBy,
                ["submittedAt"] = item.SubmittedAt,
                ["readinessReportSha256"] = item.ReadinessReportSha256,
                ["calculationRunId"] = item.CalculationRunId,
                ["inputSha256"] = item.InputSha256,
                ["outcome"] = item.Outcome,
                ["decidedBy"] = item.DecidedBy,
                ["decidedAt"] = item.DecidedAt,
                ["decisionComment"] = item.DecisionComment
            }).ToArray(),
            ["findings"] = findings.Select(item => new Dictionary<string, object?>
            {
                ["id"] = item.Id,
                ["cycleNumber"] = item.CycleNumber,
                ["phase"] = item.Phase,
                ["severity"] = item.Severity,
                ["category"] = item.Category,
                ["targetType"] = item.TargetType,
                ["targetId"] = item.TargetId,
                ["description"] = item.Description,
                ["ownerUserId"] = item.OwnerUserId,
                ["dueDate"] = item.DueDate?.ToString("yyyy-MM-dd"),
                ["status"] = item.Status,
                ["response"] = item.Response,
                ["respondedBy"] = item.RespondedBy,
                ["respondedAt"] = item.RespondedAt,
                ["resolution"] = item.Resolution,
                ["resolvedBy"] = item.ResolvedBy,
                ["resolvedAt"] = item.ResolvedAt,
                ["createdBy"] = item.CreatedBy,
                ["createdAt"] = item.CreatedAt
            }).ToArray(),
            ["verifications"] = verifications.Select(item => new Dictionary<string, object?>
            {
                ["id"] = item.Id,
                ["verificationOrganization"] = item.VerificationOrganization,
                ["verifierQualification"] = item.VerifierQualification,
                ["engagementReference"] = item.EngagementReference,
                ["scope"] = item.Scope,
                ["verifierUserId"] = item.VerifierUserId,
                ["requestedBy"] = item.RequestedBy,
                ["requestedAt"] = item.RequestedAt,
                ["startedAt"] = item.StartedAt,
                ["samplingPlan"] = item.SamplingPlan,
                ["samplingRecords"] = item.SamplingRecords,
                ["samples"] = samples.Where(sample => sample.VerificationId == item.Id).Select(sample => new Dictionary<string, object?>
                {
                    ["id"] = sample.Id,
                    ["targetType"] = sample.TargetType,
                    ["targetId"] = sample.TargetId,
                    ["reason"] = sample.Reason,
                    ["procedure"] = sample.Procedure,
                    ["result"] = sample.Result,
                    ["createdBy"] = sample.CreatedBy,
                    ["createdAt"] = sample.CreatedAt,
                    ["removedBy"] = sample.RemovedBy,
                    ["removedAt"] = sample.RemovedAt
                }).ToArray(),
                ["checklistSummary"] = item.ChecklistSummary,
                ["conclusion"] = item.Conclusion,
                ["conclusionStatement"] = item.ConclusionStatement,
                ["statementSha256"] = item.StatementSha256,
                ["concludedAt"] = item.ConcludedAt
            }).ToArray(),
            ["supportingEvidence"] = supporting
        });

        var workbook = ExcelWorkbook.Create(
        [
            JsonSheet("計算資訊", info),
            lineCsv.Sheet("計算明細"), stageCsv.Sheet("階段小計"), factorCsv.Sheet("係數清單"),
            unitCsv.Sheet("單位換算"), allocationCsv.Sheet("分配"), transportCsv.Sheet("運輸路段"), evidenceCsv.Sheet("佐證索引"), validationCsv.Sheet("驗證報告")
        ]);

        var report = new StringBuilder()
            .Append("# 碳足跡計算查驗封存報告\n\n")
            .Append("本封存包由不可變的計算快照產生；內容可用 hashes.sha256 逐檔驗證。本報告不代表任何認證。\n\n")
            .Append($"- 計算版本：{run.Id:D}（建立於 {run.CreatedAt:O}）\n")
            .Append($"- 盤查版本：{run.ProjectVersionId:D}；盤查期間 {S("periodStart")} 至 {S("periodEnd")}\n")
            .Append($"- 功能單位：{S("functionalUnit")}；宣告單位：{S("declaredUnit")}；系統邊界：{S("systemBoundary")}\n")
            .Append($"- PCR：{run.PcrVersion}；公式規則：{run.RuleSetVersion}；GWP：{run.GwpVersion}；單位目錄：{run.UnitCatalogueVersion}；引擎：{run.EngineBuild}\n")
            .Append($"- 輸入快照 SHA-256：{run.InputSha256}\n\n")
            .Append($"## 結果\n\n產品總量：{run.ProductTotal.ToString(CultureInfo.InvariantCulture)} kgCO2e\n\n| 階段 | 排放量 |\n|---|---|\n");
        foreach (var summary in summaries)
            report.Append($"| {InventoryDisplayNames.Stage((LifecycleStage)summary.LifecycleStage)} | {summary.Emissions.ToString(CultureInfo.InvariantCulture)} |\n");
        report.Append($"\n## 內容\n\n活動 {activities.Length} 筆、計算明細 {orderedLines.Length} 筆、係數 {factorIds.Length} 個、佐證文件 {evidence.Count} 份、計算警示 {warnings.Length} 項、審查發現 {findings.Length} 項。\n")
            .Append($"\n盤查狀態（產生時）：{InventoryDisplayNames.WorkflowStatus(Enum.Parse<InventoryWorkflowStatus>(project.WorkflowStatus))}\n");

        return
        [
            ("archive-info.json", Utf8(info)),
            ("report.md", Utf8(report.ToString())),
            ("inventory-workbook.xlsx", workbook),
            ("calculation-lines.csv", Utf8(lineCsv.Csv())),
            ("stage-summaries.csv", Utf8(stageCsv.Csv())),
            ("factor-register.csv", Utf8(factorCsv.Csv())),
            ("unit-conversion-trace.csv", Utf8(unitCsv.Csv())),
            ("allocation-trace.csv", Utf8(allocationCsv.Csv())),
            ("transport-legs.csv", Utf8(transportCsv.Csv())),
            ("evidence-index.csv", Utf8(evidenceCsv.Csv())),
            ("validation-report.csv", Utf8(validationCsv.Csv())),
            ("review-records.json", Utf8(review))
        ];
    }

    private static ExcelSheet JsonSheet(string name, string json)
    {
        using var document = JsonDocument.Parse(json);
        return new ExcelSheet(name, document.RootElement.EnumerateObject()
            .Select(property => (IReadOnlyList<object?>)new object?[] { property.Name, property.Value.ToString() }).ToArray());
    }

    /// <summary>One tabular file: written as CSV and mirrored as a workbook sheet from the same rows.</summary>
    private sealed record Table(string[] Header, object?[][] Rows)
    {
        public static Table Create(string[] header, IEnumerable<object?[]> rows) =>
            new(header, rows.Select(row => row.Select(value => value is Enum ? (object?)value.ToString() : value).ToArray()).ToArray());

        public string Csv()
        {
            var builder = new StringBuilder().Append(string.Join(',', Header)).Append('\n');
            foreach (var row in Rows) builder.Append(string.Join(',', row.Select(value => Encode(value)))).Append('\n');
            return builder.ToString();
        }

        public ExcelSheet Sheet(string name) =>
            new(name, Rows.Select(row => (IReadOnlyList<object?>)row).Prepend(Header.Cast<object?>().ToArray()).ToArray());
    }

    private static byte[] Utf8(string text) => new UTF8Encoding(false).GetBytes(text);
}
