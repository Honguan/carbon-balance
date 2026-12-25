using System.Text.Json;
using CarbonFootprint.Application.Governance;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Domain.Modules.Units;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Infrastructure.Governance;

public sealed class FormulaGovernanceService(CarbonFootprintDbContext db, IOperationAuthorizer authorizer, IOrganizationScope scope) : IFormulaGovernance
{
    private const string Resource = "ManagedFormula";

    public async Task<OperationResult> DraftAsync(OperationContext context, FormulaDraftInput input, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.ManageFactors, requireMfa: false)) return OperationResult.Forbidden;
        if (input.Inputs.Any(item => item is null) || input.TestCases.Any(item => item is null)) return Invalid("輸入與手算案例不可為空值。");
        ManagedFormulaRecord? previous = null;
        if (input.SupersedesId is { } supersedesId)
        {
            previous = await db.ManagedFormulas.AsNoTracking().SingleOrDefaultAsync(item => item.Id == supersedesId, cancellationToken);
            if (previous is null) return OperationResult.NotFound;
            if (previous.Status != ManagedFormulaStatus.Published) return Invalid("只能為已發布的公式建立新版本。");
            if (previous.ActivityKind != input.Kind.ToString()) return Invalid("新版本的活動類型必須與原公式相同。");
            if (await db.ManagedFormulas.AnyAsync(item => item.FormulaKey == previous.FormulaKey && item.Status == ManagedFormulaStatus.Draft, cancellationToken))
                return Invalid("此公式已有待審查的新版本。");
        }
        var key = previous?.FormulaKey ?? Guid.NewGuid();
        var version = previous is null ? 1 : await db.ManagedFormulas.Where(item => item.FormulaKey == key).MaxAsync(item => item.VersionNumber, cancellationToken) + 1;
        var formula = new ManagedFormula(Guid.NewGuid(), version, input.Name?.Trim() ?? string.Empty, input.Kind, input.Expression?.Trim() ?? string.Empty,
            [.. input.Inputs.Select(item => new ManagedFormulaInput(item.Name.Trim(), item.Label.Trim(), item.UnitCode.Trim()))], input.OutputUnitCode?.Trim() ?? string.Empty);
        var basis = input.Basis?.Trim();
        var errors = formula.Validate(await UnitsAsync(cancellationToken), input.TestCases).ToList();
        if (string.IsNullOrEmpty(basis) || basis.Length > 2000) errors.Add("必須說明公式依據（PCR 條文、法規或方法文件），最多 2000 個字元。");
        if (errors.Count > 0) return OperationResult.Invalid("formula", errors);

        db.ManagedFormulas.Add(new ManagedFormulaRecord
        {
            Id = formula.Id,
            OrganizationId = scope.OrganizationId ?? throw new InvalidOperationException("缺少目前組織範圍。"),
            FormulaKey = key,
            VersionNumber = version,
            Name = formula.Name,
            ActivityKind = formula.Kind.ToString(),
            Expression = formula.Expression,
            InputsJson = JsonSerializer.Serialize(formula.Inputs),
            OutputUnitCode = formula.OutputUnitCode,
            Basis = basis!,
            TestCasesJson = JsonSerializer.Serialize(input.TestCases),
            Status = ManagedFormulaStatus.Draft,
            CreatedBy = context.ActorId,
            CreatedAt = DateTimeOffset.UtcNow
        });
        OperationAudit.AppendTracked(db, context, scope.OrganizationId.Value, "formula.drafted", Resource, formula.Id);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return OperationResult.Conflict;
        }
        return OperationResult.Success($"公式「{formula.Name}」第 {version} 版已通過手算案例並存為草稿，待其他成員審查。", resourceId: formula.Id);
    }

    public async Task<OperationResult> ReviewAsync(
        OperationContext context, Guid formulaId, uint rowVersion, bool approve, string? comment, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.ReviewInventory, requireMfa: true)) return OperationResult.Forbidden;
        var record = await db.ManagedFormulas.SingleOrDefaultAsync(item => item.Id == formulaId, cancellationToken);
        if (record is null) return OperationResult.NotFound;
        if (record.RowVersion != rowVersion) return await StaleAsync(context, "ReviewFormula", record, cancellationToken);
        if (record.Status != ManagedFormulaStatus.Draft) return Invalid("只有草稿可以審查。");
        if (context.ActorId is null || record.CreatedBy == context.ActorId) return Invalid("職責分離：建立公式的成員不可審查自己的公式。");
        var text = comment?.Trim() ?? string.Empty;
        if (text.Length > 2000 || (!approve && text.Length == 0)) return Invalid("退回時必須填寫原因，審查意見最多 2000 個字元。");
        if (approve)
        {
            // Units or evaluation rules may have changed since the draft was saved.
            var errors = ToFormula(record).Validate(await UnitsAsync(cancellationToken), ReadTestCases(record));
            if (errors.Count > 0) return OperationResult.Invalid("formula", errors);
            foreach (var previous in await db.ManagedFormulas
                         .Where(item => item.FormulaKey == record.FormulaKey && item.Status == ManagedFormulaStatus.Published).ToArrayAsync(cancellationToken))
            {
                Withdraw(previous, context, $"由第 {record.VersionNumber} 版取代");
            }
        }
        record.Status = approve ? ManagedFormulaStatus.Published : ManagedFormulaStatus.Rejected;
        record.ReviewedBy = context.ActorId;
        record.ReviewedAt = DateTimeOffset.UtcNow;
        record.ReviewComment = text;
        OperationAudit.AppendTracked(db, context, record.OrganizationId, approve ? "formula.published" : "formula.rejected", Resource, record.Id, text);
        return await SaveAsync(context, "ReviewFormula", record, approve ? $"公式「{record.Name}」第 {record.VersionNumber} 版已發布。" : $"公式「{record.Name}」第 {record.VersionNumber} 版已退回。", cancellationToken);
    }

    public async Task<OperationResult> WithdrawAsync(OperationContext context, Guid formulaId, uint rowVersion, string? reason, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.ManageFactors, requireMfa: true)) return OperationResult.Forbidden;
        var record = await db.ManagedFormulas.SingleOrDefaultAsync(item => item.Id == formulaId, cancellationToken);
        if (record is null) return OperationResult.NotFound;
        if (record.RowVersion != rowVersion) return await StaleAsync(context, "WithdrawFormula", record, cancellationToken);
        if (record.Status != ManagedFormulaStatus.Published) return Invalid("只有已發布的公式可以撤回。");
        var text = reason?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > 2000) return Invalid("撤回原因為必填，最多 2000 個字元。");
        Withdraw(record, context, text);
        return await SaveAsync(context, "WithdrawFormula", record, $"公式「{record.Name}」第 {record.VersionNumber} 版已撤回；歷史計算不受影響。", cancellationToken);
    }

    public static ManagedFormula ToFormula(ManagedFormulaRecord record) => new(
        record.Id, record.VersionNumber, record.Name, Enum.Parse<ActivityDataKind>(record.ActivityKind), record.Expression,
        JsonSerializer.Deserialize<ManagedFormulaInput[]>(record.InputsJson)!, record.OutputUnitCode, record.Status == ManagedFormulaStatus.Published);

    public static IReadOnlyList<ManagedFormulaTestCase> ReadTestCases(ManagedFormulaRecord record) =>
        JsonSerializer.Deserialize<ManagedFormulaTestCase[]>(record.TestCasesJson)!;

    private void Withdraw(ManagedFormulaRecord record, OperationContext context, string reason)
    {
        record.Status = ManagedFormulaStatus.Withdrawn;
        record.WithdrawnBy = context.ActorId;
        record.WithdrawnAt = DateTimeOffset.UtcNow;
        record.WithdrawalReason = reason;
        OperationAudit.AppendTracked(db, context, record.OrganizationId, "formula.withdrawn", Resource, record.Id, reason);
    }

    private async Task<UnitCatalogue> UnitsAsync(CancellationToken cancellationToken) => new(UnitCatalogue.CurrentVersion,
        (await db.Units.AsNoTracking().Where(item => item.CatalogueVersion == UnitCatalogue.CurrentVersion).ToArrayAsync(cancellationToken))
        .Select(item => new UnitDefinition(item.Id, item.Code, item.Dimension, item.ScaleToCanonical, item.OffsetToCanonical, item.CanonicalCode, item.CatalogueVersion)));

    private async Task<OperationResult> SaveAsync(
        OperationContext context, string operation, ManagedFormulaRecord record, string message, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return OperationResult.Success(message);
        }
        catch (DbUpdateConcurrencyException)
        {
            return await StaleAsync(context, operation, record, cancellationToken);
        }
    }

    private async Task<OperationResult> StaleAsync(
        OperationContext context, string operation, ManagedFormulaRecord record, CancellationToken cancellationToken)
    {
        await OperationAudit.RecordStaleRejectionAsync(db, context, record.OrganizationId, operation, Resource, record.Id, cancellationToken);
        return OperationResult.Conflict;
    }

    private static OperationResult Invalid(string message) => OperationResult.Invalid("formula", message);
}
