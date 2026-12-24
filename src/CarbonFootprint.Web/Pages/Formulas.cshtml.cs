using CarbonFootprint.Application.Governance;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Domain.Modules.Units;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Identity;
using CarbonFootprint.Infrastructure.Persistence;
using CarbonFootprint.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Web.Pages;

/// <summary>Organization formulas: draft with test cases, review, publish and withdraw; all writes go through <see cref="IFormulaGovernance"/>.</summary>
[Authorize]
public sealed class FormulasModel(
    CarbonFootprintDbContext db, IFormulaGovernance formulas, IAuthorizationService authorization, UserManager<ApplicationUser> users) : PageModel
{
    public const int TestCaseCount = 2;
    private const int HistorySize = 50;

    /// <summary>One input row of the form with its value in each test case.</summary>
    public sealed class InputRow
    {
        public string? Name { get; set; }
        public string? Label { get; set; }
        public string? UnitCode { get; set; }
        public decimal?[] Values { get; set; } = new decimal?[TestCaseCount];
    }

    public sealed class DraftForm
    {
        public Guid? SupersedesId { get; set; }
        public string? Name { get; set; }
        public ActivityDataKind Kind { get; set; } = ActivityDataKind.Energy;
        public string? Expression { get; set; }
        public string? OutputUnitCode { get; set; }
        public string? Basis { get; set; }
        public InputRow[] Inputs { get; set; } = [];
        public decimal?[] Expected { get; set; } = new decimal?[TestCaseCount];
    }

    public sealed record FormulaView(ManagedFormulaRecord Record, ManagedFormula Formula, IReadOnlyList<ManagedFormulaTestCase> TestCases);

    [TempData] public string? StatusMessage { get; set; }
    public DraftForm Draft { get; private set; } = new();
    public bool CanDraft { get; private set; }
    public bool CanReview { get; private set; }
    public bool HasMfa { get; private set; }
    public Guid? ActorId => Guid.TryParse(users.GetUserId(User), out var id) ? id : null;
    public IReadOnlyList<FormulaView> Published { get; private set; } = [];
    public IReadOnlyList<FormulaView> Drafts { get; private set; } = [];
    public IReadOnlyList<FormulaView> History { get; private set; } = [];
    public IReadOnlyList<string> Units { get; private set; } = [];

    /// <param name="from">Formula whose content starts the draft; a published one is replaced by the new version.</param>
    public async Task<IActionResult> OnGetAsync(Guid? from, CancellationToken cancellationToken)
    {
        if (!await LoadAsync(cancellationToken)) return Forbid();
        if (from is { } id)
        {
            var source = await db.ManagedFormulas.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
            if (source is null) return NotFound();
            var (formula, cases) = (FormulaGovernanceService.ToFormula(source), FormulaGovernanceService.ReadTestCases(source));
            Draft = new DraftForm
            {
                SupersedesId = formula.IsCurrent ? id : null,
                Name = formula.Name,
                Kind = formula.Kind,
                Expression = formula.Expression,
                OutputUnitCode = formula.OutputUnitCode,
                Basis = source.Basis,
                Inputs = [.. formula.Inputs.Select(input => new InputRow
                {
                    Name = input.Name, Label = input.Label, UnitCode = input.UnitCode,
                    Values = [.. Enumerable.Range(0, TestCaseCount).Select(index => index < cases.Count ? cases[index].Inputs[input.Name] : (decimal?)null)]
                })],
                Expected = [.. Enumerable.Range(0, TestCaseCount).Select(index => index < cases.Count ? cases[index].Expected : (decimal?)null)]
            };
        }
        return Page();
    }

    public async Task<IActionResult> OnPostDraftAsync([Bind(Prefix = "draft")] DraftForm draft, CancellationToken cancellationToken)
    {
        Draft = draft;
        if (!ModelState.IsValid) return await LoadAsync(cancellationToken) ? Page() : Forbid();
        var rows = draft.Inputs.Where(row => !string.IsNullOrWhiteSpace(row.Name) || !string.IsNullOrWhiteSpace(row.Label)).ToArray();
        var cases = Enumerable.Range(0, TestCaseCount)
            .Where(index => draft.Expected.ElementAtOrDefault(index) is not null)
            .Select(index => new ManagedFormulaTestCase(
                rows.Where(row => !string.IsNullOrWhiteSpace(row.Name) && row.Values.ElementAtOrDefault(index) is not null)
                    .DistinctBy(row => row.Name!.Trim()).ToDictionary(row => row.Name!.Trim(), row => row.Values[index]!.Value),
                draft.Expected[index]!.Value))
            .ToArray();
        return await CompleteAsync(await formulas.DraftAsync(Operation(), new FormulaDraftInput(
            draft.Name, draft.Kind, draft.Expression,
            [.. rows.Select(row => new ManagedFormulaInput(row.Name ?? string.Empty, row.Label ?? string.Empty, string.IsNullOrWhiteSpace(row.UnitCode) ? ManagedFormula.DimensionlessUnit : row.UnitCode))],
            draft.OutputUnitCode, draft.Basis, cases, draft.SupersedesId), cancellationToken), cancellationToken);
    }

    public async Task<IActionResult> OnPostReviewAsync(Guid formulaId, uint rowVersion, bool approve, string? comment, CancellationToken cancellationToken) =>
        await CompleteAsync(await formulas.ReviewAsync(Operation(), formulaId, rowVersion, approve, comment, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostWithdrawAsync(Guid formulaId, uint rowVersion, string? reason, CancellationToken cancellationToken) =>
        await CompleteAsync(await formulas.WithdrawAsync(Operation(), formulaId, rowVersion, reason, cancellationToken), cancellationToken);

    private async Task<bool> LoadAsync(CancellationToken cancellationToken)
    {
        async Task<bool> Allowed(IAuthorizationRequirement requirement) => (await authorization.AuthorizeAsync(User, null, requirement)).Succeeded;
        CanDraft = await Allowed(new OrganizationPermissionRequirement(OrganizationPermission.ManageFactors));
        CanReview = await Allowed(new OrganizationPermissionRequirement(OrganizationPermission.ReviewInventory));
        if (!CanDraft && !CanReview && !await Allowed(new OrganizationPermissionRequirement(OrganizationPermission.ViewInventory))) return false;
        HasMfa = await Allowed(new MfaEnabledRequirement());
        Published = await ReadAsync(db.ManagedFormulas.Where(item => item.Status == ManagedFormulaStatus.Published).OrderBy(item => item.Name), cancellationToken);
        Drafts = await ReadAsync(db.ManagedFormulas.Where(item => item.Status == ManagedFormulaStatus.Draft).OrderBy(item => item.CreatedAt), cancellationToken);
        History = await ReadAsync(db.ManagedFormulas.Where(item => item.Status == ManagedFormulaStatus.Withdrawn || item.Status == ManagedFormulaStatus.Rejected)
            .OrderByDescending(item => item.CreatedAt).Take(HistorySize), cancellationToken);
        Units = await db.Units.AsNoTracking().Where(item => item.CatalogueVersion == UnitCatalogue.CurrentVersion)
            .OrderBy(item => item.Code).Select(item => item.Code).ToArrayAsync(cancellationToken);
        return true;
    }

    private static async Task<IReadOnlyList<FormulaView>> ReadAsync(IQueryable<ManagedFormulaRecord> source, CancellationToken cancellationToken) =>
        [.. (await source.AsNoTracking().ToArrayAsync(cancellationToken))
            .Select(record => new FormulaView(record, FormulaGovernanceService.ToFormula(record), FormulaGovernanceService.ReadTestCases(record)))];

    private async Task<IActionResult> CompleteAsync(OperationResult result, CancellationToken cancellationToken)
    {
        switch (result.Status)
        {
            case OperationStatus.Succeeded:
                StatusMessage = result.Message;
                return RedirectToPage();
            case OperationStatus.Forbidden:
                return Forbid();
            case OperationStatus.NotFound:
                return NotFound();
            default:
                foreach (var detail in result.Status == OperationStatus.Conflict
                    ? ["此公式已被其他人變更，請重新載入後再操作。"] : result.Details ?? [result.Message ?? string.Empty])
                    ModelState.AddModelError("formula", detail);
                return await LoadAsync(cancellationToken) ? Page() : Forbid();
        }
    }

    private OperationContext Operation() =>
        new(User, ActorId, HttpContext.TraceIdentifier, AuditWriter.RequestSessionReference(HttpContext));
}
