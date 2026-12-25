using System.Text.Json;
using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Factors;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Domain.Modules.Units;
using CarbonFootprint.Domain.Modules.Evidence;
using CarbonFootprint.Domain.Modules.Transport;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Infrastructure.Governance;

public sealed class ActivityDataService(
    CarbonFootprintDbContext db, IOperationAuthorizer authorizer, IOrganizationScope scope, IEvidenceDocuments evidence) : IActivityData
{
    private const string ActivityResource = "ActivityDataVersion";
    private Guid OrganizationId => scope.OrganizationId ?? throw new InvalidOperationException("缺少目前組織範圍。");

    public async Task<OperationResult> SaveAsync(
        OperationContext context, ActivityInput input, Guid? supersedesActivityId, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.EditInventory, requireMfa: false)) return OperationResult.Forbidden;
        return await AddAsync(context, input, supersedesActivityId, new ReferenceData(), saveNow: true, cancellationToken);
    }

    /// <summary>Validates one input and tracks its activity and audit records; without <c>saveNow</c> the caller saves.</summary>
    private async Task<OperationResult> AddAsync(
        OperationContext context, ActivityInput input, Guid? supersedesActivityId, ReferenceData references, bool saveNow,
        CancellationToken cancellationToken)
    {
        var organizationId = OrganizationId;
        var existing = supersedesActivityId.HasValue
            ? await db.ActivityData.SingleOrDefaultAsync(
                item => item.Id == supersedesActivityId.Value && item.InventoryProjectVersionId == input.InventoryProjectVersionId
                    && item.RetiredAt == null, cancellationToken)
            : null;
        if (supersedesActivityId.HasValue && existing is null) return OperationResult.NotFound;
        if (input.InventoryProjectVersionId == Guid.Empty || input.FactorVersionId == Guid.Empty)
        {
            return Invalid("請先建立盤查版本並選擇已發布排放係數。");
        }

        var project = await references.GetAsync(("project", input.InventoryProjectVersionId), () => db.InventoryProjectVersions.SingleOrDefaultAsync(
            item => item.Id == input.InventoryProjectVersionId && item.OrganizationId == organizationId, cancellationToken));
        var factor = await references.GetAsync(("factor", input.FactorVersionId), () => db.EmissionFactorVersions.SingleOrDefaultAsync(
            item => item.Id == input.FactorVersionId && (item.OrganizationId == organizationId || item.OrganizationId == null)
                && item.PublicationStatus == FactorPublicationStatus.Published.ToString(),
            cancellationToken));
        if (project is null || factor is null) return Invalid("所選盤查版本或排放係數不存在於目前組織。");
        if (factor.OrganizationId is null && existing?.FactorVersionId != factor.Id
            && await references.GetAsync(("setting", factor.FactorId), () => db.OrganizationFactorSettings.SingleOrDefaultAsync(
                item => item.FactorId == factor.FactorId, cancellationToken)) is { } setting)
        {
            // Settings govern new selections; an activity keeping its current factor stays editable.
            if (setting.Hidden) return Invalid("此全域係數已被組織隱藏，不可用於新活動。");
            if (setting.OverrideFactorId is not null) return Invalid("此全域係數已由組織覆寫係數取代，請改選覆寫係數。");
            var allowed = setting.AllowedActivityKinds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (allowed.Length > 0 && !allowed.Contains(input.ActivityKind.ToString(), StringComparer.Ordinal))
                return Invalid("此全域係數已被組織限制，不適用於此活動類型。");
        }
        if (!AllowsEditing(project)) return Invalid("盤查已送審或核准，不可再新增活動資料。");

        var stageDeclaration = await references.GetAsync(("stage", project.Id, input.LifecycleStage), () => db.LifecycleStageDeclarations.SingleOrDefaultAsync(
            item => item.InventoryProjectVersionId == project.Id && item.LifecycleStage == (int)input.LifecycleStage, cancellationToken));
        if (stageDeclaration is null || !stageDeclaration.IsApplicable) return Invalid("不適用階段不可新增活動數據。");

        var factorVersion = new EmissionFactorVersion(
            factor.Id, factor.FactorId, factor.VersionNumber, factor.Name, factor.Value, factor.NumeratorUnitCode,
            factor.DenominatorUnitCode, factor.Geography, factor.ValidFrom, factor.ValidTo,
            Enum.Parse<FactorPublicationStatus>(factor.PublicationStatus), factor.SourceDatasetVersion, factor.LicenseCode,
            Enum.Parse<FactorReviewStatus>(factor.ReviewStatus), factor.Applicability);
        if (!factorVersion.IsSelectableOn(project.PeriodEnd)) return Invalid("係數版本未發布、已撤回或不在盤查期間有效範圍。");

        if (input.AllocationPoolId is { } poolId)
        {
            var pool = await references.GetAsync(("pool", poolId), () => db.AllocationPools.AsNoTracking().SingleOrDefaultAsync(
                item => item.Id == poolId && item.Status == Domain.Modules.Allocation.AllocationPoolStatus.Approved.ToString(), cancellationToken));
            var share = pool is null ? null : await references.GetAsync(("share", pool.Id, project.ProductVersionId), () => db.AllocationPoolShares.AsNoTracking().SingleOrDefaultAsync(
                item => item.AllocationPoolId == pool.Id && item.ProductVersionId == project.ProductVersionId, cancellationToken));
            if (share is null) return Invalid("所選分配池未核准、已被取代或不包含此盤查的產品。");
            input = input with { AllocationFactor = share.Share };
        }

        if (input.QualityAssessment is { IsEmpty: true }) input = input with { QualityAssessment = null };
        if (input.QualityAssessment is { } quality && quality.Validate() is { Count: > 0 } qualityErrors)
            return OperationResult.Invalid("activity", qualityErrors);
        if (input.TransportLeg is { IsEmpty: true }) input = input with { TransportLeg = null };
        HashSet<(string, int)>? chainLegs = null;
        if (input.TransportLeg is { } leg)
        {
            if (!ActivityAmountFormula.IsTransport(input.ActivityKind)) return Invalid("只有運輸活動可以設定運輸路段。");
            var legErrors = leg.Validate();
            if (legErrors.Count > 0) return OperationResult.Invalid("activity", legErrors);
            leg = leg.Normalize();
            chainLegs = await references.GetAsync(("legs", project.Id), async () => (await db.ActivityData.AsNoTracking()
                .Where(item => item.InventoryProjectVersionId == project.Id && item.RetiredAt == null && item.TransportLegJson != null
                    && item.Id != supersedesActivityId)
                .Select(item => item.TransportLegJson!).ToArrayAsync(cancellationToken))
                .Select(json => JsonSerializer.Deserialize<TransportLeg>(json)!).Select(item => (item.ChainName, item.Sequence)).ToHashSet());
            if (chainLegs.Contains((leg.ChainName, leg.Sequence)))
                return Invalid($"運輸鏈「{leg.ChainName}」已有第 {leg.Sequence} 段。");
            input = input with { TransportLeg = leg };
        }

        var hasName = TryResolveControlledValue(input.ActivityName, input.ActivityNameOther, out var name);
        var hasEquipment = TryResolveOptionalControlledValue(input.EquipmentCategory, input.EquipmentCategoryOther, out var equipment);
        var hasSource = TryResolveControlledValue(input.DataSourceType, input.DataSourceTypeOther, out var sourceType);
        var hasProvider = TryResolveControlledValue(input.DataProviderType, input.DataProviderOther, out var provider);
        var hasMethod = TryResolveControlledValue(input.CollectionMethod, input.CollectionMethodOther, out var method);
        if (!hasName || !hasEquipment || !hasSource || !hasProvider || !hasMethod
            || string.IsNullOrWhiteSpace(input.SourceReference)
            || !ActivityKindRules.IsAllowed(input.LifecycleStage, input.ActivityKind)
            || input.AllocationFactor is null or <= 0m or > 1m
            || string.IsNullOrWhiteSpace(input.DataQuality)
            || (input.IsEstimated && string.IsNullOrWhiteSpace(input.EstimationReason)))
        {
            return Invalid("活動項目、來源類型、提供者、取得方式與來源參照皆為必填。");
        }

        try
        {
            var unitCatalogueVersion = await references.GetAsync(("unit-version", project.Id), async () => UnitCatalogue.ResolveVersion(await db.ActivityData
                .Where(item => item.InventoryProjectVersionId == project.Id && item.RetiredAt == null)
                .Select(item => item.ConversionRuleVersion).Distinct().ToArrayAsync(cancellationToken)));
            DerivedActivityAmount derived;
            if (input.ManagedFormulaId is { } managedId)
            {
                var managed = await references.GetAsync(("formula", managedId), () => db.ManagedFormulas.AsNoTracking().SingleOrDefaultAsync(
                    item => item.Id == managedId && item.Status == ManagedFormulaStatus.Published, cancellationToken));
                if (managed is null || managed.ActivityKind != input.ActivityKind.ToString()) return Invalid("所選組織公式未發布、已撤回或不適用此活動類型。");
                derived = FormulaGovernanceService.ToFormula(managed).Derive(input.ManagedInputs ?? new Dictionary<string, decimal?>());
            }
            else
            {
                derived = ActivityAmountFormula.Derive(
                    input.ActivityKind, input.RawValue, input.RawUnitCode!, input.TransportDistanceKm, input.TransportWeightKg,
                    input.UseLifetime, input.UseFrequency, input.UseConsumptionPerUse);
            }
            var canonicalUnitCode = ActivityAmountFormula.IsTransport(input.ActivityKind) ? derived.UnitCode : input.CanonicalUnitCode!;
            var unitRecords = await references.GetAsync(("units", unitCatalogueVersion, derived.UnitCode, canonicalUnitCode), () => db.Units
                .Where(item => item.CatalogueVersion == unitCatalogueVersion
                    && (item.Code == derived.UnitCode || item.Code == canonicalUnitCode))
                .ToArrayAsync(cancellationToken));
            var catalogue = new UnitCatalogue(unitCatalogueVersion, unitRecords.Select(item => new UnitDefinition(
                item.Id, item.Code, item.Dimension, item.ScaleToCanonical, item.OffsetToCanonical, item.CanonicalCode, item.CatalogueVersion,
                item.AliasesCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                string.IsNullOrWhiteSpace(item.CompositeExpression) ? null : item.CompositeExpression)));
            var canonicalValue = catalogue.Convert(derived.Value, derived.UnitCode, canonicalUnitCode);
            if (!string.Equals(canonicalUnitCode, factor.DenominatorUnitCode, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("活動標準單位必須等於係數分母單位。");
            }

            var scenario = string.Join("｜", new[] { input.SupplierOrScenario?.Trim(), $"計算基礎：{derived.FormulaTrace}" }
                .Where(item => !string.IsNullOrWhiteSpace(item)));
            if (scenario.Length > 1000) return Invalid("情境說明過長，與計算基礎合計最多 1000 個字元。");

            var newActivityId = Guid.NewGuid();
            if (existing is not null)
            {
                existing.RetiredAt = DateTimeOffset.UtcNow;
                OperationAudit.AppendTracked(db, context, organizationId, "activity.version.superseded", ActivityResource, existing.Id);
            }
            db.ActivityData.Add(new ActivityDataRecord
            {
                Id = newActivityId,
                OrganizationId = organizationId,
                InventoryProjectVersionId = project.Id,
                LifecycleStage = (int)input.LifecycleStage,
                Name = name,
                ActivityKind = input.ActivityKind.ToString(),
                SupplierOrScenario = scenario,
                EquipmentCategory = equipment,
                DataSourceType = sourceType,
                DataProvider = provider,
                CollectionMethod = method,
                SourceReference = input.SourceReference!.Trim(),
                RawValue = derived.Value,
                RawUnitCode = derived.UnitCode,
                CanonicalValue = canonicalValue,
                CanonicalUnitCode = canonicalUnitCode,
                ConversionRuleVersion = unitCatalogueVersion,
                AmountFormulaId = derived.FormulaId,
                ManagedFormulaId = input.ManagedFormulaId,
                FormulaInputsJson = JsonSerializer.Serialize(derived.Inputs),
                PeriodStart = project.PeriodStart,
                PeriodEnd = project.PeriodEnd,
                FactorVersionId = factor.Id,
                AllocationFactor = input.AllocationFactor.Value,
                AllocationPoolId = input.AllocationPoolId,
                TransportLegJson = input.TransportLeg is null ? null : JsonSerializer.Serialize(input.TransportLeg),
                QualityAssessmentJson = input.QualityAssessment is null ? null : JsonSerializer.Serialize(input.QualityAssessment),
                IsEstimated = input.IsEstimated,
                EstimationReason = input.EstimationReason?.Trim() ?? string.Empty,
                DataQuality = input.DataQuality!.Trim(),
                EvidenceSha256 = null
            });
            OperationAudit.AppendTracked(db, context, organizationId, "activity.version.created", ActivityResource, newActivityId);
            if (input.TransportLeg is { } added) chainLegs?.Add((added.ChainName, added.Sequence));
            if (saveNow) await db.SaveChangesAsync(cancellationToken);
            return OperationResult.Success(
                existing is null ? "活動數據已保存。" : "活動數據已更正；舊資料與佐證保留，新版本請重新附上適用佐證。", project.Id);
        }
        catch (DbUpdateConcurrencyException)
        {
            await OperationAudit.RecordStaleRejectionAsync(
                db, context, project.OrganizationId, "CorrectActivity", ActivityResource, supersedesActivityId!.Value, cancellationToken);
            return Invalid("此活動已由另一個操作更正或移除，請重新載入後再操作。");
        }
        catch (InvalidOperationException exception)
        {
            return Invalid(exception.Message);
        }
    }

    public async Task<IReadOnlyList<OperationResult>> SaveManyAsync(
        OperationContext context, IReadOnlyList<ActivityInput> inputs, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.EditInventory, requireMfa: false))
            return [.. inputs.Select(_ => OperationResult.Forbidden)];
        var references = new ReferenceData();
        var results = new List<OperationResult>(inputs.Count);
        foreach (var input in inputs) results.Add(await AddAsync(context, input, null, references, saveNow: false, cancellationToken));
        await db.SaveChangesAsync(cancellationToken);
        return results;
    }

    /// <summary>Reference rows read during one save call, keyed by kind and id.</summary>
    private sealed class ReferenceData
    {
        private readonly Dictionary<object, object?> _values = [];

        public async Task<T> GetAsync<T>(object key, Func<Task<T>> load)
        {
            if (!_values.TryGetValue(key, out var value)) _values[key] = value = await load();
            return (T)value!;
        }
    }

    public async Task<OperationResult> RetireAsync(OperationContext context, Guid activityId, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.EditInventory, requireMfa: false)) return OperationResult.Forbidden;
        var activity = await db.ActivityData.SingleOrDefaultAsync(item => item.Id == activityId && item.RetiredAt == null, cancellationToken);
        if (activity is null) return OperationResult.NotFound;
        var project = await db.InventoryProjectVersions.SingleAsync(item => item.Id == activity.InventoryProjectVersionId, cancellationToken);
        if (!AllowsEditing(project)) return OperationResult.BadRequest;

        activity.RetiredAt = DateTimeOffset.UtcNow;
        OperationAudit.AppendTracked(db, context, OrganizationId, "activity.retired", ActivityResource, activity.Id);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            await OperationAudit.RecordStaleRejectionAsync(db, context, OrganizationId, "RetireActivity", ActivityResource, activity.Id, cancellationToken);
            return OperationResult.Conflict;
        }
        return OperationResult.Success("活動已從目前盤查移除；歷史資料與佐證仍保留。", project.Id);
    }

    public Task<OperationResult> AttachEvidenceAsync(
        OperationContext context, Guid activityId, EvidenceUpload upload, CancellationToken cancellationToken) =>
        evidence.UploadAsync(context, EvidenceTargetTypes.Activity, activityId, upload, cancellationToken);

    private static OperationResult Invalid(string message) => OperationResult.Invalid("activity", message);

    private static bool AllowsEditing(InventoryProjectVersionRecord project) =>
        InventoryWorkflow.AllowsEditing(Enum.Parse<InventoryWorkflowStatus>(project.WorkflowStatus));

    private static bool TryResolveControlledValue(string? selected, string? other, out string value)
    {
        value = selected?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (!string.Equals(value, "__other__", StringComparison.Ordinal)) return true;
        value = other?.Trim() ?? string.Empty;
        return !string.IsNullOrWhiteSpace(value);
    }

    private static bool TryResolveOptionalControlledValue(string? selected, string? other, out string value)
    {
        value = string.Empty;
        return string.IsNullOrWhiteSpace(selected) || TryResolveControlledValue(selected, other, out value);
    }
}
