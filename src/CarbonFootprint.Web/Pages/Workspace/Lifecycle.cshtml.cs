using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Persistence;
using CarbonFootprint.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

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

    [BindProperty(SupportsGet = true)]
    public int ActivityPage { get; set; } = 1;

    public int ActivityPages => Math.Max(1, (ActivityTotal + WorkspaceQueries.ActivityPageSize - 1) / WorkspaceQueries.ActivityPageSize);

    /// <summary>Number of active activities of the selected stage, on all pages.</summary>
    public int ActivityTotal { get; private set; }

    /// <summary>Emissions of the whole stage; null when an activity's factor version is missing.</summary>
    public decimal? StageEmissions { get; private set; }

    /// <summary>One page of the selected stage's active activities.</summary>
    public IReadOnlyList<ActivityDataRecord> Activities { get; private set; } = [];

    public ActivityDataRecord? EditingActivity { get; private set; }

    public IReadOnlyList<EvidenceIndexRow> EvidenceFiles { get; private set; } = [];

    public IReadOnlyDictionary<Guid, EmissionFactorVersionRecord> ReferencedFactors { get; private set; } =
        new Dictionary<Guid, EmissionFactorVersionRecord>();

    public IReadOnlyList<EmissionFactorVersionRecord> SelectableFactors { get; private set; } = [];

    public int SelectableFactorTotal { get; private set; }

    public IReadOnlyList<AllocationPoolOption> AllocationPoolOptions { get; private set; } = [];

    public IReadOnlyList<CarbonFootprint.Domain.Modules.Calculations.ManagedFormula> ManagedFormulas { get; private set; } = [];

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
        Guid? activityId = null, Guid? allocationPoolId = null, CarbonFootprint.Domain.Modules.Transport.TransportLeg? transportLeg = null, CarbonFootprint.Domain.Modules.Quality.DataQualityAssessment? qualityAssessment = null,
        Guid? managedFormulaId = null, Dictionary<string, decimal?>? managedInputs = null)
        => await CompleteAsync(await activities.SaveAsync(Operation(), new ActivityInput(
                inventoryProjectVersionId, lifecycleStage, activityKind, activityName, activityNameOther, supplierOrScenario,
                equipmentCategory, equipmentCategoryOther, dataSourceType, dataSourceTypeOther, dataProviderType, dataProviderOther,
                collectionMethod, collectionMethodOther, sourceReference, rawValue, transportDistanceKm, transportWeightKg,
                useLifetime, useFrequency, useConsumptionPerUse, rawUnitCode, canonicalUnitCode, factorVersionId, allocationFactor,
                isEstimated, activityEstimationReason, dataQuality, allocationPoolId, transportLeg, qualityAssessment,
                managedFormulaId, managedFormulaId is null ? null : managedInputs), activityId, cancellationToken),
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
            projectId, Stage is null ? null : StageFromSlug(Stage), CanEditInventory ? ActivityId : null, FactorQuery, ActivityPage, cancellationToken);
        Activities = data.Activities;
        ActivityTotal = data.ActivityTotal;
        ActivityPage = data.ActivityPage;
        StageEmissions = data.StageEmissions;
        EditingActivity = data.EditingActivity;
        EvidenceFiles = data.Evidence;
        ReferencedFactors = data.ReferencedFactors;
        SelectableFactors = data.SelectableFactors;
        SelectableFactorTotal = data.SelectableFactorTotal;
        ManagedFormulas = await queries.ListManagedFormulasAsync(cancellationToken);
        AllocationPoolOptions = await queries.ListAllocationPoolsAsync(projectId, cancellationToken);
    }

    private void FillEditor(ActivityDataRecord activity)
    {
        var input = ActivityInputs.From(activity);
        static string? Text(decimal? value) => value?.ToString("0.############################", System.Globalization.CultureInfo.InvariantCulture);
        var values = new Dictionary<string, string?>
        {
            ["activityId"] = activity.Id.ToString(),
            ["activityKind"] = activity.ActivityKind,
            ["activityName"] = "__other__",
            ["activityNameOther"] = input.ActivityName,
            ["equipmentCategory"] = "__other__",
            ["equipmentCategoryOther"] = input.EquipmentCategory,
            ["dataSourceType"] = "__other__",
            ["dataSourceTypeOther"] = input.DataSourceType,
            ["dataProviderType"] = "__other__",
            ["dataProviderOther"] = input.DataProviderType,
            ["collectionMethod"] = "__other__",
            ["collectionMethodOther"] = input.CollectionMethod,
            ["supplierOrScenario"] = input.SupplierOrScenario,
            ["sourceReference"] = input.SourceReference,
            ["rawValue"] = Text(activity.RawValue),
            ["transportDistanceKm"] = Text(input.TransportDistanceKm),
            ["transportWeightKg"] = Text(input.TransportWeightKg),
            ["useLifetime"] = Text(input.UseLifetime),
            ["useFrequency"] = Text(input.UseFrequency),
            ["useConsumptionPerUse"] = Text(input.UseConsumptionPerUse),
            ["rawUnitCode"] = input.RawUnitCode,
            ["canonicalUnitCode"] = input.CanonicalUnitCode,
            ["factorVersionId"] = input.FactorVersionId.ToString(),
            ["allocationFactor"] = Text(input.AllocationFactor),
            ["isEstimated"] = input.IsEstimated ? "true" : "false",
            ["activityEstimationReason"] = input.EstimationReason,
            ["dataQuality"] = input.DataQuality,
            ["managedFormulaId"] = input.ManagedFormulaId?.ToString()
        };
        foreach (var (name, value) in input.ManagedInputs ?? new Dictionary<string, decimal?>()) values[$"managedInputs[{name}]"] = Text(value);
        foreach (var (key, value) in values.Where(item => item.Value is not null))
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
