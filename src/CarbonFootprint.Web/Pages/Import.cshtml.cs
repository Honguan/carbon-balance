using System.Text;
using System.Text.Json;
using CarbonFootprint.Application.Imports;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Identity;
using CarbonFootprint.Infrastructure.Persistence;
using CarbonFootprint.Web.Security;
using CarbonFootprint.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using static CarbonFootprint.Application.Exports.SpreadsheetCsv;

namespace CarbonFootprint.Web.Pages;

/// <summary>Bulk activity import for one inventory version; all writes go through <see cref="IActivityImport"/>.</summary>
[Authorize]
public sealed class ImportModel(
    CarbonFootprintDbContext db, IActivityImport import, IAuthorizationService authorization, UserManager<ApplicationUser> users) : PageModel
{
    [BindProperty(SupportsGet = true)] public Guid ProjectVersionId { get; set; }

    public string ProjectLabel { get; private set; } = string.Empty;
    public ActivityImportOutcome? Outcome { get; private set; }
    public IReadOnlyList<ActivityImportBatchRecord> Batches { get; private set; } = [];

    /// <summary>Whether this sign-in may write the import; a dry run only needs edit permission.</summary>
    public bool CanCommit { get; private set; }

    /// <summary>Recent inventory versions that already have activities to reuse.</summary>
    public IReadOnlyList<(Guid Id, string Label)> Sources { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        await LoadAsync(cancellationToken) ? Page() : NotFound();

    public IActionResult OnGetTemplate() => Csv(ActivityImportTemplate.TemplateCsv(), $"{ActivityImportTemplate.Version}.csv");

    /// <summary>Active activities of any inventory version of the organization, in the import template's columns.</summary>
    public async Task<IActionResult> OnGetActivitiesAsync(Guid sourceProjectVersionId, CancellationToken cancellationToken)
    {
        if (!await CanEditAsync()) return Forbid();
        if (!await db.InventoryProjectVersions.AnyAsync(item => item.Id == sourceProjectVersionId, cancellationToken)) return NotFound();
        var activities = await db.ActivityData.AsNoTracking()
            .Where(item => item.InventoryProjectVersionId == sourceProjectVersionId && item.RetiredAt == null)
            .OrderBy(item => item.LifecycleStage).ThenBy(item => item.Name).ThenBy(item => item.Id)
            .Take(ActivityImportTemplate.MaxRows).ToArrayAsync(cancellationToken);
        return Csv(ActivityImportTemplate.ToCsv(activities.Select(ActivityInputs.From)), $"activities-{sourceProjectVersionId:N}.csv");
    }

    /// <summary>UTF-8 with a byte order mark, so spreadsheet software shows Chinese text correctly.</summary>
    private FileContentResult Csv(string text, string fileName) =>
        File([.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text)], "text/csv; charset=utf-8", fileName);

    public async Task<IActionResult> OnGetErrorsAsync(Guid batchId, CancellationToken cancellationToken)
    {
        if (!await CanEditAsync()) return Forbid();
        var batch = await db.ActivityImportBatches.AsNoTracking().SingleOrDefaultAsync(item => item.Id == batchId, cancellationToken);
        if (batch is null) return NotFound();
        var builder = new StringBuilder("row,column,code,message\n");
        foreach (var error in JsonSerializer.Deserialize<ImportError[]>(batch.ErrorsJson) ?? [])
            builder.Append(string.Join(',', Encode(error.Row), Encode(error.Column), Encode(error.Code), Encode(error.Message))).Append('\n');
        return Csv(builder.ToString(), $"import-errors-{batch.Id:N}.csv");
    }

    public async Task<IActionResult> OnPostAsync(IFormFile? file, bool commit, CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0)
        {
            ModelState.AddModelError("file", "請選擇匯入檔案。");
            return await LoadAsync(cancellationToken) ? Page() : NotFound();
        }
        if (file.Length > ActivityImportTemplate.MaxBytes)
        {
            ModelState.AddModelError("file", "檔案超過 10 MB。");
            return await LoadAsync(cancellationToken) ? Page() : NotFound();
        }
        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, cancellationToken);
        var context = new OperationContext(User, Guid.TryParse(users.GetUserId(User), out var actorId) ? actorId : null,
            HttpContext.TraceIdentifier, AuditWriter.RequestSessionReference(HttpContext));
        try
        {
            Outcome = await import.ImportAsync(context, ProjectVersionId, buffer.ToArray(), file.FileName, commit, cancellationToken);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            ModelState.AddModelError("file", "匯入逾時，未寫入任何活動。請稍後再試，或將檔案拆成較小的批次。");
            db.ChangeTracker.Clear();
            HttpContext.RequestAborted = CancellationToken.None; // lets the page render after the deadline
            return await LoadAsync(CancellationToken.None) ? Page() : NotFound();
        }
        return Outcome.Status switch
        {
            OperationStatus.Forbidden => Forbid(),
            OperationStatus.NotFound => NotFound(),
            _ => await LoadAsync(cancellationToken) ? Page() : NotFound()
        };
    }

    private async Task<bool> LoadAsync(CancellationToken cancellationToken)
    {
        if (!await CanEditAsync()) return false;
        CanCommit = (await authorization.AuthorizeAsync(User, null, new MfaEnabledRequirement())).Succeeded;
        var project = await (from item in db.InventoryProjectVersions.AsNoTracking()
                             join product in db.ProductVersions.AsNoTracking() on item.ProductVersionId equals product.Id
                             where item.Id == ProjectVersionId
                             select new { product.NameZhTw, item.VersionNumber, item.PeriodStart, item.PeriodEnd }).SingleOrDefaultAsync(cancellationToken);
        if (project is null) return false;
        ProjectLabel = $"{project.NameZhTw} 盤查第 {project.VersionNumber} 版（{project.PeriodStart:yyyy-MM-dd}～{project.PeriodEnd:yyyy-MM-dd}）";
        Sources = (await (from item in db.InventoryProjectVersions.AsNoTracking()
                          join product in db.ProductVersions.AsNoTracking() on item.ProductVersionId equals product.Id
                          where item.Id != ProjectVersionId && db.ActivityData.Any(activity => activity.InventoryProjectVersionId == item.Id && activity.RetiredAt == null)
                          orderby item.CreatedAt descending
                          select new { item.Id, product.NameZhTw, item.VersionNumber, item.PeriodStart, item.PeriodEnd }).Take(50).ToArrayAsync(cancellationToken))
            .Select(item => (item.Id, $"{item.NameZhTw} 盤查第 {item.VersionNumber} 版（{item.PeriodStart:yyyy-MM-dd}～{item.PeriodEnd:yyyy-MM-dd}）")).ToArray();
        Batches = await db.ActivityImportBatches.AsNoTracking().Where(item => item.InventoryProjectVersionId == ProjectVersionId)
            .OrderByDescending(item => item.CreatedAt).Take(20).ToArrayAsync(cancellationToken);
        return true;
    }

    private async Task<bool> CanEditAsync() =>
        (await authorization.AuthorizeAsync(User, null, new OrganizationPermissionRequirement(OrganizationPermission.EditInventory))).Succeeded;
}
