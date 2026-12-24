using static CarbonFootprint.Application.Exports.SpreadsheetCsv;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using CarbonFootprint.Domain.Modules.Evidence;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Persistence;
using CarbonFootprint.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Web.Pages;

[Authorize]
public sealed class ReportsModel : PageModel
{
    public const int PageSize = 20;

    private readonly CarbonFootprintDbContext _dbContext;
    private readonly IAuthorizationService _authorizationService;
    private readonly IOrganizationScope _organizationScope;

    public ReportsModel(
        CarbonFootprintDbContext dbContext,
        IAuthorizationService authorizationService,
        IOrganizationScope organizationScope)
    {
        _dbContext = dbContext;
        _authorizationService = authorizationService;
        _organizationScope = organizationScope;
    }

    [BindProperty(SupportsGet = true)] public int RunPage { get; set; } = 1;
    public int RunPageCount { get; private set; } = 1;
    public int RunTotal { get; private set; }
    public IReadOnlyList<CalculationRunRecord> Runs { get; private set; } = [];
    public IReadOnlySet<Guid> InvalidRunIds { get; private set; } = new HashSet<Guid>();
    public bool CanExport { get; private set; }

    public IReadOnlyDictionary<Guid, CanonicalManifest.ReportingRules> PcrRulesByRunId { get; private set; } =
        new Dictionary<Guid, CanonicalManifest.ReportingRules>();

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        CanExport = await CanViewAsync();
        if (_organizationScope.OrganizationId.HasValue)
        {
            RunTotal = await _dbContext.CalculationRuns.CountAsync(cancellationToken);
            RunPageCount = Math.Max(1, (RunTotal + PageSize - 1) / PageSize);
            RunPage = Math.Clamp(RunPage, 1, RunPageCount);
            Runs = await _dbContext.CalculationRuns.AsNoTracking()
                .OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.Id)
                .Skip((RunPage - 1) * PageSize).Take(PageSize)
                .ToArrayAsync(cancellationToken);
            var rules = new Dictionary<Guid, CanonicalManifest.ReportingRules>();
            var invalidRunIds = new HashSet<Guid>();
            foreach (var run in Runs)
            {
                if (RunExportValidation.TryReadRules(run, out var rule))
                {
                    rules.Add(run.Id, rule);
                }
                else
                {
                    invalidRunIds.Add(run.Id);
                }
            }
            PcrRulesByRunId = rules;
            InvalidRunIds = invalidRunIds;
        }
    }

    public async Task<IActionResult> OnPostInventoryCsvAsync(Guid runId, CancellationToken cancellationToken)
    {
        if (!await CanViewAsync())
        {
            return Forbid();
        }

        var run = await _dbContext.CalculationRuns.SingleOrDefaultAsync(item => item.Id == runId, cancellationToken);
        if (run is null)
        {
            return NotFound();
        }

        if (!RunExportValidation.TryReadRules(run, out var pcr))
        {
            return RunExportValidation.ConflictResult();
        }
        var project = await _dbContext.InventoryProjectVersions.SingleAsync(
            item => item.Id == run.ProjectVersionId,
            cancellationToken);
        var lines = await _dbContext.CalculationLineItems.AsNoTracking()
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

        await AddExportAuditAsync("report.inventory-exported", run.Id, cancellationToken);
        return File(WithUtf8Bom(builder.ToString()), "text/csv; charset=utf-8", $"inventory-{run.Id:N}.csv");
    }

    public async Task<IActionResult> OnPostEvidenceIndexCsvAsync(Guid runId, CancellationToken cancellationToken)
    {
        if (!await CanViewAsync())
        {
            return Forbid();
        }

        var run = await _dbContext.CalculationRuns.SingleOrDefaultAsync(item => item.Id == runId, cancellationToken);
        if (run is null)
        {
            return NotFound();
        }

        if (!RunExportValidation.TryReadRules(run, out _))
        {
            return RunExportValidation.ConflictResult();
        }
        var references = CanonicalManifest.ReadEvidenceReferences(run.CanonicalInputManifest, run.InputSha256);
        var evidenceFiles = await EvidenceIndex.ReadAsync(_dbContext, EvidenceTargetTypes.Activity, references.Keys.ToArray(), cancellationToken,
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

        await AddExportAuditAsync("report.evidence-index-exported", run.Id, cancellationToken);
        return File(WithUtf8Bom(builder.ToString()), "text/csv; charset=utf-8", $"evidence-index-{run.Id:N}.csv");
    }

    public async Task<IActionResult> OnPostManifestAsync(Guid runId, CancellationToken cancellationToken)
    {
        if (!await CanViewAsync())
        {
            return Forbid();
        }

        var run = await _dbContext.CalculationRuns.SingleOrDefaultAsync(item => item.Id == runId, cancellationToken);
        if (run is null)
        {
            return NotFound();
        }

        if (!RunExportValidation.TryReadRules(run, out _))
        {
            return RunExportValidation.ConflictResult();
        }
        await AddExportAuditAsync("report.manifest-exported", run.Id, cancellationToken);
        return File(
            Encoding.UTF8.GetBytes(run.CanonicalInputManifest),
            "application/json; charset=utf-8",
            $"calculation-manifest-{run.Id:N}.json");
    }

    private async Task<bool> CanViewAsync()
    {
        var result = await _authorizationService.AuthorizeAsync(
            User,
            resource: null,
            new OrganizationPermissionRequirement(OrganizationPermission.ViewInventory));
        if (!result.Succeeded)
        {
            return false;
        }

        var mfaResult = await _authorizationService.AuthorizeAsync(
            User,
            resource: null,
            new MfaEnabledRequirement());
        return mfaResult.Succeeded;
    }

    public async Task<IActionResult> OnPostVerificationArchiveAsync(Guid runId, CancellationToken cancellationToken,
        DateTimeOffset? cutoffTimestamp = null, Guid? cutoffId = null)
    {
        if (!await CanViewAsync()) return Forbid();
        var run = await _dbContext.CalculationRuns.AsNoTracking().SingleOrDefaultAsync(item => item.Id == runId, cancellationToken);
        if (run is null) return NotFound();
        if (!RunExportValidation.TryReadRules(run, out _)) return RunExportValidation.ConflictResult();
        try
        {
            var artifact = await new AuditArchive(_dbContext, _organizationScope).BuildAsync(runId, cancellationToken, cutoffTimestamp, cutoffId);
            if (artifact is null) return NotFound();
            await AddExportAuditAsync("report.verification-archive-exported", runId, cancellationToken,
                new Dictionary<string, object?>
                {
                    ["auditArtifactSha256"] = artifact.AuditJsonSha256,
                    ["archiveSha256"] = artifact.ArchiveSha256,
                    ["archiveSchemaVersion"] = "verification-archive-v2",
                    ["cutoffTimestamp"] = artifact.CutoffTimestamp,
                    ["cutoffId"] = artifact.CutoffId
                });
            Response.Headers["X-Archive-Sha256"] = artifact.ArchiveSha256;
            return File(artifact.Bytes, "application/zip", $"verification-{runId:N}.zip");
        }
        catch (InvalidOperationException) { return RunExportValidation.ConflictResult(); }
        catch (ArgumentException) { return BadRequest(); }
    }

    private async Task AddExportAuditAsync(string action, Guid runId, CancellationToken cancellationToken,
        IReadOnlyDictionary<string, object?>? metadata = null)
    {
        var organizationId = _organizationScope.OrganizationId
            ?? throw new InvalidOperationException("缺少組織範圍。");
        var actorId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var parsed)
            ? parsed
            : (Guid?)null;
        new AuditWriter(_dbContext).Append(action, "CalculationRun", runId, organizationId, actorId, null, null,
            "Authorized report export; no resource state mutation", HttpContext.TraceIdentifier,
            AuditWriter.RequestSessionReference(HttpContext), operation: "export", metadata: metadata);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private static byte[] WithUtf8Bom(string value) =>
        [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(value)];
}

internal static class RunExportValidation
{
    public static bool TryReadRules(CalculationRunRecord run, out CanonicalManifest.ReportingRules rules) =>
        CalculationRunIntegrity.TryReadRules(run, out rules);

    public static ObjectResult ConflictResult() => new(
        "此計算版本的輸入快照雜湊不符或格式不受支援，暫停匯出。請由管理者檢查原始資料與修復紀錄；本次操作未變更任何資料。")
    {
        StatusCode = StatusCodes.Status409Conflict
    };
}
