using CarbonFootprint.Domain.Modules.Allocation;

namespace CarbonFootprint.Unit.Tests;

public sealed class AllocationPoolTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), C = Guid.NewGuid();

    private static AllocationPoolDefinition Definition(AllocationMethod method) =>
        new(method, "kg", "TWD", "2026-Q1", "invoice-1", "meter readings per line");

    [Theory]
    [InlineData(AllocationMethod.Mass)]
    [InlineData(AllocationMethod.Energy)]
    [InlineData(AllocationMethod.Economic)]
    [InlineData(AllocationMethod.ProductionTime)]
    [InlineData(AllocationMethod.EquipmentRuntime)]
    [InlineData(AllocationMethod.FloorArea)]
    [InlineData(AllocationMethod.DirectMeasurement)]
    [InlineData(AllocationMethod.Custom)]
    public void EveryMethod_PartitionsByBasis_AndSharesSumToOne(AllocationMethod method)
    {
        var shares = AllocationPool.ComputeShares(Definition(method), [new(A, 1m), new(B, 1m), new(C, 1m)]);

        Assert.True(Math.Abs(shares.Sum(item => item.Share) - 1m) <= AllocationPool.SumTolerance);
        Assert.All(shares, share => Assert.Equal(0.333333333333333m, share.Share));
    }

    [Fact]
    public void HandComputedCase_MassSplit()
    {
        // 600 kg + 300 kg + 100 kg → 60 %, 30 %, 10 %
        var shares = AllocationPool.ComputeShares(Definition(AllocationMethod.Mass), [new(A, 600m), new(B, 300m), new(C, 100m)]);
        Assert.Equal([0.6m, 0.3m, 0.1m], shares.Select(item => item.Share));
        Assert.Equal(0m, AllocationPool.ComputeShares(Definition(AllocationMethod.Mass), [new(A, 5m), new(B, 0m)])[1].Share);
    }

    [Fact]
    public void InvalidPools_AreRejectedWithReasons()
    {
        Assert.Contains("分配基準總和必須大於零。", AllocationPool.Validate(Definition(AllocationMethod.Mass), [new(A, 0m), new(B, 0m)]));
        Assert.Contains("分配基準值不得為負。", AllocationPool.Validate(Definition(AllocationMethod.Mass), [new(A, -1m), new(B, 2m)]));
        Assert.Contains("分配池至少需要一個產品。", AllocationPool.Validate(Definition(AllocationMethod.Mass), []));
        Assert.Contains("同一產品在分配池中只能出現一次。", AllocationPool.Validate(Definition(AllocationMethod.Mass), [new(A, 1m), new(A, 1m)]));
        Assert.Contains("經濟分配必須記錄幣別、價格期間與來源佐證。",
            AllocationPool.Validate(Definition(AllocationMethod.Economic) with { Currency = null }, [new(A, 1m)]));
        Assert.Contains("直接量測與自訂方法必須說明計算依據。",
            AllocationPool.Validate(Definition(AllocationMethod.Custom) with { CalculationBasis = " " }, [new(A, 1m)]));
        Assert.Contains("分配方法不在受控清單中。", AllocationPool.Validate(Definition((AllocationMethod)99), [new(A, 1m)]));
        Assert.Throws<InvalidOperationException>(() => AllocationPool.ComputeShares(Definition(AllocationMethod.Mass), [new(A, 0m)]));
    }
}
