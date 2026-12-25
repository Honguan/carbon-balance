using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Allocation;
using CarbonFootprint.Domain.Modules.Evidence;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Infrastructure.Governance;

public sealed class AllocationPoolService(CarbonFootprintDbContext db, IOperationAuthorizer authorizer, IOrganizationScope scope) : IAllocationPools
{
    private const string Resource = "AllocationPool";

    public async Task<OperationResult> CreateDraftAsync(OperationContext context, AllocationPoolInput input, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.EditInventory, requireMfa: false)) return OperationResult.Forbidden;
        var organizationId = scope.OrganizationId ?? throw new InvalidOperationException("缺少目前組織範圍。");
        var errors = AllocationPool.Validate(input.Definition, input.Bases).ToList();
        if (string.IsNullOrWhiteSpace(input.Name)) errors.Add("分配池名稱為必填。");
        if (input.PeriodStart > input.PeriodEnd) errors.Add("分配期間起日不可晚於迄日。");
        var productIds = input.Bases.Select(item => item.ProductVersionId).Distinct().ToArray();
        if (await db.ProductVersions.CountAsync(item => productIds.Contains(item.Id), cancellationToken) != productIds.Length)
            errors.Add("分配池中的產品不存在於目前組織。");
        if (input.FacilityId is { } facilityId && !await db.Facilities.AnyAsync(item => item.Id == facilityId, cancellationToken))
            errors.Add("所選廠區不存在於目前組織。");

        AllocationPoolRecord? previous = null;
        if (input.SupersedesPoolId is { } supersedesId)
        {
            previous = await db.AllocationPools.AsNoTracking().SingleOrDefaultAsync(item => item.Id == supersedesId, cancellationToken);
            if (previous is null) return OperationResult.NotFound;
            if (previous.Status != AllocationPoolStatus.Approved.ToString()) errors.Add("只能為已核准的分配池建立新版本。");
            if (await db.AllocationPools.AnyAsync(item => item.PoolKey == previous.PoolKey && item.Status == AllocationPoolStatus.Draft.ToString(), cancellationToken))
                errors.Add("此分配池已有待核准的新版本。");
        }
        if (errors.Count > 0) return OperationResult.Invalid("allocation", errors);

        var shares = AllocationPool.ComputeShares(input.Definition, input.Bases);
        var pool = new AllocationPoolRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            PoolKey = previous?.PoolKey ?? Guid.NewGuid(),
            VersionNumber = (previous?.VersionNumber ?? 0) + 1,
            FacilityId = input.FacilityId,
            Name = input.Name!.Trim(),
            ProcessDescription = input.ProcessDescription?.Trim() ?? string.Empty,
            PeriodStart = input.PeriodStart,
            PeriodEnd = input.PeriodEnd,
            Method = input.Definition.Method.ToString(),
            BasisUnitCode = input.Definition.BasisUnitCode.Trim(),
            Currency = Clean(input.Definition.Currency)?.ToUpperInvariant(),
            ValuationPeriod = Clean(input.Definition.ValuationPeriod),
            EvidenceReference = Clean(input.Definition.EvidenceReference),
            CalculationBasis = Clean(input.Definition.CalculationBasis),
            TotalBasis = input.Bases.Sum(item => item.BasisValue),
            Status = AllocationPoolStatus.Draft.ToString(),
            CreatedBy = context.ActorId,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.AllocationPools.Add(pool);
        db.AllocationPoolShares.AddRange(shares.Select(share => new AllocationPoolShareRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            AllocationPoolId = pool.Id,
            ProductVersionId = share.ProductVersionId,
            BasisValue = share.BasisValue,
            Share = share.Share
        }));
        OperationAudit.AppendTracked(db, context, organizationId, "allocation-pool.drafted", Resource, pool.Id);
        await db.SaveChangesAsync(cancellationToken);
        return OperationResult.Success($"分配池「{pool.Name}」第 {pool.VersionNumber} 版已建立，待其他成員核准。");
    }

    public async Task<OperationResult> ApproveAsync(OperationContext context, Guid poolId, uint rowVersion, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsAllowedAsync(context, OrganizationPermission.ReviewInventory, requireMfa: true)) return OperationResult.Forbidden;
        var organizationId = scope.OrganizationId ?? throw new InvalidOperationException("缺少目前組織範圍。");
        var pool = await db.AllocationPools.SingleOrDefaultAsync(item => item.Id == poolId, cancellationToken);
        if (pool is null) return OperationResult.NotFound;
        if (pool.RowVersion != rowVersion) return await StaleAsync();
        if (pool.Status != AllocationPoolStatus.Draft.ToString()) return OperationResult.Invalid("allocation", "只有草稿分配池可以核准。");
        if (pool.CreatedBy is not null && pool.CreatedBy == context.ActorId)
            return OperationResult.Invalid("allocation", "職責分離：建立分配池的成員不可核准自己的分配池。");

        // Re-validate the stored values so an approved pool is always internally consistent.
        var shares = await db.AllocationPoolShares.AsNoTracking().Where(item => item.AllocationPoolId == pool.Id).ToArrayAsync(cancellationToken);
        var recomputed = AllocationPool.ComputeShares(
            new AllocationPoolDefinition(Enum.Parse<AllocationMethod>(pool.Method), pool.BasisUnitCode, pool.Currency, pool.ValuationPeriod,
                pool.EvidenceReference, pool.CalculationBasis),
            shares.Select(item => new AllocationBasis(item.ProductVersionId, item.BasisValue)).ToArray());
        if (recomputed.Any(item => shares.Single(share => share.ProductVersionId == item.ProductVersionId).Share != item.Share))
            return OperationResult.Invalid("allocation", "分配池保存的比例與基準值不一致，請重新建立。");

        foreach (var previous in await db.AllocationPools.Where(item => item.PoolKey == pool.PoolKey
                     && item.Status == AllocationPoolStatus.Approved.ToString()).ToArrayAsync(cancellationToken))
        {
            previous.Status = AllocationPoolStatus.Superseded.ToString();
        }
        pool.Status = AllocationPoolStatus.Approved.ToString();
        pool.ApprovedBy = context.ActorId;
        pool.ApprovedAt = DateTimeOffset.UtcNow;
        await EvidenceDocumentService.LockRetentionAsync(db, EvidenceTargetTypes.AllocationPool, [pool.Id], cancellationToken);
        OperationAudit.AppendTracked(db, context, organizationId, "allocation-pool.approved", Resource, pool.Id);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return await StaleAsync();
        }
        return OperationResult.Success($"分配池「{pool.Name}」第 {pool.VersionNumber} 版已核准。");

        async Task<OperationResult> StaleAsync()
        {
            await OperationAudit.RecordStaleRejectionAsync(db, context, pool.OrganizationId, "ApprovePool", Resource, pool.Id, cancellationToken);
            return OperationResult.Conflict;
        }
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
