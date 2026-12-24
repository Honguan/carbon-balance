using System.Security.Cryptography;
using System.Text.Json;
using CarbonFootprint.Application.Imports;
using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Infrastructure.Governance;

public sealed class ActivityImportService(
    CarbonFootprintDbContext db, IOperationAuthorizer authorizer, IOrganizationScope scope, IActivityData activities) : IActivityImport
{
    private const int StoredErrorLimit = 1000;

    // Rows saved and tracked together; reference data is re-read for each batch.
    private const int SaveBatchSize = 100;

    public async Task<ActivityImportOutcome> ImportAsync(
        OperationContext context, Guid projectVersionId, byte[] content, string fileName, bool commit, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.EditInventory, requireMfa: commit))
            return new(OperationStatus.Forbidden, null, null, 0, 0, false, []);
        var organizationId = scope.OrganizationId ?? throw new InvalidOperationException("缺少目前組織範圍。");
        var project = await db.InventoryProjectVersions.AsNoTracking().SingleOrDefaultAsync(item => item.Id == projectVersionId, cancellationToken);
        if (project is null) return new(OperationStatus.NotFound, null, null, 0, 0, false, []);

        var sha256 = Convert.ToHexStringLower(SHA256.HashData(content));
        var errors = new List<ImportError>();
        IReadOnlyList<ImportRow> rows = [];
        var dataRows = 0;
        if (!InventoryWorkflow.AllowsEditing(Enum.Parse<InventoryWorkflowStatus>(project.WorkflowStatus)))
            errors.Add(new(0, null, "IMP-PROJECT-LOCKED", "盤查已送審或核准，不可匯入活動資料。"));
        else if (commit && await db.ActivityImportBatches.AnyAsync(item => item.InventoryProjectVersionId == project.Id
                     && item.SourceFileSha256 == sha256 && item.Status == "Committed", cancellationToken))
            errors.Add(new(0, null, "IMP-DUPLICATE-FILE", "相同內容的檔案已匯入此盤查版本；為避免重複資料，請改用新檔案或先移除既有活動。"));
        else
        {
            var (table, fileError) = ActivityImportTemplate.ReadTable(content, fileName);
            if (fileError is not null) errors.Add(fileError);
            else
            {
                dataRows = Math.Max(0, table.Skip(1).Count(row => !row.All(string.IsNullOrWhiteSpace)));
                (rows, var parseErrors) = ActivityImportTemplate.Parse(table, project.Id);
                errors.AddRange(parseErrors);
            }
        }

        var accepted = 0;
        if (rows.Count > 0)
        {
            // All rows share one transaction with interactive validation; nothing survives a dry run or any rejected row.
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            foreach (var chunk in rows.Chunk(SaveBatchSize))
            {
                var results = await activities.SaveManyAsync(context, [.. chunk.Select(row => row.Input)], cancellationToken);
                foreach (var (row, result) in chunk.Zip(results))
                {
                    if (result.Succeeded) accepted++;
                    else errors.Add(new(row.Row, null, "IMP-ROW-REJECTED", result.Message ?? string.Join("；", result.Details ?? [])));
                }
                db.ChangeTracker.Clear();
            }
            if (commit && errors.Count == 0) await transaction.CommitAsync(cancellationToken);
            else await transaction.RollbackAsync(cancellationToken);
        }

        var committed = commit && errors.Count == 0 && accepted > 0;
        var ordered = errors.OrderBy(item => item.Row).ThenBy(item => item.Column, StringComparer.Ordinal).ThenBy(item => item.Code, StringComparer.Ordinal).ToArray();
        var batch = new ActivityImportBatchRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            InventoryProjectVersionId = project.Id,
            TemplateVersion = ActivityImportTemplate.Version,
            SourceFileName = Path.GetFileName(fileName).Length > 260 ? Path.GetFileName(fileName)[..260] : Path.GetFileName(fileName),
            SourceFileSha256 = sha256,
            Mode = commit ? "Commit" : "DryRun",
            Status = committed ? "Committed" : ordered.Length == 0 ? "Validated" : "Rejected",
            DataRows = dataRows,
            AcceptedRows = committed || !commit ? accepted : 0,
            ErrorCount = ordered.Length,
            ErrorsJson = JsonSerializer.Serialize(ordered.Take(StoredErrorLimit)),
            CreatedBy = context.ActorId,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.ActivityImportBatches.Add(batch);
        OperationAudit.AppendTracked(db, context, organizationId, $"activity.import.{batch.Status.ToLowerInvariant()}", "ActivityImportBatch", batch.Id);
        await db.SaveChangesAsync(cancellationToken);
        var message = committed ? $"已匯入 {accepted} 筆活動。"
            : ordered.Length == 0 ? $"預檢通過：{accepted} 筆皆可匯入，尚未寫入。"
            : $"共 {ordered.Length} 個問題，未寫入任何活動。";
        return new(ordered.Length == 0 ? OperationStatus.Succeeded : OperationStatus.Invalid, batch.Id, sha256, dataRows,
            batch.AcceptedRows, committed, ordered, message);
    }
}
