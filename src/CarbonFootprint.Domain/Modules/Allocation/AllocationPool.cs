namespace CarbonFootprint.Domain.Modules.Allocation;

/// <summary>Physical or value basis used to partition a shared resource. System expansion is not offered (needs domain rules).</summary>
public enum AllocationMethod
{
    Mass = 1,
    Energy = 2,
    Economic = 3,
    ProductionTime = 4,
    EquipmentRuntime = 5,
    FloorArea = 6,
    DirectMeasurement = 7,
    Custom = 8
}

public enum AllocationPoolStatus
{
    Draft = 1,
    Approved = 2,
    Superseded = 3
}

public sealed record AllocationBasis(Guid ProductVersionId, decimal BasisValue);

/// <param name="Share">BasisValue ÷ total basis, rounded half-to-even to <see cref="AllocationPool.SharePrecision"/> places.</param>
public sealed record AllocationShare(Guid ProductVersionId, decimal BasisValue, decimal Share);

/// <summary>Method-specific documentation a pool must carry before it can be approved.</summary>
public sealed record AllocationPoolDefinition(
    AllocationMethod Method,
    string BasisUnitCode,
    string? Currency,
    string? ValuationPeriod,
    string? EvidenceReference,
    string? CalculationBasis);

/// <summary>Partitions a shared resource across products by their basis values (share = basis ÷ Σ basis).</summary>
public static class AllocationPool
{
    /// <summary>Decimal places of a stored share; equals the precision of an activity's allocation factor.</summary>
    public const int SharePrecision = 15;

    /// <summary>
    /// Rounded shares may miss 1 by at most half a unit in the last place per product. Engineering tolerance pending
    /// domain review; it bounds pools to well under 1,000 products.
    /// </summary>
    public const decimal SumTolerance = 0.000000000001m;

    public static IReadOnlyList<string> Validate(AllocationPoolDefinition definition, IReadOnlyList<AllocationBasis> bases)
    {
        var errors = new List<string>();
        if (!Enum.IsDefined(definition.Method)) errors.Add("分配方法不在受控清單中。");
        if (string.IsNullOrWhiteSpace(definition.BasisUnitCode)) errors.Add("必須指定分配基準單位。");
        if (definition.Method == AllocationMethod.Economic
            && (string.IsNullOrWhiteSpace(definition.Currency) || string.IsNullOrWhiteSpace(definition.ValuationPeriod)
                || string.IsNullOrWhiteSpace(definition.EvidenceReference)))
            errors.Add("經濟分配必須記錄幣別、價格期間與來源佐證。");
        if (definition.Method is AllocationMethod.DirectMeasurement or AllocationMethod.Custom && string.IsNullOrWhiteSpace(definition.CalculationBasis))
            errors.Add("直接量測與自訂方法必須說明計算依據。");
        if (bases.Count == 0) errors.Add("分配池至少需要一個產品。");
        if (bases.Select(item => item.ProductVersionId).Distinct().Count() != bases.Count) errors.Add("同一產品在分配池中只能出現一次。");
        if (bases.Any(item => item.BasisValue < 0m)) errors.Add("分配基準值不得為負。");
        else if (bases.Count > 0 && bases.Sum(item => item.BasisValue) <= 0m) errors.Add("分配基準總和必須大於零。");
        return errors;
    }

    public static IReadOnlyList<AllocationShare> ComputeShares(AllocationPoolDefinition definition, IReadOnlyList<AllocationBasis> bases)
    {
        var errors = Validate(definition, bases);
        if (errors.Count > 0) throw new InvalidOperationException(string.Join("；", errors));
        var total = bases.Sum(item => item.BasisValue);
        var shares = bases.Select(item => new AllocationShare(item.ProductVersionId, item.BasisValue, Math.Round(item.BasisValue / total, SharePrecision, MidpointRounding.ToEven))).ToArray();
        if (Math.Abs(shares.Sum(item => item.Share) - 1m) > SumTolerance) throw new InvalidOperationException("分配比例總和不等於 100%。");
        return shares;
    }
}
