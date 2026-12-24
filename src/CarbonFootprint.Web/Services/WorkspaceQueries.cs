using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Web.Pages;
using CarbonFootprint.Domain.Modules.Evidence;
using CarbonFootprint.Domain.Modules.Factors;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Units;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Web.Services;

public sealed record ProjectPicker(IReadOnlyList<InventoryProjectVersionRecord> Projects, int Total);

public sealed record FactorPage(IReadOnlyList<EmissionFactorVersionRecord> Items, int Total, int PageCount, int Page);

public sealed record PcrCatalogue(
    IReadOnlyList<PcrVersionRecord> Versions,
    IReadOnlyList<PcrStageRuleRecord> StageRules,
    IReadOnlyList<PcrVersionRecord> Selectable);

public sealed record AllocationPoolOption(Guid Id, string Name, int Version, string Method, decimal Share);

public sealed record StageData(
    IReadOnlyList<ActivityDataRecord> Activities,
    int ActivityTotal,
    int ActivityPage,
    decimal? StageEmissions,
    ActivityDataRecord? EditingActivity,
    IReadOnlyList<EvidenceIndexRow> Evidence,
    IReadOnlyDictionary<Guid, EmissionFactorVersionRecord> ReferencedFactors,
    IReadOnlyList<EmissionFactorVersionRecord> SelectableFactors,
    int SelectableFactorTotal);

public sealed record CalculationResults(
    IReadOnlyList<CalculationRunRecord> Runs,
    CanonicalManifest.ReportingRules? ReportingRules,
    bool? ManifestHashValid,
    IReadOnlyList<CalculationLineRecord> Lines,
    int LineTotal,
    IReadOnlyList<CalculationWarningRecord> Warnings,
    CalculationRunDifference? Difference);

/// <summary>
/// Bounded, project-scoped read queries for the workspace (#49): every list has a hard limit and the
/// heavy columns are only read for the single run/stage the page renders.
/// </summary>
public sealed class WorkspaceQueries(CarbonFootprintDbContext db)
{
    public const int MaxListedProjects = 100;
    public const int FactorPageSize = 50;
    public const int ActivityPageSize = 50;
    public const int MaxSelectableFactors = 1000;
    public const int MaxListedCalculationLines = 200;

