using System.Text;
using CarbonFootprint.Application.Exports;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Evidence;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static CarbonFootprint.Application.Exports.SpreadsheetCsv;

namespace CarbonFootprint.Infrastructure.Governance;

public sealed class RunReportService(CarbonFootprintDbContext db, IOperationAuthorizer authorizer, IOrganizationScope scope) : IRunReports
{
    private const string Csv = "text/csv; charset=utf-8";

    public async Task<ExportOutcome> ExportInventoryCsvAsync(OperationContext context, Guid runId, CancellationToken cancellationToken)
    {
        var (status, run, pcr) = await OpenAsync(context, runId, cancellationToken);
        if (run is null || pcr is null) return new ExportOutcome(status);
        var project = await db.InventoryProjectVersions.SingleAsync(
            item => item.Id == run.ProjectVersionId,
            cancellationToken);
        var lines = await db.CalculationLineItems.AsNoTracking()
            .Where(item => item.CalculationRunId == run.Id)
            .OrderBy(item => item.LifecycleStage)
            .ThenBy(item => item.ActivityId)
            .ToArrayAsync(cancellationToken);
        var roundingDecimalPlaces = Math.Clamp(pcr.RoundingDecimalPlaces, 0, 12);
        var builder = new StringBuilder();
        builder.AppendLine("run_id,input_sha256,workflow_status,pcr_version,functional_unit,stage,activity_id,formula_id,activity_value,activity_unit,factor_version_id,factor_value,factor_unit,allocation_factor,emissions,emissions_unit,reported_emissions,cutoff_threshold_percent,rounding_decimal_places,reporting_requirements");
        foreach (var line in lines)
        {
            builder.AppendLine(string.Join(",",
                Encode(run.Id),
                Encode(run.InputSha256),
                Encode(project.WorkflowStatus),
                Encode(run.PcrVersion),
                Encode(pcr.FunctionalUnit),
                Encode(((LifecycleStage)line.LifecycleStage).ToString()),
                Encode(line.ActivityId),
                Encode(line.FormulaId),
                Encode(line.CanonicalActivityValue),
                Encode(line.ActivityUnitCode),
                Encode(line.FactorVersionId),
                Encode(line.FactorValue),
                Encode(line.FactorUnit),
                Encode(line.AllocationFactor),
                Encode(line.Emissions),
                Encode(line.EmissionsUnitCode),
                Encode(line.Emissions, $"F{roundingDecimalPlaces}"),
                Encode(pcr.CutoffThresholdPercent),
                Encode(roundingDecimalPlaces),
                Encode(pcr.ReportingRequirements)));
        }

        await AuditAsync(context, "report.inventory-exported", run.Id, null, cancellationToken);
        return Succeeded(new ExportFile(WithUtf8Bom(builder.ToString()), Csv, $"inventory-{run.Id:N}.csv"));
    }

    public async Task<ExportOutcome> ExportEvidenceIndexCsvAsync(OperationContext context, Guid runId, CancellationToken cancellationToken)
    {
        var (status, run, _) = await OpenAsync(context, runId, cancellationToken);
        if (run is null) return new ExportOutcome(status);
        var references = CanonicalManifest.ReadEvidenceReferences(run.CanonicalInputManifest, run.InputSha256);
        var evidenceFiles = await EvidenceIndex.ReadAsync(db, EvidenceTargetTypes.Activity, references.Keys.ToArray(), cancellationToken,
            run.CreatedAt, references);
        var builder = new StringBuilder(
            "run_id,activity_id,file_name,content_type,size_bytes,sha256,scan_status,object_key,document_id,document_version_id,version,category,scan_engine,retention_locked_at,matches_snapshot\r\n");
        foreach (var evidence in evidenceFiles)
        {
            builder.AppendLine(string.Join(",",
                Encode(run.Id),
                Encode(evidence.TargetId),
                Encode(evidence.OriginalFileName),
                Encode(evidence.ContentType),
                Encode(evidence.SizeBytes),
                Encode(evidence.Sha256),
                Encode(evidence.ScanStatus),
                Encode(evidence.ObjectKey),
                Encode(evidence.DocumentId),
                Encode(evidence.DocumentVersionId),
                Encode(evidence.VersionNumber),
                Encode(evidence.Category),
                Encode($"{evidence.ScanEngine} {evidence.ScanEngineVersion}".Trim()),
                Encode(evidence.RetentionLockedAt?.ToString("O")),
                Encode(evidence.MatchesReference == true)));
        }

        await AuditAsync(context, "report.evidence-index-exported", run.Id, null, cancellationToken);
        return Succeeded(new ExportFile(WithUtf8Bom(builder.ToString()), Csv, $"evidence-index-{run.Id:N}.csv"));
    }

