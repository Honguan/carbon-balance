using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Domain.Modules.Standards;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CarbonFootprint.Infrastructure.Governance;

public sealed class InventoryProjectService(CarbonFootprintDbContext db, IOperationAuthorizer authorizer, IOrganizationScope scope) : IInventoryProjects
{
    private const string StageResource = "LifecycleStageDeclaration";
    private const string ProjectResource = "InventoryProjectVersion";
    private const int DeclarationMaxLength = 4000;
    private Guid OrganizationId => scope.OrganizationId ?? throw new InvalidOperationException("缺少目前組織範圍。");

    public async Task<OperationResult> CreateAsync(OperationContext context, InventoryInput input, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.EditInventory, requireMfa: false)) return OperationResult.Forbidden;
        if (input.PeriodStart > input.PeriodEnd
            || string.IsNullOrWhiteSpace(input.FunctionalUnit)
            || string.IsNullOrWhiteSpace(input.DeclaredUnit)
            || string.IsNullOrWhiteSpace(input.SystemBoundary)
            || string.IsNullOrWhiteSpace(input.AllocationMethod)
            || string.IsNullOrWhiteSpace(input.AllocationReason))
        {
            return OperationResult.Invalid("inventory", "請提供有效期間、功能單位與 PCR 版本識別。");
        }
        var (declarations, declarationErrors) = ReadDeclarations(input.Exclusions, input.Assumptions, input.EstimationReason);
        if (declarationErrors.Length > 0) return OperationResult.Invalid("inventory", declarationErrors);
        if (input.ProductVersionId == Guid.Empty || input.PcrVersionId == Guid.Empty)
        {
            return OperationResult.Invalid("inventory", "請先建立並選擇產品版本與已發布 PCR 版本。");
        }

        var organizationId = OrganizationId;
        var productContext = await (
                from version in db.ProductVersions.AsNoTracking()
                join product in db.Products.AsNoTracking() on version.ProductId equals product.Id
                where version.Id == input.ProductVersionId && version.OrganizationId == organizationId
                select new { version.Id, product.CategoryCode })
            .SingleOrDefaultAsync(cancellationToken);
        if (productContext is null) return OperationResult.Invalid("productVersionId", "所選產品版本不存在或不屬於目前組織。");

        var pcr = await db.PcrVersions.SingleOrDefaultAsync(
            item => item.Id == input.PcrVersionId && item.OrganizationId == organizationId, cancellationToken);
        if (pcr is null) return OperationResult.Invalid("pcrVersionId", "所選 PCR 版本不存在或不屬於目前組織。");

        var pcrStageRules = await db.PcrStageRules.AsNoTracking()
            .Where(item => item.PcrVersionId == pcr.Id).OrderBy(item => item.LifecycleStage).ToArrayAsync(cancellationToken);
        var pcrRuleSet = PcrRuleSetMapper.ToRuleSet(pcr, pcrStageRules);
        var defaultStageApplicability = Enum.GetValues<LifecycleStage>().ToDictionary(
            stage => stage,
            stage => pcrRuleSet.StageRules.SingleOrDefault(item => item.Stage == stage)?.Requirement != PcrStageRequirement.Prohibited);
        var violations = PcrRuleEngine.Validate(
            pcrRuleSet,
            new PcrProjectContext(
                Guid.Empty, productContext.CategoryCode, input.PeriodEnd, input.FunctionalUnit.Trim(), input.DeclaredUnit.Trim(),
                input.SystemBoundary.Trim(), input.AllocationMethod.Trim(), defaultStageApplicability, [], declarations.Exclusions),
            requireCompleteInventory: false);
        if (violations.Count > 0)
        {
            return OperationResult.Invalid("inventory", violations.Select(violation => $"{violation.Code}：{violation.Message}").ToArray());
        }

        var nextVersion = (await db.InventoryProjectVersions
            .Where(item => item.ProductVersionId == input.ProductVersionId)
            .MaxAsync(item => (int?)item.VersionNumber, cancellationToken) ?? 0) + 1;
        var projectId = Guid.NewGuid();
        db.InventoryProjectVersions.Add(new InventoryProjectVersionRecord
        {
            Id = projectId,
            OrganizationId = organizationId,
            ProductVersionId = input.ProductVersionId,
            VersionNumber = nextVersion,
            PeriodStart = input.PeriodStart,
            PeriodEnd = input.PeriodEnd,
            FunctionalUnit = input.FunctionalUnit.Trim(),
            DeclaredUnit = input.DeclaredUnit.Trim(),
            SystemBoundary = input.SystemBoundary.Trim(),
            AllocationMethod = input.AllocationMethod.Trim(),
            AllocationReason = input.AllocationReason.Trim(),
            Exclusions = declarations.Exclusions,
            Assumptions = declarations.Assumptions,
            EstimationReason = declarations.EstimationReason,
            PcrVersionId = pcr.Id,
            PcrVersion = $"{pcr.RegistrationNumber}-v{pcr.VersionNumber}",
            WorkflowStatus = InventoryWorkflowStatus.Draft.ToString(),
            CreatedAt = DateTimeOffset.UtcNow
        });
        db.LifecycleStageDeclarations.AddRange(Enum.GetValues<LifecycleStage>().Select(stage => new LifecycleStageDeclarationRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            InventoryProjectVersionId = projectId,
            LifecycleStage = (int)stage,
            IsApplicable = defaultStageApplicability[stage],
            Reason = defaultStageApplicability[stage] ? string.Empty : "PCR 規則禁止納入此階段。"
        }));
        OperationAudit.AppendTracked(db, context, organizationId, "inventory.version.created", ProjectResource, projectId);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "ix_inventory_project_versions_product_version_id_version_number"
        })
        {
            db.ChangeTracker.Clear();
            return OperationResult.Invalid("inventory", "另一位使用者剛建立了此產品的盤查版本，請重新儲存以建立下一版。");
        }
        return OperationResult.Success($"盤查專案第 {nextVersion} 版已建立。", projectId);
    }

    public async Task<OperationResult> UpdateDeclarationsAsync(
        OperationContext context, Guid projectVersionId, string? exclusions, string? assumptions, string? estimationReason,
        uint rowVersion, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.EditInventory, requireMfa: false)) return OperationResult.Forbidden;
        var project = await db.InventoryProjectVersions.SingleOrDefaultAsync(item => item.Id == projectVersionId, cancellationToken);
        if (project is null) return OperationResult.NotFound;
        if (rowVersion != project.RowVersion) return await StaleAsync(context, "UpdateDeclarations", ProjectResource, project.Id, cancellationToken);
        if (!InventoryWorkflow.AllowsEditing(Enum.Parse<InventoryWorkflowStatus>(project.WorkflowStatus))) return OperationResult.BadRequest;

        var (declarations, errors) = ReadDeclarations(exclusions, assumptions, estimationReason);
        if (errors.Length > 0) return OperationResult.Invalid("declarations", errors);
        var cutoffThresholdPercent = await db.PcrVersions.AsNoTracking()
            .Where(item => item.Id == project.PcrVersionId).Select(item => item.CutoffThresholdPercent)
            .SingleOrDefaultAsync(cancellationToken);
        if (PcrRuleEngine.ValidateExclusions(cutoffThresholdPercent, declarations.Exclusions, project.Id.ToString()) is { } violation)
        {
            return OperationResult.Invalid("declarations", $"{violation.Code}：{violation.Message}");
        }

        project.Exclusions = declarations.Exclusions;
        project.Assumptions = declarations.Assumptions;
        project.EstimationReason = declarations.EstimationReason;
        OperationAudit.AppendTracked(db, context, OrganizationId, "inventory.declarations.changed", ProjectResource, project.Id);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return await StaleAsync(context, "UpdateDeclarations", ProjectResource, project.Id, cancellationToken);
        }
        return OperationResult.Success("排除項目、假設與估算理由已更新。", project.Id);
    }

    public async Task<OperationResult> SetStageApplicabilityAsync(
        OperationContext context, Guid projectVersionId, IReadOnlyList<StageApplicabilityInput> stages, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.EditInventory, requireMfa: false)) return OperationResult.Forbidden;
        var project = await db.InventoryProjectVersions.SingleOrDefaultAsync(item => item.Id == projectVersionId, cancellationToken);
        if (project is null) return OperationResult.NotFound;
        if (!InventoryWorkflow.AllowsEditing(Enum.Parse<InventoryWorkflowStatus>(project.WorkflowStatus))) return OperationResult.BadRequest;
        var declarations = await db.LifecycleStageDeclarations.Where(item => item.InventoryProjectVersionId == projectVersionId)
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        if (stages.Count == 0 || stages.DistinctBy(item => item.Id).Count() != stages.Count || stages.Any(item => !declarations.ContainsKey(item.Id)))
            return OperationResult.NotFound;
        var requirements = await db.PcrStageRules.AsNoTracking().Where(item => item.PcrVersionId == project.PcrVersionId)
            .ToDictionaryAsync(item => item.LifecycleStage, item => item.Requirement, cancellationToken);
        var stagesWithActivities = await db.ActivityData.Where(item => item.InventoryProjectVersionId == projectVersionId && item.RetiredAt == null)
            .Select(item => item.LifecycleStage).Distinct().ToArrayAsync(cancellationToken);

        var errors = new List<string>();
        var changed = new List<LifecycleStageDeclarationRecord>();
        foreach (var input in stages)
        {
            var declaration = declarations[input.Id];
            if (input.RowVersion != declaration.RowVersion)
                return await StaleAsync(context, "SetStageApplicability", StageResource, declaration.Id, cancellationToken);
            var reason = input.IsApplicable ? string.Empty : input.Reason?.Trim() ?? string.Empty;
            if (input.IsApplicable == declaration.IsApplicable && reason == declaration.Reason) continue;

            var name = InventoryLabels.Stage((LifecycleStage)declaration.LifecycleStage);
            if (Enum.TryParse<PcrStageRequirement>(requirements.GetValueOrDefault(declaration.LifecycleStage), out var requirement)
                && ((requirement == PcrStageRequirement.Mandatory && !input.IsApplicable) || (requirement == PcrStageRequirement.Prohibited && input.IsApplicable)))
                errors.Add($"{name}：階段適用性不可違反已選 PCR 的必要或禁止規則。");
            else if (!input.IsApplicable && reason.Length == 0) errors.Add($"{name}：不適用階段必須填寫原因。");
            else if (reason.Length > 2000) errors.Add($"{name}：不適用原因不可超過 2000 字。");
            else if (!input.IsApplicable && stagesWithActivities.Contains(declaration.LifecycleStage))
                errors.Add($"{name}：已有活動數據的階段不可標記為不適用。");
            else
            {
                declaration.IsApplicable = input.IsApplicable;
                declaration.Reason = reason;
                changed.Add(declaration);
            }
        }
        if (errors.Count > 0)
        {
            db.ChangeTracker.Clear();
            return OperationResult.Invalid("stage", errors);
        }

        foreach (var declaration in changed)
            OperationAudit.AppendTracked(db, context, OrganizationId, "inventory.stage.applicability.changed", StageResource, declaration.Id);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            var staleId = (exception.Entries[0].Entity as LifecycleStageDeclarationRecord)?.Id ?? changed[0].Id;
            return await StaleAsync(context, "SetStageApplicability", StageResource, staleId, cancellationToken);
        }
        return OperationResult.Success("階段適用性已儲存。", project.Id);
    }

    /// <summary>Trimmed free-text declarations and the reasons they cannot be stored.</summary>
    private static ((string Exclusions, string Assumptions, string EstimationReason) Values, string[] Errors) ReadDeclarations(
        string? exclusions, string? assumptions, string? estimationReason)
    {
        var values = (Exclusions: exclusions?.Trim() ?? string.Empty, Assumptions: assumptions?.Trim() ?? string.Empty,
            EstimationReason: estimationReason?.Trim() ?? string.Empty);
        var errors = new[] { ("排除項目與理由", values.Exclusions), ("假設", values.Assumptions), ("估算／替代資料理由", values.EstimationReason) }
            .Where(field => field.Item2.Length > DeclarationMaxLength)
            .Select(field => $"{field.Item1}不可超過 {DeclarationMaxLength} 字。")
            .ToArray();
        return (values, errors);
    }

    private async Task<OperationResult> StaleAsync(
        OperationContext context, string operation, string resourceType, Guid resourceId, CancellationToken cancellationToken)
    {
        await OperationAudit.RecordStaleRejectionAsync(db, context, OrganizationId, operation, resourceType, resourceId, cancellationToken);
        return OperationResult.Conflict;
    }
}
