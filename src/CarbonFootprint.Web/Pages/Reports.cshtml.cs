using System.Security.Claims;
using CarbonFootprint.Application.Exports;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Infrastructure.Persistence;
using CarbonFootprint.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Web.Pages;

/// <summary>Run list and report downloads; every export goes through <see cref="IRunReports"/>.</summary>
[Authorize]
public sealed class ReportsModel : PageModel
{
    public const int PageSize = 20;

    private readonly CarbonFootprintDbContext _dbContext;
    private readonly IAuthorizationService _authorizationService;
    private readonly IOrganizationScope _organizationScope;
    private readonly IRunReports _exports;

    public ReportsModel(
        CarbonFootprintDbContext dbContext,
        IAuthorizationService authorizationService,
        IOrganizationScope organizationScope,
        IRunReports exports)
    {
        _dbContext = dbContext;
        _authorizationService = authorizationService;
        _organizationScope = organizationScope;
        _exports = exports;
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

    public async Task<IActionResult> OnPostInventoryCsvAsync(Guid runId, CancellationToken cancellationToken) =>
        Complete(await _exports.ExportInventoryCsvAsync(Operation(), runId, cancellationToken));

    public async Task<IActionResult> OnPostEvidenceIndexCsvAsync(Guid runId, CancellationToken cancellationToken) =>
        Complete(await _exports.ExportEvidenceIndexCsvAsync(Operation(), runId, cancellationToken));

    public async Task<IActionResult> OnPostManifestAsync(Guid runId, CancellationToken cancellationToken) =>
        Complete(await _exports.ExportManifestAsync(Operation(), runId, cancellationToken));

    public async Task<IActionResult> OnPostVerificationArchiveAsync(Guid runId, CancellationToken cancellationToken,
        DateTimeOffset? cutoffTimestamp = null, Guid? cutoffId = null)
    {
        var outcome = await _exports.ExportVerificationArchiveAsync(Operation(), runId, cutoffTimestamp, cutoffId, cancellationToken);
        if (outcome.File?.Sha256 is { } digest) Response.Headers["X-Archive-Sha256"] = digest;
        return Complete(outcome);
    }

    private IActionResult Complete(ExportOutcome outcome) => outcome.Status switch
    {
        OperationStatus.Succeeded => File(outcome.File!.Content, outcome.File.ContentType, outcome.File.FileName),
        OperationStatus.Forbidden => Forbid(),
        OperationStatus.NotFound => NotFound(),
        OperationStatus.Conflict => RunExportValidation.ConflictResult(),
        _ => BadRequest()
    };

    private OperationContext Operation() => new(
        User, Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId) ? actorId : null,
        HttpContext.TraceIdentifier, AuditWriter.RequestSessionReference(HttpContext));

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