    public async Task<ExportOutcome> ExportManifestAsync(OperationContext context, Guid runId, CancellationToken cancellationToken)
    {
        var (status, run, _) = await OpenAsync(context, runId, cancellationToken);
        if (run is null) return new ExportOutcome(status);
        await AuditAsync(context, "report.manifest-exported", run.Id, null, cancellationToken);
        return Succeeded(new ExportFile(Encoding.UTF8.GetBytes(run.CanonicalInputManifest), "application/json; charset=utf-8",
            $"calculation-manifest-{run.Id:N}.json"));
    }

    public async Task<ExportOutcome> ExportVerificationArchiveAsync(
        OperationContext context, Guid runId, DateTimeOffset? cutoffTimestamp, Guid? cutoffId, CancellationToken cancellationToken)
    {
        var (status, run, _) = await OpenAsync(context, runId, cancellationToken);
        if (run is null) return new ExportOutcome(status);
        try
        {
            var artifact = await new AuditArchive(db, scope).BuildAsync(runId, cancellationToken, cutoffTimestamp, cutoffId);
            if (artifact is null) return new ExportOutcome(OperationStatus.NotFound);
            await AuditAsync(context, "report.verification-archive-exported", runId,
                new Dictionary<string, object?>
                {
                    ["auditArtifactSha256"] = artifact.AuditJsonSha256,
                    ["archiveSha256"] = artifact.ArchiveSha256,
                    ["archiveSchemaVersion"] = "verification-archive-v2",
                    ["cutoffTimestamp"] = artifact.CutoffTimestamp,
                    ["cutoffId"] = artifact.CutoffId
                }, cancellationToken);
            return Succeeded(new ExportFile(artifact.Bytes, "application/zip", $"verification-{runId:N}.zip", artifact.ArchiveSha256));
        }
        catch (InvalidOperationException) { return new ExportOutcome(OperationStatus.Conflict); }
        catch (ArgumentException) { return new ExportOutcome(OperationStatus.BadRequest); }
    }

    /// <summary>Returns the run only when the caller may export it and its stored snapshot is intact; otherwise the status explains why.</summary>
    private async Task<(OperationStatus Status, CalculationRunRecord? Run, CanonicalManifest.ReportingRules? Rules)> OpenAsync(
        OperationContext context, Guid runId, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.ViewInventory, requireMfa: true)) return (OperationStatus.Forbidden, null, null);
        var run = await db.CalculationRuns.AsNoTracking().SingleOrDefaultAsync(item => item.Id == runId, cancellationToken);
        if (run is null) return (OperationStatus.NotFound, null, null);
        return CalculationRunIntegrity.TryReadRules(run, out var rules)
            ? (OperationStatus.Succeeded, run, rules)
            : (OperationStatus.Conflict, null, null);
    }

    private async Task AuditAsync(
        OperationContext context, string action, Guid runId, IReadOnlyDictionary<string, object?>? metadata, CancellationToken cancellationToken)
    {
        var organizationId = scope.OrganizationId ?? throw new InvalidOperationException("缺少組織範圍。");
        new AuditWriter(db).Append(action, "CalculationRun", runId, organizationId, context.ActorId, null, null,
            "Authorized report export; no resource state mutation", context.CorrelationId, context.SessionReference,
            operation: "export", metadata: metadata);
        await db.SaveChangesAsync(cancellationToken);
    }

    private static ExportOutcome Succeeded(ExportFile file) => new(OperationStatus.Succeeded, file);

    private static byte[] WithUtf8Bom(string value) => [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(value)];
}
