using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Allocation;
using CarbonFootprint.Domain.Modules.Evidence;
using CarbonFootprint.Domain.Modules.Factors;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Domain.Modules.Standards;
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

/// <summary>Evidence documents of one record of a type in <see cref="EvidenceTargetTypes"/>. Reads only; every change goes through <see cref="IEvidenceDocuments"/>.</summary>
[Authorize]
public sealed class EvidenceModel(
    CarbonFootprintDbContext db, IEvidenceDocuments evidence, IAuthorizationService authorization,
    UserManager<ApplicationUser> users) : PageModel
{
    private const int MaxLinkableVersions = 50;

    [BindProperty(SupportsGet = true)]
    public string TargetType { get; set; } = string.Empty;

    [BindProperty(SupportsGet = true)]
    public Guid TargetId { get; set; }

    [TempData]
    public string? StatusMessage { get; set; }

    public string TargetName { get; private set; } = string.Empty;

    public Guid? ProjectVersionId { get; private set; }

    public bool CanEdit { get; private set; }

    public bool CanDownload { get; private set; }

    public IReadOnlyList<EvidenceIndexRow> Links { get; private set; } = [];

    public IReadOnlyList<EvidenceDocumentVersionRecord> Linkable { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        await LoadAsync(cancellationToken) ? Page() : NotFound();

    public async Task<IActionResult> OnPostUploadAsync(
        IFormFile? evidenceFile, string? evidenceCategory, DateOnly? coverageStart, DateOnly? coverageEnd, CancellationToken cancellationToken)
    {
        await using var content = evidenceFile is { Length: > 0 } ? evidenceFile.OpenReadStream() : null;
        return await CompleteAsync(await evidence.UploadAsync(Operation(), TargetType, TargetId,
            Upload(evidenceFile, content, evidenceCategory, coverageStart, coverageEnd), cancellationToken), cancellationToken);
    }

    public async Task<IActionResult> OnPostReplaceAsync(Guid linkId, IFormFile? evidenceFile, CancellationToken cancellationToken)
    {
        await using var content = evidenceFile is { Length: > 0 } ? evidenceFile.OpenReadStream() : null;
        return await CompleteAsync(
            await evidence.ReplaceAsync(Operation(), linkId, Upload(evidenceFile, content, null, null, null), cancellationToken), cancellationToken);
    }

    public async Task<IActionResult> OnPostLinkAsync(Guid documentVersionId, CancellationToken cancellationToken) =>
        await CompleteAsync(await evidence.LinkAsync(Operation(), TargetType, TargetId, documentVersionId, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostUnlinkAsync(Guid linkId, CancellationToken cancellationToken) =>
        await CompleteAsync(await evidence.UnlinkAsync(Operation(), linkId, cancellationToken), cancellationToken);

    // POST, not GET: each download writes an access record.
    public async Task<IActionResult> OnPostDownloadAsync(Guid documentVersionId, CancellationToken cancellationToken)
    {
        var download = await evidence.OpenAsync(Operation(), documentVersionId, cancellationToken);
        // Always an attachment with a neutral type, so an uploaded file can never render in the application's origin.
        return download is null ? NotFound() : File(download.Content, "application/octet-stream", download.FileName);
    }

    private static EvidenceUpload Upload(IFormFile? file, Stream? content, string? category, DateOnly? coverageStart, DateOnly? coverageEnd) =>
        new(content, file?.Length ?? 0, file?.FileName ?? string.Empty, file?.ContentType ?? string.Empty, category, coverageStart, coverageEnd);

    private OperationContext Operation() => new(
        User, Guid.TryParse(users.GetUserId(User), out var actorId) ? actorId : null,
        HttpContext.TraceIdentifier, AuditWriter.RequestSessionReference(HttpContext));

    private async Task<IActionResult> CompleteAsync(OperationResult result, CancellationToken cancellationToken)
    {
        switch (result.Status)
        {
            case OperationStatus.Succeeded:
                StatusMessage = result.Message;
                return RedirectToPage(new { targetType = TargetType, targetId = TargetId });
            case OperationStatus.Forbidden:
                return Forbid();
            case OperationStatus.NotFound:
                return NotFound();
            case OperationStatus.Invalid:
            case OperationStatus.Conflict:
                foreach (var detail in result.Details ?? [result.Status == OperationStatus.Conflict ? "此佐證已被其他人變更，請重新載入後再操作。" : result.Message])
                {
                    ModelState.AddModelError(result.Key ?? "evidence", detail ?? string.Empty);
                }
                return await LoadAsync(cancellationToken) ? Page() : NotFound();
            default:
                return BadRequest();
        }
    }

    private async Task<bool> LoadAsync(CancellationToken cancellationToken)
    {
        if (!await IsAllowedAsync(OrganizationPermission.ViewInventory)) return false;
        switch (TargetType)
        {
            case EvidenceTargetTypes.Activity:
                var activity = await db.ActivityData.AsNoTracking().SingleOrDefaultAsync(item => item.Id == TargetId, cancellationToken);
                if (activity is null) return false;
                var status = await db.InventoryProjectVersions.AsNoTracking().Where(item => item.Id == activity.InventoryProjectVersionId)
                    .Select(item => item.WorkflowStatus).SingleAsync(cancellationToken);
                TargetName = activity.Name;
                ProjectVersionId = activity.InventoryProjectVersionId;
                CanEdit = activity.RetiredAt is null && InventoryWorkflow.AllowsEditing(Enum.Parse<InventoryWorkflowStatus>(status))
                    && await IsAllowedAsync(OrganizationPermission.EditInventory);
                break;
            case EvidenceTargetTypes.Factor:
                var factor = await db.EmissionFactorVersions.AsNoTracking().SingleOrDefaultAsync(item => item.Id == TargetId, cancellationToken);
                if (factor is null) return false;
                TargetName = factor.Name;
                CanEdit = factor.PublicationStatus == FactorPublicationStatus.Draft.ToString()
                    && await IsAllowedAsync(OrganizationPermission.ManageFactors);
                break;
            case EvidenceTargetTypes.ReviewFinding:
                var finding = await db.InventoryReviewFindings.AsNoTracking().SingleOrDefaultAsync(item => item.Id == TargetId, cancellationToken);
                if (finding is null) return false;
                TargetName = $"審查發現：{finding.Description}";
                ProjectVersionId = finding.InventoryProjectVersionId;
                CanEdit = ReviewFindingCodes.IsOpen(finding.Status) && (await IsAllowedAsync(OrganizationPermission.EditInventory)
                    || await IsAllowedAsync(OrganizationPermission.ReviewInventory) || await IsAllowedAsync(OrganizationPermission.VerifyInventory));
                break;
            case EvidenceTargetTypes.Verification:
                var verification = await db.InventoryVerifications.AsNoTracking().SingleOrDefaultAsync(item => item.Id == TargetId, cancellationToken);
                if (verification is null) return false;
                TargetName = $"查驗委任 {verification.EngagementReference}";
                ProjectVersionId = verification.InventoryProjectVersionId;
                CanEdit = verification.ConcludedAt is null && Guid.TryParse(users.GetUserId(User), out var actor) && actor == verification.VerifierUserId
                    && await IsAllowedAsync(OrganizationPermission.VerifyInventory);
                break;
            case EvidenceTargetTypes.VerificationSample:
                var sampled = await (from sample in db.InventoryVerificationSamples.AsNoTracking()
                                     join owner in db.InventoryVerifications.AsNoTracking() on sample.VerificationId equals owner.Id
                                     where sample.Id == TargetId
                                     select new { sample.Procedure, sample.RemovedAt, owner.InventoryProjectVersionId, owner.ConcludedAt, owner.VerifierUserId })
                    .SingleOrDefaultAsync(cancellationToken);
                if (sampled is null) return false;
                TargetName = $"抽樣項目：{sampled.Procedure}";
                ProjectVersionId = sampled.InventoryProjectVersionId;
                CanEdit = sampled.RemovedAt is null && sampled.ConcludedAt is null
                    && Guid.TryParse(users.GetUserId(User), out var sampler) && sampler == sampled.VerifierUserId
                    && await IsAllowedAsync(OrganizationPermission.VerifyInventory);
                break;
            case EvidenceTargetTypes.PcrVersion:
                var pcr = await db.PcrVersions.AsNoTracking().SingleOrDefaultAsync(item => item.Id == TargetId, cancellationToken);
                if (pcr is null) return false;
                TargetName = $"PCR {pcr.RegistrationNumber} 第 {pcr.VersionNumber} 版";
                CanEdit = pcr.PublicationStatus == PcrPublicationStatus.Draft.ToString() && await IsAllowedAsync(OrganizationPermission.ManageFactors);
                break;
            case EvidenceTargetTypes.AllocationPool:
                var pool = await db.AllocationPools.AsNoTracking().SingleOrDefaultAsync(item => item.Id == TargetId, cancellationToken);
                if (pool is null) return false;
                TargetName = $"分配池「{pool.Name}」第 {pool.VersionNumber} 版";
                CanEdit = pool.Status == AllocationPoolStatus.Draft.ToString() && await IsAllowedAsync(OrganizationPermission.EditInventory);
                break;
            case EvidenceTargetTypes.CalculationRun:
                var calculated = await (from run in db.CalculationRuns.AsNoTracking()
                                        join owner in db.InventoryProjectVersions.AsNoTracking() on run.ProjectVersionId equals owner.Id
                                        where run.Id == TargetId
                                        select new { owner.Id, owner.WorkflowStatus }).SingleOrDefaultAsync(cancellationToken);
                if (calculated is null) return false;
                TargetName = $"計算 {TargetId.ToString("N")[..8]}";
                ProjectVersionId = calculated.Id;
                CanEdit = InventoryWorkflow.AllowsEditing(Enum.Parse<InventoryWorkflowStatus>(calculated.WorkflowStatus))
                    && await IsAllowedAsync(OrganizationPermission.EditInventory);
                break;
            default:
                return false;
        }

        CanDownload = (await authorization.AuthorizeAsync(User, resource: null, new MfaEnabledRequirement())).Succeeded;
        Links = await EvidenceIndex.ReadAsync(db, TargetType, [TargetId], cancellationToken);
        if (CanEdit)
        {
            var linked = Links.Select(item => item.DocumentVersionId).ToArray();
            Linkable = await db.EvidenceDocumentVersions.AsNoTracking()
                .Where(item => item.ScanStatus == MalwareScanStatus.Clean.ToString() && !linked.Contains(item.Id)
                    && !db.EvidenceDispositions.Any(disposition => disposition.DocumentVersionId == item.Id && disposition.Status != EvidenceDispositionStatus.Rejected))
                .OrderByDescending(item => item.UploadedAt).Take(MaxLinkableVersions).ToArrayAsync(cancellationToken);
        }
        return true;
    }

    private async Task<bool> IsAllowedAsync(OrganizationPermission permission) =>
        (await authorization.AuthorizeAsync(User, resource: null, new OrganizationPermissionRequirement(permission))).Succeeded;
}
