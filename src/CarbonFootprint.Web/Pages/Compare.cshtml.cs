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

/// <summary>
/// Read-only comparison of two calculation runs, a what-if factor scenario on one run, and the change-impact list.
/// Nothing here is stored: scenario results are computed per request and never become calculation runs.
/// </summary>
[Authorize]
public sealed class CompareModel(CarbonFootprintDbContext db, IAuthorizationService authorization) : PageModel
{
    public sealed record RunOption(Guid Id, string Label);

    [BindProperty(SupportsGet = true)] public Guid? BaselineRunId { get; set; }
    [BindProperty(SupportsGet = true)] public Guid? CandidateRunId { get; set; }
    [BindProperty(SupportsGet = true)] public Guid? ReplaceFactorVersionId { get; set; }
    [BindProperty(SupportsGet = true)] public Guid? SubstituteFactorVersionId { get; set; }

    public IReadOnlyList<RunOption> Runs { get; private set; } = [];
    public IReadOnlyList<(Guid Id, string Label)> BaselineFactors { get; private set; } = [];
    public IReadOnlyList<(Guid Id, string Label)> SubstituteFactors { get; private set; } = [];
    public RunComparison? Comparison { get; private set; }
    public bool IsScenario { get; private set; }
    public string? ScenarioDescription { get; private set; }
    public IReadOnlyList<ChangeImpactRow> Impacts { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!(await authorization.AuthorizeAsync(User, null, new OrganizationPermissionRequirement(OrganizationPermission.ViewInventory))).Succeeded)
            return Forbid();
        Runs = (await (from run in db.CalculationRuns.AsNoTracking()
                       join project in db.InventoryProjectVersions.AsNoTracking() on run.ProjectVersionId equals project.Id
                       join product in db.ProductVersions.AsNoTracking() on project.ProductVersionId equals product.Id
                       orderby run.CreatedAt descending
                       select new { run.Id, run.CreatedAt, product.NameZhTw, project.VersionNumber, run.ProductTotal })
                .Take(200).ToArrayAsync(cancellationToken))
            .Select(item => new RunOption(item.Id, $"{item.NameZhTw} 盤查第 {item.VersionNumber} 版／{item.CreatedAt:yyyy-MM-dd HH:mm}／{item.ProductTotal} kgCO2e"))
            .ToArray();
        Impacts = await ChangeImpactQuery.ListAsync(db, cancellationToken);
        if (BaselineRunId is not { } baselineId) return Page();

        var baseline = await LoadAsync(baselineId, cancellationToken);
        if (baseline is null) return NotFound();
        var lines = await db.CalculationLineItems.AsNoTracking().Where(item => item.CalculationRunId == baselineId).ToArrayAsync(cancellationToken);
        var lineFactorIds = lines.Select(item => item.FactorVersionId).Distinct().ToArray();
        var lineFactors = await db.EmissionFactorVersions.AsNoTracking().Where(item => lineFactorIds.Contains(item.Id)).ToArrayAsync(cancellationToken);
        BaselineFactors = lineFactors.OrderBy(item => item.Name).Select(item => (item.Id, $"{item.Name} 第 {item.VersionNumber} 版（{item.Value} {item.NumeratorUnitCode}/{item.DenominatorUnitCode}）")).ToArray();

        if (CandidateRunId is { } candidateId)
        {
            var candidate = await LoadAsync(candidateId, cancellationToken);
            if (candidate is null) return NotFound();
            Comparison = CalculationRunComparison.Compare(baseline, candidate);
            return Page();
        }
        if (ReplaceFactorVersionId is not { } replacedId) return Page();
        var replaced = lineFactors.SingleOrDefault(item => item.Id == replacedId);
        if (replaced is null) return NotFound();
        SubstituteFactors = (await db.EmissionFactorVersions.AsNoTracking()
                .Where(item => item.Id != replaced.Id && item.NumeratorUnitCode == replaced.NumeratorUnitCode && item.DenominatorUnitCode == replaced.DenominatorUnitCode)
                .OrderBy(item => item.Name).ThenBy(item => item.VersionNumber).Take(200).ToArrayAsync(cancellationToken))
            .Select(item => (item.Id, $"{item.Name} 第 {item.VersionNumber} 版（{item.Value}，{item.PublicationStatus}）")).ToArray();
        if (SubstituteFactorVersionId is not { } substituteId) return Page();
        var substitute = await db.EmissionFactorVersions.AsNoTracking().SingleOrDefaultAsync(item => item.Id == substituteId, cancellationToken);
        // Only a factor with the same units can stand in; anything else would need a unit conversion the scenario does not model.
        if (substitute is null || substitute.NumeratorUnitCode != replaced.NumeratorUnitCode || substitute.DenominatorUnitCode != replaced.DenominatorUnitCode)
        {
            ModelState.AddModelError("scenario", "情境係數必須與被取代係數使用相同單位。");
            return Page();
        }
        var scenario = baseline with
        {
            RunId = Guid.Empty,
            ActivityEmissions = CalculationRunComparison.ScenarioWithFactor(
                lines.Select(line => (line.ActivityId, line.FactorVersionId, line.CanonicalActivityValue, line.AllocationFactor, line.Emissions)),
                replaced.Id, substitute.Value)
        };
        IsScenario = true;
        ScenarioDescription = $"以「{substitute.Name} 第 {substitute.VersionNumber} 版（{substitute.Value}）」取代「{replaced.Name} 第 {replaced.VersionNumber} 版（{replaced.Value}）」";
        Comparison = CalculationRunComparison.Compare(baseline, scenario);
        return Page();
    }

    private async Task<ComparedRun?> LoadAsync(Guid runId, CancellationToken cancellationToken)
    {
        var run = await db.CalculationRuns.AsNoTracking().SingleOrDefaultAsync(item => item.Id == runId, cancellationToken);
        if (run is null || !CalculationRunIntegrity.TryReadRules(run, out _)) return null;
        var emissions = await db.CalculationLineItems.AsNoTracking().Where(item => item.CalculationRunId == runId)
            .GroupBy(item => item.ActivityId).Select(group => new { group.Key, Total = group.Sum(item => item.Emissions) })
            .ToDictionaryAsync(item => item.Key, item => item.Total, cancellationToken);
        var warnings = await db.CalculationWarnings.AsNoTracking().Where(item => item.CalculationRunId == runId)
            .Select(item => item.Code).Distinct().ToArrayAsync(cancellationToken);
        return new ComparedRun(run.Id, run.CanonicalInputManifest, emissions, warnings);
    }
}
