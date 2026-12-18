using System.Text.Json;
using CarbonFootprint.Domain.Modules.Calculations;

namespace CarbonFootprint.Unit.Tests;

public sealed class CalculationRunComparisonTests
{
    private static readonly Guid Steel = Guid.NewGuid();
    private static readonly Guid Truck = Guid.NewGuid();
    private static readonly Guid Paint = Guid.NewGuid();
    private static readonly Guid SteelInNewVersion = Guid.NewGuid();
    private static readonly Guid FactorA = Guid.NewGuid();
    private static readonly Guid FactorB = Guid.NewGuid();

    [Fact]
    public void Compare_FindsAddedRemovedAndChangedRecords_AndQuantifiesResultsWithHotspots()
    {
        var baseline = new ComparedRun(Guid.NewGuid(), Manifest("1 kg",
                [Activity(Steel, "RawMaterial", "Steel", 10m, FactorA), Activity(Truck, "Distribution", "Truck", 5m, FactorA)]),
            new Dictionary<Guid, decimal> { [Steel] = 20m, [Truck] = 10m }, ["W-OLD"]);
        // A new inventory version: steel has a new id but the same natural key; truck removed; paint added.
        var candidate = new ComparedRun(Guid.NewGuid(), Manifest("2 kg",
                [Activity(SteelInNewVersion, "RawMaterial", "Steel", 12m, FactorB), Activity(Paint, "Manufacturing", "Paint", 1m, FactorA)]),
            new Dictionary<Guid, decimal> { [SteelInNewVersion] = 36m, [Paint] = 2m }, ["W-NEW"]);

        var result = CalculationRunComparison.Compare(baseline, candidate);

        Assert.Contains(result.Changes, item => item is { Area: "Project", Field: "functionalUnit", Before: "1 kg", After: "2 kg" });
        Assert.Contains(result.Changes, item => item is { Kind: RecordChangeKind.Changed, Area: "Activity", Field: "canonicalValue", Before: "10", After: "12" });
        Assert.Contains(result.Changes, item => item.Kind == RecordChangeKind.Changed && item.Field == "factorVersionId");
        Assert.Contains(result.Changes, item => item is { Kind: RecordChangeKind.Removed, Area: "Activity" } && item.Key.Contains("Truck"));
        Assert.Contains(result.Changes, item => item is { Kind: RecordChangeKind.Added, Area: "Activity" } && item.Key.Contains("Paint"));
        Assert.Contains(result.Changes, item => item is { Kind: RecordChangeKind.Removed, Area: "Validation", Key: "W-OLD" });
        Assert.Contains(result.Changes, item => item is { Kind: RecordChangeKind.Added, Area: "Validation", Key: "W-NEW" });

        Assert.Equal((30m, 38m, 8m, 26.6667m), (result.Product.Baseline, result.Product.Candidate, result.Product.Delta, result.Product.Percent!.Value));
        var raw = result.Stages.Single(item => item.Key == "RawMaterial");
        Assert.Equal((20m, 36m, 80m), (raw.Baseline, raw.Candidate, raw.Percent!.Value));
        Assert.Null(result.Stages.Single(item => item.Key == "Manufacturing").Percent);
        Assert.Equal(result.Product.Delta, result.Stages.Sum(item => item.Delta));
        Assert.Equal(["RawMaterial／Steel", "Distribution／Truck", "Manufacturing／Paint"], result.Hotspots.Select(item => item.Key));
    }

    [Fact]
    public void Scenario_ReplacesOnlyTheChosenFactorWithTheOfficialFormula()
    {
        var lines = new[]
        {
            (Steel, FactorA, 10m, 0.5m, 10m),
            (Truck, FactorB, 4m, 1m, 8m)
        };

        var scenario = CalculationRunComparison.ScenarioWithFactor(lines, FactorA, 3m);

        Assert.Equal(ActivityEmissionFormula.Calculate(10m, 3m, 0.5m), scenario[Steel]);
        Assert.Equal(8m, scenario[Truck]);
    }

    private static string Manifest(string functionalUnit, object[] activities) => JsonSerializer.Serialize(new
    {
        functionalUnit,
        ruleSetVersion = "pcr-formulas-v1",
        stages = new[] { new { stage = "RawMaterial", isApplicable = true, reason = (string?)null } },
        activities
    });

    private static object Activity(Guid id, string stage, string name, decimal canonicalValue, Guid factorVersionId) => new
    {
        id,
        stage,
        name,
        kind = "Material",
        supplierOrScenario = "",
        canonicalValue,
        factorVersionId,
        allocationFactor = 1m,
        evidenceSha256 = (string?)null
    };
}
