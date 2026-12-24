using System.Text.Json;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Units;

namespace CarbonFootprint.Unit.Tests;

public sealed class ManagedFormulaTests
{
    private static readonly UnitCatalogue Units = new("units-test", new[]
    {
        Unit("kg", "mass", 1m), Unit("g", "mass", 0.001m), Unit("kWh", "energy", 1m), Unit("piece", "count", 1m)
    });

    private static UnitDefinition Unit(string code, string dimension, decimal scale) => new(Guid.NewGuid(), code, dimension, scale, 0m, code, "units-test");

    internal static ManagedFormula PerPieceElectricity(string expression = "pieces * perPiece * (1 + loss)") => new(
        Guid.Parse("a0000000-0000-0000-0000-000000000001"), 1, "單件用電", ActivityDataKind.Energy, expression,
        [new("pieces", "產量", "piece"), new("perPiece", "單件用電", "kWh/piece"), new("loss", "損耗率", "1")], "kWh");

    private static ManagedFormulaTestCase Case(decimal expected, decimal pieces = 1200m) =>
        new(new Dictionary<string, decimal> { ["pieces"] = pieces, ["perPiece"] = 0.35m, ["loss"] = 0.05m }, expected);

    [Theory]
    [InlineData("1 + 2 * 3", "7")]
    [InlineData("(1 + 2) * 3", "9")]
    [InlineData("10 - 4 - 3", "3")]
    [InlineData("12 / 3 / 2", "2")]
    [InlineData("0.1 + 0.2", "0.3")]
    [InlineData("a*(b+1.5)", "7")]
    public void Expression_UsesExactDecimalArithmeticAndUsualPrecedence(string text, string expected) =>
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            FormulaExpression.Parse(text).Evaluate(new Dictionary<string, decimal> { ["a"] = 2m, ["b"] = 2m }));

    [Theory]
    [InlineData("")]
    [InlineData("a +")]
    [InlineData("(a")]
    [InlineData("a)")]
    [InlineData("a b")]
    [InlineData("-a")]
    [InlineData("a ^ 2")]
    [InlineData("sqrt(a)")]
    [InlineData("1.2.3")]
    [InlineData("1e5")]
    [InlineData("a; DROP")]
    [InlineData("１ + a")]
    public void Expression_RejectsAnythingButPlainArithmetic(string text) =>
        Assert.Throws<InvalidOperationException>(() => FormulaExpression.Parse(text));

    [Fact]
    public void Expression_ReportsNestingLengthZeroDivisionAndOverflow()
    {
        Assert.Throws<InvalidOperationException>(() => FormulaExpression.Parse(new string('(', 40) + "1" + new string(')', 40)));
        Assert.Throws<InvalidOperationException>(() => FormulaExpression.Parse(new string('1', FormulaExpression.MaxLength + 1)));
        var inputs = new Dictionary<string, decimal> { ["a"] = decimal.MaxValue, ["b"] = 0m };
        Assert.Contains("除以零", Assert.Throws<InvalidOperationException>(() => FormulaExpression.Parse("a / b").Evaluate(inputs)).Message);
        Assert.Contains("超出", Assert.Throws<InvalidOperationException>(() => FormulaExpression.Parse("a * a").Evaluate(inputs)).Message);
    }

    [Fact]
    public void Validate_AcceptsAConsistentDefinition_AndNamesEveryProblem()
    {
        Assert.Empty(PerPieceElectricity().Validate(Units, [Case(441m), Case(0m, pieces: 0m)]));
        void Rejects(string expected, ManagedFormula formula, params ManagedFormulaTestCase[] cases) =>
            Assert.Contains(formula.Validate(Units, cases), error => error.Contains(expected, StringComparison.Ordinal));

        Rejects("手算結果 440", PerPieceElectricity(), Case(440m));
        Rejects("手算案例", PerPieceElectricity());
        Rejects("手算案例", PerPieceElectricity(), Case(0m, pieces: 0m));
        Rejects("單位維度", PerPieceElectricity("pieces * perPiece * perPiece * (1 + loss)"), Case(1m));
        Rejects("兩側", PerPieceElectricity("pieces + perPiece * loss"), Case(1m));
        Rejects("未宣告的輸入 other", PerPieceElectricity("pieces * perPiece * (1 + loss) * other"), Case(1m));
        Rejects("沒有用在算式", PerPieceElectricity("pieces * perPiece"), Case(420m));
        Rejects("不符", PerPieceElectricity() with { OutputUnitCode = "kg" }, Case(441m));
        Rejects("找不到受控單位", PerPieceElectricity() with { OutputUnitCode = "MJ" }, Case(441m));
        Rejects("非運輸", PerPieceElectricity() with { Kind = ActivityDataKind.DistributionTransport }, Case(441m));
        Rejects("不可重複", PerPieceElectricity() with { Inputs = [new("pieces", "a", "piece"), new("PIECES", "b", "piece")] }, Case(1m));
        Rejects("代號", PerPieceElectricity() with { Inputs = [new("a]b", "a", "1")] }, Case(1m));
        // The unit check covers dimensions only; the hand-calculated case catches a missing scale.
        var grams = new ManagedFormula(Guid.NewGuid(), 1, "重量", ActivityDataKind.Material, "count * grams",
            [new("count", "件數", "piece"), new("grams", "單重", "g/piece")], "kg");
        Rejects("手算結果 5", grams, new ManagedFormulaTestCase(new Dictionary<string, decimal> { ["count"] = 10m, ["grams"] = 500m }, 5m));
        Assert.Empty((grams with { Expression = "count * grams / 1000" }).Validate(Units,
            [new ManagedFormulaTestCase(new Dictionary<string, decimal> { ["count"] = 10m, ["grams"] = 500m }, 5m)]));
    }

    [Fact]
    public void Derive_IsDeterministic_RequiresEveryInput_AndRevalidatesWhatWasStored()
    {
        var formula = PerPieceElectricity("pieces * perPiece * (1 + loss) / 3");
        var inputs = new Dictionary<string, decimal?> { ["pieces"] = 1m, ["perPiece"] = 1m, ["loss"] = 0m, ["ignored"] = 9m };
        var derived = formula.Derive(inputs);
        Assert.Equal((0.333333333333m, "kWh", formula.FormulaId), (derived.Value, derived.UnitCode, derived.FormulaId));
        Assert.Equal(3, derived.Inputs.Count);
        Assert.Equal(derived.FormulaTrace, formula.Derive(inputs).FormulaTrace);
        Assert.Contains("產量", Assert.Throws<InvalidOperationException>(() => formula.Derive(new Dictionary<string, decimal?>())).Message);
        Assert.Throws<InvalidOperationException>(() => formula.Derive(new Dictionary<string, decimal?>(inputs) { ["loss"] = -1m }));

        var json = JsonSerializer.Serialize(derived.Inputs);
        ActivityAmountFormula.ValidateDerived(ActivityDataKind.Energy, formula.FormulaId, json, derived.Value, formula with { IsCurrent = false });
        Assert.Throws<InvalidOperationException>(() => ActivityAmountFormula.ValidateDerived(ActivityDataKind.Energy, formula.FormulaId, json, 1m, formula));
        Assert.Throws<InvalidOperationException>(() => ActivityAmountFormula.ValidateDerived(ActivityDataKind.Energy, formula.FormulaId, json, derived.Value));
        Assert.Throws<InvalidOperationException>(() => ActivityAmountFormula.ValidateDerived(ActivityDataKind.Material, formula.FormulaId, json, derived.Value, formula));
    }
}
