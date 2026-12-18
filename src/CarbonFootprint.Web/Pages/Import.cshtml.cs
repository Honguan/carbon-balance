using System.Text;
using System.Text.Json;
using CarbonFootprint.Application.Imports;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Infrastructure.Identity;
using CarbonFootprint.Infrastructure.Persistence;
using CarbonFootprint.Web.Security;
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

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        await LoadAsync(cancellationToken) ? Page() : NotFound();

    public IActionResult OnGetTemplate() =>
        File(Encoding.UTF8.GetBytes(ActivityImportTemplate.TemplateCsv()), "text/csv; charset=utf-8", $"{ActivityImportTemplate.Version}.csv");

    public async Task<IActionResult> OnGetErrorsAsync(Guid batchId, CancellationToken cancellationToken)
    {
        if (!await CanEditAsync()) return Forbid();
        var batch = await db.ActivityImportBatches.AsNoTracking().SingleOrDefaultAsync(item => item.Id == batchId, cancellationToken);
        if (batch is null) return NotFound();
        var builder = new StringBuilder("row,column,code,message\n");
        foreach (var error in JsonSerializer.Deserialize<ImportError[]>(batch.ErrorsJson) ?? [])
            builder.Append(string.Join(',', Encode(error.Row), Encode(error.Column), Encode(error.Code), Encode(error.Message))).Append('\n');
        return File(Encoding.UTF8.GetBytes(builder.ToString()), "text/csv; charset=utf-8", $"import-errors-{batch.Id:N}.csv");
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
        Outcome = await import.ImportAsync(context, ProjectVersionId, buffer.ToArray(), file.FileName, commit, cancellationToken);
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
        var project = await (from item in db.InventoryProjectVersions.AsNoTracking()
                             join product in db.ProductVersions.AsNoTracking() on item.ProductVersionId equals product.Id
                             where item.Id == ProjectVersionId
                             select new { product.NameZhTw, item.VersionNumber, item.PeriodStart, item.PeriodEnd }).SingleOrDefaultAsync(cancellationToken);
        if (project is null) return false;
        ProjectLabel = $"{project.NameZhTw} 盤查第 {project.VersionNumber} 版（{project.PeriodStart:yyyy-MM-dd}～{project.PeriodEnd:yyyy-MM-dd}）";
        Batches = await db.ActivityImportBatches.AsNoTracking().Where(item => item.InventoryProjectVersionId == ProjectVersionId)
            .OrderByDescending(item => item.CreatedAt).Take(20).ToArrayAsync(cancellationToken);
        return true;
    }

    private async Task<bool> CanEditAsync() =>
        (await authorization.AuthorizeAsync(User, null, new OrganizationPermissionRequirement(OrganizationPermission.EditInventory))).Succeeded;
}
