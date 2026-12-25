using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Evidence;
using CarbonFootprint.Domain.Modules.Organizations;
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

/// <summary>Evidence retention period, expired evidence and its disposition; all writes go through <see cref="IEvidenceRetention"/>.</summary>
[Authorize]
public sealed class EvidenceRetentionModel(
    CarbonFootprintDbContext db, IEvidenceRetention retention, EvidenceRetentionService queries,
    IAuthorizationService authorization, UserManager<ApplicationUser> users) : PageModel
{
    public const int PageSize = 100;

    public sealed record DispositionView(EvidenceDispositionRecord Disposition, string FileName);

    [TempData] public string? StatusMessage { get; set; }
    public int? RetentionYears { get; private set; }
    public bool HasMfa { get; private set; }
    public Guid? ActorId => Guid.TryParse(users.GetUserId(User), out var id) ? id : null;
    public int ExpiredInUse { get; private set; }
    public int EligibleTotal { get; private set; }
    public IReadOnlyList<EvidenceDocumentVersionRecord> Eligible { get; private set; } = [];
    public IReadOnlyList<DispositionView> Pending { get; private set; } = [];
    public IReadOnlyList<DispositionView> Decided { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!(await authorization.AuthorizeAsync(User, null, new OrganizationPermissionRequirement(OrganizationPermission.ManageOrganization))).Succeeded)
            return Forbid();
        HasMfa = (await authorization.AuthorizeAsync(User, resource: null, new MfaEnabledRequirement())).Succeeded;
        RetentionYears = await db.Organizations.Select(item => item.EvidenceRetentionYears).SingleAsync(cancellationToken);
        var eligible = await queries.EligibleAsync(cancellationToken);
        EligibleTotal = await eligible.CountAsync(cancellationToken);
        Eligible = await eligible.OrderBy(item => item.UploadedAt).ThenBy(item => item.Id).Take(PageSize).ToArrayAsync(cancellationToken);
        ExpiredInUse = await (await queries.ExpiredAsync(cancellationToken)).CountAsync(item => !db.EvidenceDispositions.Any(
            disposition => disposition.DocumentVersionId == item.Id && disposition.Status != EvidenceDispositionStatus.Rejected), cancellationToken) - EligibleTotal;
        Pending = await ReadAsync(db.EvidenceDispositions.Where(item => item.Status == EvidenceDispositionStatus.Requested), cancellationToken);
        Decided = await ReadAsync(db.EvidenceDispositions.Where(item => item.Status != EvidenceDispositionStatus.Requested), cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostPeriodAsync(int? years, int? expectedYears, CancellationToken cancellationToken) => ModelState.IsValid
        ? await CompleteAsync(await retention.SetPeriodAsync(Operation(), years, expectedYears, cancellationToken), cancellationToken)
        : await OnGetAsync(cancellationToken);

    public async Task<IActionResult> OnPostRequestAsync(Guid[] documentVersionId, string? reason, CancellationToken cancellationToken) =>
        await CompleteAsync(await retention.RequestAsync(Operation(), documentVersionId, reason, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostDecideAsync(Guid[] dispositionId, bool approve, CancellationToken cancellationToken) =>
        await CompleteAsync(await retention.DecideAsync(Operation(), dispositionId, approve, cancellationToken), cancellationToken);

    private async Task<IReadOnlyList<DispositionView>> ReadAsync(IQueryable<EvidenceDispositionRecord> source, CancellationToken cancellationToken) =>
        await (from disposition in source.AsNoTracking()
               join version in db.EvidenceDocumentVersions.AsNoTracking() on disposition.DocumentVersionId equals version.Id
               orderby disposition.DecidedAt descending, disposition.RequestedAt, disposition.Id
               select new DispositionView(disposition, version.OriginalFileName)).Take(PageSize).ToArrayAsync(cancellationToken);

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
                ModelState.AddModelError("retention", result.Status == OperationStatus.Conflict
                    ? "此資料已被其他人變更，請重新載入後再操作。" : result.Message ?? string.Empty);
                return await OnGetAsync(cancellationToken);
        }
    }

    private OperationContext Operation() =>
        new(User, ActorId, HttpContext.TraceIdentifier, AuditWriter.RequestSessionReference(HttpContext));
}
