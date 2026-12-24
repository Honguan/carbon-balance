using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Persistence;
using CarbonFootprint.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using System.Text.Json;

namespace CarbonFootprint.Web.Pages;

/// <summary>Lifecycle activities and their evidence, one stage per page.</summary>
public sealed class WorkspaceLifecycleModel(WorkspaceShell shell, IActivityData activities) : WorkspacePageModel(shell, "lifecycle")
{
    [BindProperty(SupportsGet = true)]
    public Guid? ActivityId { get; set; }

    /// <summary>Search filter of the offered emission factors.</summary>
    [BindProperty(SupportsGet = true)]
    public string? FactorQuery { get; set; }

    public PcrVersionRecord? SelectedPcr { get; private set; }

    /// <summary>Active activities of the selected stage.</summary>
    public IReadOnlyList<ActivityDataRecord> Activities { get; private set; } = [];

    public ActivityDataRecord? EditingActivity { get; private set; }

    public IReadOnlyList<EvidenceIndexRow> EvidenceFiles { get; private set; } = [];

    public IReadOnlyDictionary<Guid, EmissionFactorVersionRecord> ReferencedFactors { get; private set; } =
        new Dictionary<Guid, EmissionFactorVersionRecord>();

    public IReadOnlyList<EmissionFactorVersionRecord> SelectableFactors { get; private set; } = [];

    public int SelectableFactorTotal { get; private set; }

    public IReadOnlyList<AllocationPoolOption> AllocationPoolOptions { get; private set; } = [];

    public IReadOnlyList<UnitRecord> Units { get; private set; } = [];

