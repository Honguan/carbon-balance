using CarbonFootprint.Application.Factors;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Factors;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Infrastructure.Governance;

/// <summary>
/// Saves an organization's setting for one global factor. The global master versions are never touched; an override
/// must be the organization's own factor, which keeps going through draft, review and publication.
/// </summary>
public sealed class FactorCatalogueSettingsService(
    CarbonFootprintDbContext db, IOperationAuthorizer authorizer, IOrganizationScope scope) : IFactorCatalogueSettings
{
    public async Task<OperationResult> SaveAsync(
        OperationContext context, FactorCatalogueSettingInput input, uint? rowVersion, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.ManageFactors, requireMfa: true)) return OperationResult.Forbidden;
        var organizationId = scope.OrganizationId ?? throw new InvalidOperationException("缺少目前組織範圍。");
        if (!await db.EmissionFactorVersions.AnyAsync(item => item.FactorId == input.FactorId && item.OrganizationId == null, cancellationToken))
            return OperationResult.NotFound;
        var alias = input.Alias?.Trim() ?? string.Empty;
        if (alias.Length > 500) return OperationResult.Invalid("factorSetting", "別名不可超過 500 字。");
        if (input.AllowedActivityKinds.Any(kind => !Enum.IsDefined(kind)))
            return OperationResult.Invalid("factorSetting", "活動類型不在受控清單中。");
        if (input.OverrideFactorId is { } overrideId && !await db.EmissionFactorVersions.AnyAsync(item => item.FactorId == overrideId
                && item.OrganizationId == organizationId && item.PublicationStatus == FactorPublicationStatus.Published.ToString(), cancellationToken))
            return OperationResult.Invalid("factorSetting", "覆寫係數必須是本組織已審查發布的係數。");

        var setting = await db.OrganizationFactorSettings.SingleOrDefaultAsync(item => item.FactorId == input.FactorId, cancellationToken);
        if (setting is null)
        {
            if (rowVersion is not null) return OperationResult.Conflict;
            setting = new OrganizationFactorSettingRecord { Id = Guid.NewGuid(), OrganizationId = organizationId, FactorId = input.FactorId };
            db.OrganizationFactorSettings.Add(setting);
        }
        else if (rowVersion != setting.RowVersion)
        {
            await OperationAudit.RecordStaleRejectionAsync(db, context, organizationId, "SaveFactorSetting", "OrganizationFactorSetting", setting.Id, cancellationToken);
            return OperationResult.Conflict;
        }
        setting.Hidden = input.Hidden;
        setting.Alias = alias;
        setting.AllowedActivityKinds = string.Join(',', input.AllowedActivityKinds.Distinct().Order().Select(kind => kind.ToString()));
        setting.OverrideFactorId = input.OverrideFactorId;
        setting.UpdatedAt = DateTimeOffset.UtcNow;
        OperationAudit.AppendTracked(db, context, organizationId, "factor.catalogue-setting.saved", "OrganizationFactorSetting", setting.Id);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return OperationResult.Success("係數目錄設定已儲存；全域官方係數本身未變更。");
        }
        catch (DbUpdateException)
        {
            // A concurrent save of the same setting (unique organization/factor or stale xmin) is reported, not merged.
            return OperationResult.Conflict;
        }
    }
}
