using CarbonFootprint.Application.Calculations;
using CarbonFootprint.Application.Exports;
using CarbonFootprint.Application.Governance;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Application.Readiness;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Persistence;
using CarbonFootprint.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Web.Pages;

/// <summary>Calculation runs, results, export and submission of the selected inventory.</summary>
public sealed class WorkspaceCalculationModel(
    WorkspaceShell shell,
    IInventoryCalculation calculation,
    IInventoryWorkflow workflow,
    IInventoryReadiness readiness,
    IInventoryExport export) : WorkspacePageModel(shell, "calculation")
{
    /// <summary>Why the selected inventory cannot be calculated now; null when it can.</summary>
    public string? CalculateBlocker { get; private set; }

    public PcrVersionRecord? SelectedPcr { get; private set; }

    public ReadinessReport? Readiness { get; private set; }

    public int SavedStageCount { get; private set; }
    public bool HasRun { get; private set; }

    public IReadOnlyList<CalculationRunRecord> Runs { get; private set; } = [];

    public CanonicalManifest.ReportingRules? LatestReportingRules { get; private set; }

    public IReadOnlyList<CalculationLineRecord> LatestLines { get; private set; } = [];

    public int LatestLineTotal { get; private set; }

    public IReadOnlyList<CalculationWarningRecord> LatestWarnings { get; private set; } = [];

    public CalculationRunDifference? LatestDifference { get; private set; }

    public bool? LatestManifestHashValid { get; private set; }

    public IReadOnlySet<Guid> CurrentRunProjectIds { get; private set; } = new HashSet<Guid>();

    public IReadOnlySet<Guid> PendingFormulaRunProjectIds { get; private set; } = new HashSet<Guid>();

    public async Task<IActionResult> OnPostCalculateAsync(Guid inventoryProjectVersionId, CancellationToken cancellationToken) =>
        await CompleteAsync(await calculation.CalculateAsync(Operation(), inventoryProjectVersionId, cancellationToken),
            cancellationToken, inventoryProjectVersionId);

    public async Task<IActionResult> OnPostSubmitInventoryAsync(Guid inventoryProjectVersionId, uint rowVersion,
        CancellationToken cancellationToken) =>
        await CompleteAsync(
            await workflow.SubmitAsync(Operation(), inventoryProjectVersionId, rowVersion, ReadAcknowledgements(), cancellationToken),
            cancellationToken, inventoryProjectVersionId);

    public async Task<IActionResult> OnGetExportExcelAsync(
        Guid projectVersionId,
        CancellationToken cancellationToken,
        Guid? runId = null)
    {
        var result = await export.ExportExcelAsync(Operation(), projectVersionId, runId, cancellationToken);
        return result.Status switch
        {
            OperationStatus.Succeeded => File(result.File!.Content, result.File.ContentType, result.File.FileName),
            OperationStatus.Forbidden => Forbid(),
            OperationStatus.NotFound => NotFound(),
            OperationStatus.Conflict => RunExportValidation.ConflictResult(),
            _ => BadRequest()
        };
    }

    public async Task<IActionResult> OnGetReadinessAsync(Guid projectVersionId, CancellationToken cancellationToken)
    {
        if (!await IsAllowedAsync(OrganizationPermission.ViewInventory) || !await IsMfaEnabledAsync())
        {
            return Forbid();
        }
        var project = await Db.InventoryProjectVersions.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == projectVersionId, cancellationToken);
        if (project is null)
        {
            return NotFound();
        }
        var report = await readiness.BuildReportAsync(project.Id, [], cancellationToken);
        return new JsonResult(new
        {
            canSubmit = report.CanSubmit,
            blockingCount = report.BlockingCount,
            asOf = report.AsOf,
            sha256 = report.Sha256(),
            findings = report.Findings
        });
    }

    protected override async Task LoadSectionAsync(CancellationToken cancellationToken)
    {
        CalculateBlocker = !IsSelectedProjectEditable ? "盤查已送審或鎖定，只有草稿與退回補正狀態可以計算。"
            : !HasVerifiedMfa ? "須以雙因素驗證登入。"
            : !await IsAllowedAsync(OrganizationPermission.CreateCalculationRun) ? "您的角色沒有計算權限。"
            : null;
        if (ProjectVersionId is not { } projectId)
        {
            return;
        }

        var queries = new WorkspaceQueries(Db);
        SelectedPcr = await queries.FindPcrAsync(SelectedProject?.PcrVersionId, cancellationToken);
        SavedStageCount = await queries.CountStagesWithActivitiesAsync(projectId, cancellationToken);
        var projectRuns = Db.CalculationRuns.AsNoTracking().Where(item => item.ProjectVersionId == projectId);
        HasRun = await projectRuns.AnyAsync(cancellationToken);
        if (HasRun && await projectRuns.AnyAsync(
                item => item.RuleSetVersion == InventoryReadinessService.PendingStageFormulaRuleSetVersion, cancellationToken))
        {
            PendingFormulaRunProjectIds = new HashSet<Guid> { projectId };
        }

        var assessment = await readiness.AssessAsync(projectId, [], cancellationToken);
        Readiness = assessment.Report;
        if (assessment.CurrentRunError is null)
        {
            CurrentRunProjectIds = new HashSet<Guid> { projectId };
        }

        var results = await queries.LoadCalculationResultsAsync(projectId, cancellationToken);
        Runs = results.Runs;
        LatestReportingRules = results.ReportingRules;
        LatestManifestHashValid = results.ManifestHashValid;
        LatestLines = results.Lines;
        LatestLineTotal = results.LineTotal;
        LatestWarnings = results.Warnings;
        LatestDifference = results.Difference;
    }

    private IReadOnlyList<ReadinessAcknowledgement> ReadAcknowledgements()
    {
        const int maxJustificationLength = 2000;
        if (!Request.HasFormContentType)
        {
            return [];
        }
        return Request.Form["acknowledge"]
            .Select(value => value?.Split('|', 2))
            .Where(parts => parts is { Length: 2 })
            .Select(parts =>
            {
                var justification = Request.Form[$"justification_{parts![0]}|{parts[1]}"].ToString().Trim();
                return new ReadinessAcknowledgement(
                    parts[0],
                    parts[1],
                    justification.Length > maxJustificationLength ? justification[..maxJustificationLength] : justification);
            })
            .ToArray();
    }
}