    public override async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        var normalizedStage = NormalizeStageSlug(Stage);
        if (!string.Equals(Stage, normalizedStage, StringComparison.Ordinal))
        {
            return RedirectToPage(new { section = Section, stage = normalizedStage, projectVersionId = ProjectVersionId });
        }
        var result = await base.OnGetAsync(cancellationToken);
        if (ActivityId.HasValue && EditingActivity is null)
        {
            return NotFound();
        }
        if (result is PageResult && EditingActivity is { } activity)
        {
            FillEditor(activity);
        }
        return result;
    }

    public async Task<IActionResult> OnPostAddActivityAsync(
        Guid inventoryProjectVersionId,
        LifecycleStage lifecycleStage,
        ActivityDataKind activityKind,
        string activityName,
        string activityNameOther,
        string supplierOrScenario,
        string equipmentCategory,
        string equipmentCategoryOther,
        string dataSourceType,
        string dataSourceTypeOther,
        string dataProviderType,
        string dataProviderOther,
        string collectionMethod,
        string collectionMethodOther,
        string sourceReference,
        decimal? rawValue,
        decimal? transportDistanceKm,
        decimal? transportWeightKg,
        decimal? useLifetime,
        decimal? useFrequency,
        decimal? useConsumptionPerUse,
        string rawUnitCode,
        string canonicalUnitCode,
        Guid factorVersionId,
        decimal? allocationFactor,
        bool isEstimated,
        string activityEstimationReason,
        string dataQuality,
        CancellationToken cancellationToken,
        Guid? activityId = null, Guid? allocationPoolId = null, CarbonFootprint.Domain.Modules.Transport.TransportLeg? transportLeg = null, CarbonFootprint.Domain.Modules.Quality.DataQualityAssessment? qualityAssessment = null)
        => await CompleteAsync(await activities.SaveAsync(Operation(), new ActivityInput(
                inventoryProjectVersionId, lifecycleStage, activityKind, activityName, activityNameOther, supplierOrScenario,
                equipmentCategory, equipmentCategoryOther, dataSourceType, dataSourceTypeOther, dataProviderType, dataProviderOther,
                collectionMethod, collectionMethodOther, sourceReference, rawValue, transportDistanceKm, transportWeightKg,
                useLifetime, useFrequency, useConsumptionPerUse, rawUnitCode, canonicalUnitCode, factorVersionId, allocationFactor,
                isEstimated, activityEstimationReason, dataQuality, allocationPoolId, transportLeg, qualityAssessment), activityId, cancellationToken),
            cancellationToken);

    public async Task<IActionResult> OnPostRemoveActivityAsync(Guid activityId, CancellationToken cancellationToken)
    {
        var result = await activities.RetireAsync(Operation(), activityId, cancellationToken);
        // Removal is a single-button post: a lost race answers 409 without re-rendering the page.
        return result.Status == OperationStatus.Conflict
            ? StatusCode(StatusCodes.Status409Conflict)
            : await CompleteAsync(result, cancellationToken);
    }

    public async Task<IActionResult> OnPostUploadEvidenceAsync(
        Guid activityDataId,
        IFormFile evidenceFile, string? evidenceCategory,
        CancellationToken cancellationToken)
    {
        await using var content = evidenceFile is { Length: > 0 } ? evidenceFile.OpenReadStream() : null;
        return await CompleteAsync(await activities.AttachEvidenceAsync(Operation(), activityDataId,
                new EvidenceUpload(content, evidenceFile?.Length ?? 0, evidenceFile?.FileName ?? string.Empty, evidenceFile?.ContentType ?? string.Empty, evidenceCategory),
                cancellationToken),
            cancellationToken);
    }

    protected override async Task LoadSectionAsync(CancellationToken cancellationToken)
    {
        var queries = new WorkspaceQueries(Db);
        Units = await queries.ListUnitsAsync(ProjectVersionId, cancellationToken);
        if (ProjectVersionId is not { } projectId)
        {
            return;
        }
        SelectedPcr = await queries.FindPcrAsync(SelectedProject?.PcrVersionId, cancellationToken);
        var data = await queries.LoadStageAsync(
            projectId, Stage is null ? null : StageFromSlug(Stage), CanEditInventory ? ActivityId : null, FactorQuery, cancellationToken);
        Activities = data.Activities;
        EditingActivity = data.EditingActivity;
        EvidenceFiles = data.Evidence;
        ReferencedFactors = data.ReferencedFactors;
        SelectableFactors = data.SelectableFactors;
        SelectableFactorTotal = data.SelectableFactorTotal;
        AllocationPoolOptions = await queries.ListAllocationPoolsAsync(projectId, cancellationToken);
    }

    private void FillEditor(ActivityDataRecord activity)
    {
        var values = new Dictionary<string, string?>
        {
            ["activityId"] = activity.Id.ToString(),
            ["activityKind"] = activity.ActivityKind,
            ["activityName"] = "__other__",
            ["activityNameOther"] = activity.Name,
            ["equipmentCategory"] = "__other__",
            ["equipmentCategoryOther"] = activity.EquipmentCategory,
            ["dataSourceType"] = "__other__",
            ["dataSourceTypeOther"] = activity.DataSourceType,
            ["dataProviderType"] = "__other__",
            ["dataProviderOther"] = activity.DataProvider,
            ["collectionMethod"] = "__other__",
            ["collectionMethodOther"] = activity.CollectionMethod,
            ["supplierOrScenario"] = activity.SupplierOrScenario.Split("計算基礎：", 2, StringSplitOptions.None)[0].TrimEnd('｜'),
            ["sourceReference"] = activity.SourceReference,
            ["rawValue"] = activity.RawValue.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["rawUnitCode"] = activity.RawUnitCode,
            ["canonicalUnitCode"] = activity.CanonicalUnitCode,
            ["factorVersionId"] = activity.FactorVersionId.ToString(),
            ["allocationFactor"] = activity.AllocationFactor.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["isEstimated"] = activity.IsEstimated ? "true" : "false",
            ["activityEstimationReason"] = activity.EstimationReason,
            ["dataQuality"] = activity.DataQuality
        };
        using var inputs = JsonDocument.Parse(activity.FormulaInputsJson);
        foreach (var (input, field) in new[] { ("distanceKm", "transportDistanceKm"), ("weightKg", "transportWeightKg"),
            ("lifetime", "useLifetime"), ("frequency", "useFrequency"), ("consumptionPerUse", "useConsumptionPerUse") })
        {
            if (inputs.RootElement.TryGetProperty(input, out var value))
            {
                values[field] = value.GetRawText();
            }
        }
        foreach (var (key, value) in values)
        {
            ModelState.SetModelValue(key, value, value);
        }
    }

    private static LifecycleStage StageFromSlug(string slug) => slug switch
    {
        "manufacturing" => LifecycleStage.Manufacturing,
        "distribution" => LifecycleStage.Distribution,
        "use" => LifecycleStage.Use,
        "end-of-life" => LifecycleStage.EndOfLife,
        _ => LifecycleStage.RawMaterial
    };

    private static string NormalizeStageSlug(string? stage) => stage?.Trim().ToLowerInvariant() switch
    {
        "raw-material" => "raw-material",
        "manufacturing" => "manufacturing",
        "distribution" => "distribution",
        "use" => "use",
        "end-of-life" => "end-of-life",
        _ => "raw-material"
    };
}
