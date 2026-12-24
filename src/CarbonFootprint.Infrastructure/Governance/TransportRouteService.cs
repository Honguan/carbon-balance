using System.Text.Json;
using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Domain.Modules.Transport;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Infrastructure.Governance;

public sealed class TransportRouteService(
    CarbonFootprintDbContext db, IOperationAuthorizer authorizer, IOrganizationScope scope, IActivityData activities) : ITransportRoutes
{
    private const string Resource = "TransportRouteTemplate";

    public async Task<OperationResult> SaveTemplateAsync(
        OperationContext context, Guid projectVersionId, string? chainName, string? templateName, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.EditInventory, requireMfa: false)) return OperationResult.Forbidden;
        var name = templateName?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 200) return Invalid("範本名稱為必填，最多 200 個字元。");
        if (await db.TransportRouteTemplates.AnyAsync(item => item.Name == name && item.RetiredAt == null, cancellationToken))
            return Invalid($"已有名為「{name}」的路線範本。");
        var legs = (await db.ActivityData.AsNoTracking()
                .Where(item => item.InventoryProjectVersionId == projectVersionId && item.RetiredAt == null && item.TransportLegJson != null)
                .ToArrayAsync(cancellationToken))
            .Select(item => ActivityInputs.From(item) with { TransportLeg = JsonSerializer.Deserialize<TransportLeg>(item.TransportLegJson!) })
            .Where(item => item.TransportLeg!.ChainName == chainName).OrderBy(item => item.TransportLeg!.Sequence)
            .Select(item => item with { InventoryProjectVersionId = Guid.Empty, TransportWeightKg = null, AllocationFactor = null, SourceReference = null })
            .ToArray();
        if (legs.Length == 0) return OperationResult.NotFound;

        var template = new TransportRouteTemplateRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = scope.OrganizationId ?? throw new InvalidOperationException("缺少目前組織範圍。"),
            Name = name,
            LegsJson = JsonSerializer.Serialize(legs),
            CreatedBy = context.ActorId,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.TransportRouteTemplates.Add(template);
        OperationAudit.AppendTracked(db, context, template.OrganizationId, "transport-route.created", Resource, template.Id);
        await db.SaveChangesAsync(cancellationToken);
        return OperationResult.Success($"已儲存路線範本「{name}」（{legs.Length} 段）。", projectVersionId);
    }

    public async Task<OperationResult> ApplyTemplateAsync(OperationContext context, RouteApplication application, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.EditInventory, requireMfa: false)) return OperationResult.Forbidden;
        var template = await db.TransportRouteTemplates.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == application.TemplateId && item.RetiredAt == null, cancellationToken);
        if (template is null) return OperationResult.NotFound;
        var chainName = application.ChainName?.Trim();
        if (string.IsNullOrEmpty(chainName) || application.WeightKg is null or <= 0m) return Invalid("請填寫新的運輸鏈名稱與大於 0 的運輸重量。");
        var existing = await db.ActivityData.AsNoTracking()
            .Where(item => item.InventoryProjectVersionId == application.InventoryProjectVersionId && item.RetiredAt == null && item.TransportLegJson != null)
            .Select(item => item.TransportLegJson!).ToArrayAsync(cancellationToken);
        if (existing.Any(json => JsonSerializer.Deserialize<TransportLeg>(json)!.ChainName == chainName))
            return Invalid($"此盤查已有運輸鏈「{chainName}」，請使用其他名稱。");

        var inputs = ReadLegs(template).Select(item => item with
        {
            InventoryProjectVersionId = application.InventoryProjectVersionId,
            TransportWeightKg = application.WeightKg,
            AllocationFactor = application.AllocationFactor,
            SourceReference = application.SourceReference,
            TransportLeg = item.TransportLeg! with { ChainName = chainName }
        }).ToArray();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var results = await activities.SaveManyAsync(context, inputs, cancellationToken);
        if (results.Any(item => !item.Succeeded))
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return OperationResult.Invalid("route", results.Zip(inputs).Where(item => !item.First.Succeeded)
                .Select(item => $"第 {item.Second.TransportLeg!.Sequence} 段：{item.First.Message ?? string.Join("；", item.First.Details ?? ["無法建立。"])}").ToArray());
        }
        await transaction.CommitAsync(cancellationToken);
        return OperationResult.Success($"已由範本「{template.Name}」建立 {inputs.Length} 段運輸活動。", application.InventoryProjectVersionId);
    }

    public async Task<OperationResult> RetireTemplateAsync(OperationContext context, Guid templateId, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.EditInventory, requireMfa: false)) return OperationResult.Forbidden;
        var template = await db.TransportRouteTemplates.SingleOrDefaultAsync(item => item.Id == templateId && item.RetiredAt == null, cancellationToken);
        if (template is null) return OperationResult.NotFound;
        template.RetiredAt = DateTimeOffset.UtcNow;
        OperationAudit.AppendTracked(db, context, template.OrganizationId, "transport-route.retired", Resource, template.Id);
        await db.SaveChangesAsync(cancellationToken);
        return OperationResult.Success($"已停用路線範本「{template.Name}」。");
    }

    public static IReadOnlyList<ActivityInput> ReadLegs(TransportRouteTemplateRecord template) =>
        JsonSerializer.Deserialize<ActivityInput[]>(template.LegsJson)!;

    private static OperationResult Invalid(string message) => OperationResult.Invalid("route", message);
}
