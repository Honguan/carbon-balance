using System.Text.Json;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Inventories;

namespace CarbonFootprint.Unit.Tests;

public sealed class ActivityAmountFormulaCatalogueTests
{
    public static TheoryData<string> Formulas() => new(ActivityAmountFormula.Catalogue.Select(item => item.Id));

    [Fact]
    public void Catalogue_IdsAreUnique_AndEveryKindMapsToAPublishedFormula()
    {
        Assert.Equal(ActivityAmountFormula.Catalogue.Count, ActivityAmountFormula.Catalogue.Select(item => item.Id).Distinct().Count());
        Assert.All(Enum.GetValues<ActivityDataKind>(), kind => Assert.Equal(FormulaStatus.Published, ActivityAmountFormula.ForKind(kind).Status));
        Assert.All(ActivityAmountFormula.Catalogue, formula =>
            Assert.Equal(formula.Inputs.Count, formula.Inputs.Select(input => input.Name).Distinct().Count()));
    }

    [Theory]
    [MemberData(nameof(Formulas))]
    public void EveryFormula_DerivesDeterministically_RoundTripsThroughStoredInputs_AndRejectsBadInputs(string formulaId)
    {
        var formula = ActivityAmountFormula.Find(formulaId);
        var kind = Enum.GetValues<ActivityDataKind>().First(item => ActivityAmountFormula.ForKind(item).Id == formulaId);
        Dictionary<string, decimal?> Inputs(decimal value) => formula.Inputs.ToDictionary(input => input.Name, _ => (decimal?)value);

        var derived = ActivityAmountFormula.Derive(kind, Inputs(2.5m), "kg");
        Assert.Equal(derived, ActivityAmountFormula.Derive(kind, Inputs(2.5m), "kg") with { Inputs = derived.Inputs });
        Assert.Equal(formula.OutputUnitCode ?? "kg", derived.UnitCode);
        Assert.Equal(formula.Inputs.Select(input => input.Name), derived.Inputs.Keys);
        Assert.False(string.IsNullOrWhiteSpace(derived.FormulaTrace));
        ActivityAmountFormula.ValidateDerived(kind, formulaId, JsonSerializer.Serialize(derived.Inputs), derived.Value);

        // Zero is a valid boundary; negative, missing and tampered values are not.
        Assert.Equal(0m, ActivityAmountFormula.Derive(kind, Inputs(0m), "kg").Value);
        Assert.Throws<InvalidOperationException>(() => ActivityAmountFormula.Derive(kind, Inputs(-1m), "kg"));
        Assert.Throws<InvalidOperationException>(() => ActivityAmountFormula.Derive(kind, new Dictionary<string, decimal?>(), "kg"));
        if (formulaId != ActivityAmountFormula.DirectFormulaId)
        {
            Assert.Throws<InvalidOperationException>(() =>
                ActivityAmountFormula.ValidateDerived(kind, formulaId, JsonSerializer.Serialize(derived.Inputs), derived.Value + 1m));
            Assert.Throws<InvalidOperationException>(() => ActivityAmountFormula.ValidateDerived(kind, formulaId, "{}", derived.Value));
        }
    }

    [Fact]
    public void KnownValues_MatchTheDocumentedArithmetic()
    {
        Assert.Equal(1.5m, ActivityAmountFormula.Derive(ActivityDataKind.DistributionTransport, null, "kg", 300m, 5m, null, null, null).Value);
        Assert.Equal(24m, ActivityAmountFormula.Derive(ActivityDataKind.UseEnergy, null, "kWh", null, null, 2m, 3m, 4m).Value);
        Assert.Throws<InvalidOperationException>(() => ActivityAmountFormula.Find("no-such-formula"));
        Assert.Throws<InvalidOperationException>(() =>
            ActivityAmountFormula.ValidateDerived(ActivityDataKind.Material, ActivityAmountFormula.TransportFormulaId, "{\"distanceKm\":1,\"weightKg\":1}", 0.001m));
    }
}