    /// <summary>
    /// Newest projects first, bounded, optionally filtered by product name; the requested project is always included
    /// when it exists, and a search without any result lists the newest project.
    /// </summary>
    public async Task<ProjectPicker> ListProjectsAsync(Guid? requestedProjectId, string? search, CancellationToken cancellationToken)
    {
        var query = db.InventoryProjectVersions.AsNoTracking();
        var total = await query.CountAsync(cancellationToken);
        var matching = query;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = LikePattern(search);
            matching = query.Where(item => db.ProductVersions.Any(product => product.Id == item.ProductVersionId
                && EF.Functions.ILike(product.NameZhTw, pattern, "\\")));
        }
        var projects = await matching.OrderByDescending(item => item.CreatedAt).Take(MaxListedProjects).ToListAsync(cancellationToken);
        if (requestedProjectId.HasValue && projects.All(item => item.Id != requestedProjectId.Value)
            && await query.SingleOrDefaultAsync(item => item.Id == requestedProjectId.Value, cancellationToken) is { } requested)
        {
            projects.Add(requested);
        }
        if (projects.Count == 0 && total > 0)
        {
            projects.Add(await query.OrderByDescending(item => item.CreatedAt).FirstAsync(cancellationToken));
        }
        return new ProjectPicker(projects, total);
    }

    /// <summary>Every PCR version with its stage rules; Selectable holds the published and approved ones.</summary>
    public async Task<PcrCatalogue> LoadPcrCatalogueAsync(CancellationToken cancellationToken)
    {
        var versions = await db.PcrVersions.AsNoTracking()
            .OrderBy(item => item.RegistrationNumber).ThenByDescending(item => item.VersionNumber).ToArrayAsync(cancellationToken);
        var rules = await db.PcrStageRules.AsNoTracking().OrderBy(item => item.LifecycleStage).ToArrayAsync(cancellationToken);
        var selectable = versions
            .Where(item => PcrRuleSetMapper.ToRuleSet(item, rules.Where(rule => rule.PcrVersionId == item.Id)).IsPublishedAndApproved)
            .ToArray();
        return new PcrCatalogue(versions, rules, selectable);
    }

    public async Task<PcrVersionRecord?> FindPcrAsync(Guid? pcrVersionId, CancellationToken cancellationToken) =>
        pcrVersionId is { } id
            ? await db.PcrVersions.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken)
            : null;

    /// <summary>Units of the catalogue version the project's activities already use, or the current one.</summary>
    public async Task<IReadOnlyList<UnitRecord>> ListUnitsAsync(Guid? projectId, CancellationToken cancellationToken)
    {
        var version = projectId is { } id
            ? UnitCatalogue.ResolveVersion(await db.ActivityData.AsNoTracking()
                .Where(item => item.InventoryProjectVersionId == id && item.RetiredAt == null)
                .Select(item => item.ConversionRuleVersion).Distinct().ToArrayAsync(cancellationToken))
            : UnitCatalogue.CurrentVersion;
        return await db.Units.AsNoTracking().Where(item => item.CatalogueVersion == version)
            .OrderBy(item => item.Code).ToArrayAsync(cancellationToken);
    }

    public async Task<FactorPage> ListFactorsAsync(string? search, int page, CancellationToken cancellationToken)
    {
        // The organization governs its own factors here; global official factors are managed on /FactorCatalogue.
        var query = MatchFactors(db.EmissionFactorVersions.AsNoTracking().Where(item => item.OrganizationId != null), search);
        var total = await query.CountAsync(cancellationToken);
        var pageCount = Math.Max(1, (total + FactorPageSize - 1) / FactorPageSize);
        var current = Math.Clamp(page, 1, pageCount);
        var items = await query.OrderBy(item => item.Name).ThenBy(item => item.VersionNumber).ThenBy(item => item.Id)
            .Skip((current - 1) * FactorPageSize).Take(FactorPageSize).ToArrayAsync(cancellationToken);
        return new FactorPage(items, total, pageCount, current);
    }

    /// <summary>ILIKE "contains" pattern with the wildcards of the input taken literally; the escape character is a backslash.</summary>
    private static string LikePattern(string search) =>
        "%" + search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    /// <summary>Factors whose name, organization alias, unit, source or dataset version contains the search text.</summary>
    private IQueryable<EmissionFactorVersionRecord> MatchFactors(IQueryable<EmissionFactorVersionRecord> query, string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
        {
            return query;
        }
        var pattern = LikePattern(search);
        return query.Where(item => EF.Functions.ILike(item.Name, pattern, "\\")
            || EF.Functions.ILike(item.DenominatorUnitCode, pattern, "\\")
            || EF.Functions.ILike(item.SourceName, pattern, "\\")
            || EF.Functions.ILike(item.SourceDatasetVersion, pattern, "\\")
            || (item.OrganizationId == null && db.OrganizationFactorSettings.Any(setting => setting.FactorId == item.FactorId
                && EF.Functions.ILike(setting.Alias, pattern, "\\"))));
    }

    /// <summary>
    /// One page of a project's activities (one stage when given) with the totals of all pages, only the evidence and factors they reference, and the
    /// published factors matching the search; the edited activity's factor is offered whatever the search.
    /// </summary>
    public async Task<StageData> LoadStageAsync(
        Guid projectId, LifecycleStage? stage, Guid? editingActivityId, string? factorSearch, int page, CancellationToken cancellationToken)
    {
        var active = db.ActivityData.AsNoTracking().Where(item => item.InventoryProjectVersionId == projectId && item.RetiredAt == null);
        var scoped = stage is { } value ? active.Where(item => item.LifecycleStage == (int)value) : active;
        var amounts = await (from item in scoped
                             join factor in db.EmissionFactorVersions.AsNoTracking() on item.FactorVersionId equals factor.Id into factors
                             from factor in factors.DefaultIfEmpty()
                             select new { item.CanonicalValue, item.AllocationFactor, FactorValue = factor == null ? (decimal?)null : factor.Value })
            .ToArrayAsync(cancellationToken);
        var emissions = amounts.Any(item => item.FactorValue is null)
            ? (decimal?)null
            : amounts.Sum(item => ActivityEmissionFormula.Calculate(item.CanonicalValue, item.FactorValue!.Value, item.AllocationFactor));
        page = Math.Clamp(page, 1, Math.Max(1, (amounts.Length + ActivityPageSize - 1) / ActivityPageSize));
        var activities = await scoped.OrderBy(item => item.LifecycleStage).ThenBy(item => item.Name).ThenBy(item => item.Id)
            .Skip((page - 1) * ActivityPageSize).Take(ActivityPageSize).ToArrayAsync(cancellationToken);
        var editing = editingActivityId is { } id
            ? await active.FirstOrDefaultAsync(item => item.Id == id, cancellationToken)
            : null;
        var activityIds = activities.Select(item => item.Id).ToArray();
        var evidence = await EvidenceIndex.ReadAsync(db, EvidenceTargetTypes.Activity, activityIds, cancellationToken);
        var factorIds = activities.Select(item => item.FactorVersionId).Distinct().ToArray();
        var referenced = await db.EmissionFactorVersions.AsNoTracking()
            .Where(item => factorIds.Contains(item.Id)).ToDictionaryAsync(item => item.Id, cancellationToken);
        // Hidden or overridden global factors are not offered, nor pre-global organization copies of a global source record.
        var published = db.EmissionFactorVersions.AsNoTracking()
            .Where(item => item.PublicationStatus == FactorPublicationStatus.Published.ToString())
            .Where(item => item.OrganizationId != null || !db.OrganizationFactorSettings.Any(setting => setting.FactorId == item.FactorId
                && (setting.Hidden || setting.OverrideFactorId != null)))
            .Where(item => item.OrganizationId == null || item.SourceType != "government-database" || item.OriginalDocumentSha256 == ""
                || !db.EmissionFactorVersions.Any(global => global.OrganizationId == null
                    && global.PublicationStatus == FactorPublicationStatus.Published.ToString()
                    && global.OriginalDocumentSha256 == item.OriginalDocumentSha256));
        var matching = MatchFactors(published, factorSearch);
        var matchingTotal = await matching.CountAsync(cancellationToken);
        var selectable = await matching.OrderBy(item => item.Name).ThenBy(item => item.VersionNumber).ThenBy(item => item.Id)
            .Take(MaxSelectableFactors).ToListAsync(cancellationToken);
        if (editing is not null && selectable.All(item => item.Id != editing.FactorVersionId)
            && await published.SingleOrDefaultAsync(item => item.Id == editing.FactorVersionId, cancellationToken) is { } editingFactor)
        {
            selectable.Add(editingFactor);
        }
        var selectableFactorIds = selectable.Select(item => item.FactorId).ToArray();
        var aliases = await db.OrganizationFactorSettings.AsNoTracking()
            .Where(setting => selectableFactorIds.Contains(setting.FactorId) && setting.Alias != "")
            .ToDictionaryAsync(setting => setting.FactorId, setting => setting.Alias, cancellationToken);
        // Display only: these rows are untracked, so the alias never reaches the global master record.
        foreach (var item in selectable.Where(item => item.OrganizationId == null && aliases.ContainsKey(item.FactorId)))
            item.Name = $"{aliases[item.FactorId]}（{item.Name}）";
        return new StageData(activities, amounts.Length, page, emissions, editing, evidence, referenced, selectable, matchingTotal);
    }

    /// <summary>Latest run with its (capped) lines and warnings, plus the difference against the previous run.</summary>
    public Task<int> CountStagesWithActivitiesAsync(Guid projectId, CancellationToken cancellationToken) =>
        db.ActivityData.AsNoTracking().Where(item => item.InventoryProjectVersionId == projectId && item.RetiredAt == null)
            .Select(item => item.LifecycleStage).Distinct().CountAsync(cancellationToken);

    /// <summary>Approved allocation pools that include the inventory's product, with that product's share.</summary>
    /// <summary>The organization's published formulas, for activity entry.</summary>
    public async Task<IReadOnlyList<ManagedFormula>> ListManagedFormulasAsync(CancellationToken cancellationToken) =>
        [.. (await db.ManagedFormulas.AsNoTracking().Where(item => item.Status == ManagedFormulaStatus.Published)
            .OrderBy(item => item.Name).ThenBy(item => item.Id).ToArrayAsync(cancellationToken)).Select(FormulaGovernanceService.ToFormula)];

    public async Task<IReadOnlyList<AllocationPoolOption>> ListAllocationPoolsAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var productVersionId = await db.InventoryProjectVersions.AsNoTracking()
            .Where(item => item.Id == projectId).Select(item => item.ProductVersionId).SingleOrDefaultAsync(cancellationToken);
        return await (from share in db.AllocationPoolShares.AsNoTracking()
                      join pool in db.AllocationPools.AsNoTracking() on share.AllocationPoolId equals pool.Id
                      where share.ProductVersionId == productVersionId && pool.Status == "Approved"
                      orderby pool.Name
                      select new AllocationPoolOption(pool.Id, pool.Name, pool.VersionNumber, pool.Method, share.Share))
            .ToArrayAsync(cancellationToken);
    }

    public async Task<CalculationResults> LoadCalculationResultsAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var runs = await db.CalculationRuns.AsNoTracking().Where(item => item.ProjectVersionId == projectId)
            .OrderByDescending(item => item.CreatedAt).Take(2).ToArrayAsync(cancellationToken);
        if (runs.Length == 0)
        {
            return new CalculationResults(runs, null, null, [], 0, [], null);
        }

        var latest = runs[0];
        var rules = RunExportValidation.TryReadRules(latest, out var reportingRules) ? reportingRules : null;
        var hashValid = CanonicalManifest.HasValidSha256(latest.CanonicalInputManifest, latest.InputSha256);
        var lines = db.CalculationLineItems.AsNoTracking().Where(item => item.CalculationRunId == latest.Id);
        var lineTotal = await lines.CountAsync(cancellationToken);
        var listedLines = await lines.OrderBy(item => item.LifecycleStage).ThenBy(item => item.ActivityId)
            .Take(MaxListedCalculationLines).ToArrayAsync(cancellationToken);
        var warnings = await db.CalculationWarnings.AsNoTracking()
            .Where(item => item.CalculationRunId == latest.Id).OrderBy(item => item.Code).ToArrayAsync(cancellationToken);

        CalculationRunDifference? difference = null;
        if (runs.Length > 1)
        {
            var comparedRunIds = new[] { runs[0].Id, runs[1].Id };
            var summaries = await db.CalculationStageSummaries.AsNoTracking()
                .Where(item => comparedRunIds.Contains(item.CalculationRunId)).ToArrayAsync(cancellationToken);
            CalculationRunTotals Totals(CalculationRunRecord run) => new(
                run.Id, run.ProductTotal,
                summaries.Where(item => item.CalculationRunId == run.Id)
                    .ToDictionary(item => (LifecycleStage)item.LifecycleStage, item => item.Emissions));
            difference = CalculationRunDiff.Compare(Totals(runs[1]), Totals(runs[0]));
        }
        return new CalculationResults(runs, rules, hashValid, listedLines, lineTotal, warnings, difference);
    }
}
