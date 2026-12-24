using CarbonFootprint.Domain.Modules.Inventories;
using System.Text.Json;

namespace CarbonFootprint.Domain.Modules.Calculations;

public sealed record ActivityEmissionFormulaDefinition(string Id);

public static class ActivityEmissionFormula
{
    public const string PcrFormulaRuleSetV1 = "pcr-formulas-v1";

    public static ActivityEmissionFormulaDefinition Resolve(string ruleSetVersion, ActivityDataKind kind)
    {
        if (!string.Equals(ruleSetVersion, PcrFormulaRuleSetV1, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Unsupported PCR formula rule set: {ruleSetVersion}.");
        }

        return Resolve(kind);
    }

    public static ActivityEmissionFormulaDefinition Resolve(ActivityDataKind kind) => kind switch
    {
        ActivityDataKind.Material => new("material-input-times-factor-times-allocation-v1"),
        ActivityDataKind.MaterialTransport => new("material-transport-work-times-factor-times-allocation-v1"),
        ActivityDataKind.Energy => new("manufacturing-consumption-times-factor-times-allocation-v1"),
        ActivityDataKind.ManufacturingWaste => new("manufacturing-waste-times-factor-times-allocation-v1"),
        ActivityDataKind.OutsourcedTreatmentTransport => new("outsourced-transport-work-times-factor-times-allocation-v1"),
        ActivityDataKind.DistributionTransport => new("distribution-transport-work-times-factor-times-allocation-v1"),
        ActivityDataKind.UseEnergy => new("use-energy-consumption-times-factor-times-allocation-v1"),
        ActivityDataKind.UseConsumable => new("use-consumable-times-factor-times-allocation-v1"),
        ActivityDataKind.EndOfLifeTreatment => new("end-of-life-treatment-times-factor-times-allocation-v1"),
        ActivityDataKind.EndOfLifeTransport => new("end-of-life-transport-work-times-factor-times-allocation-v1"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "不支援的活動資料類型。")
    };

    public static decimal Calculate(decimal canonicalActivityValue, decimal factorValue, decimal allocationFactor) =>
        canonicalActivityValue * factorValue * allocationFactor;
}

public sealed record DerivedActivityAmount(
    decimal Value,
    string UnitCode,
    string FormulaId,
    IReadOnlyDictionary<string, decimal> Inputs,
    string FormulaTrace);

public enum FormulaStatus
{
    Published = 1,
    /// <summary>Kept so stored activities and historical runs stay reproducible; not selectable for new records.</summary>
    Withdrawn = 2
}

/// <param name="Name">Key in the stored formula inputs JSON; never renamed within a formula version.</param>
/// <param name="UnitCode">Fixed unit of the input, or null when it takes the activity's own raw unit.</param>
public sealed record FormulaInputDefinition(string Name, string Label, string? UnitCode);

/// <summary>
/// One immutable activity-amount formula version. A change in inputs, arithmetic or output unit is a new <see cref="Id"/>;
/// the old version stays in the catalogue (withdrawn if it must no longer be used) so stored data remains verifiable.
/// </summary>
/// <param name="OutputUnitCode">Fixed output unit, or null when the result keeps the activity's raw unit.</param>
public sealed record ActivityAmountFormulaDefinition(
    string Id,
    FormulaStatus Status,
    string Description,
    IReadOnlyList<FormulaInputDefinition> Inputs,
    string? OutputUnitCode,
    Func<IReadOnlyDictionary<string, decimal>, decimal> Compute,
    Func<IReadOnlyDictionary<string, decimal>, string, decimal, string> Trace,
    string InvalidInputMessage);

/// <summary>
/// Activity-amount formulas and which one each activity kind uses for new records. Adding a formula means adding a
/// definition here (and its tests); derivation and validation look formulas up instead of switching on them.
/// </summary>
public static class ActivityAmountFormula
{
    public const string DirectFormulaId = "direct-activity-amount-v1";
    public const string TransportFormulaId = "transport-distance-times-weight-divided-by-1000-v1";
    public const string UseScenarioFormulaId = "use-lifetime-times-frequency-times-consumption-v1";

    public static readonly IReadOnlyList<ActivityAmountFormulaDefinition> Catalogue =
    [
        new(DirectFormulaId, FormulaStatus.Published, "直接輸入活動量",
            [new("value", "活動量", null)], null,
            inputs => inputs["value"],
            (inputs, unit, result) => $"{inputs["value"]} {unit}",
            "活動量必須為非負值。"),
        new(TransportFormulaId, FormulaStatus.Published, "運輸距離 × 運輸重量 ÷ 1000",
            [new("distanceKm", "運輸距離", "km"), new("weightKg", "運輸重量", "kg")], "tonne-km",
            inputs => inputs["distanceKm"] * inputs["weightKg"] / 1000m,
            (inputs, unit, result) => $"{inputs["distanceKm"]} km × {inputs["weightKg"]} kg ÷ 1000 = {result} tonne-km",
            "運輸活動必須提供非負的運輸距離（km）與運輸重量（kg）。"),
        new(UseScenarioFormulaId, FormulaStatus.Published, "使用壽命 × 使用頻率 × 每次消耗量",
            [new("lifetime", "使用壽命", null), new("frequency", "使用頻率", null), new("consumptionPerUse", "每次消耗量", null)], null,
            inputs => inputs["lifetime"] * inputs["frequency"] * inputs["consumptionPerUse"],
            (inputs, unit, result) => $"{inputs["lifetime"]} × {inputs["frequency"]} × {inputs["consumptionPerUse"]} = {result} {unit}",
            "使用階段必須提供非負的使用壽命、使用頻率與每次消耗量。")
    ];

    /// <summary>Formula used for new records of each kind; changing it never alters already stored activities.</summary>
    private static readonly IReadOnlyDictionary<ActivityDataKind, string> CurrentByKind = new Dictionary<ActivityDataKind, string>
    {
        [ActivityDataKind.Material] = DirectFormulaId,
        [ActivityDataKind.MaterialTransport] = TransportFormulaId,
        [ActivityDataKind.Energy] = DirectFormulaId,
        [ActivityDataKind.ManufacturingWaste] = DirectFormulaId,
        [ActivityDataKind.OutsourcedTreatmentTransport] = TransportFormulaId,
        [ActivityDataKind.DistributionTransport] = TransportFormulaId,
        [ActivityDataKind.UseEnergy] = UseScenarioFormulaId,
        [ActivityDataKind.UseConsumable] = UseScenarioFormulaId,
        [ActivityDataKind.EndOfLifeTreatment] = DirectFormulaId,
        [ActivityDataKind.EndOfLifeTransport] = TransportFormulaId
    };

    public static ActivityAmountFormulaDefinition Find(string formulaId) =>
        Catalogue.SingleOrDefault(item => item.Id == formulaId) ?? throw new InvalidOperationException($"未知的活動量公式版本：{formulaId}。");

    public static ActivityAmountFormulaDefinition ForKind(ActivityDataKind kind) =>
        CurrentByKind.TryGetValue(kind, out var id) ? Find(id) : throw new ArgumentOutOfRangeException(nameof(kind), kind, "不支援的活動資料類型。");

    public static bool IsTransport(ActivityDataKind kind) => ForKind(kind).Id == TransportFormulaId;

    public static bool IsUseScenario(ActivityDataKind kind) => ForKind(kind).Id == UseScenarioFormulaId;

    /// <summary>Derives a new record's amount with the kind's current formula; every declared input is required and non-negative.</summary>
    public static DerivedActivityAmount Derive(ActivityDataKind kind, IReadOnlyDictionary<string, decimal?> inputs, string rawUnitCode)
    {
        var formula = ForKind(kind);
        if (formula.Status != FormulaStatus.Published) throw new InvalidOperationException($"活動量公式 {formula.Id} 已撤回，不可用於新資料。");
        var values = new Dictionary<string, decimal>();
        foreach (var input in formula.Inputs)
        {
            if (!inputs.TryGetValue(input.Name, out var value) || value is null or < 0m)
                throw new InvalidOperationException(formula.InvalidInputMessage);
            values[input.Name] = value.Value;
        }
        var result = formula.Compute(values);
        var unit = formula.OutputUnitCode ?? rawUnitCode;
        return new DerivedActivityAmount(result, unit, formula.Id, values, formula.Trace(values, unit, result));
    }

    public static DerivedActivityAmount Derive(
        ActivityDataKind kind,
        decimal? directValue,
        string directUnitCode,
        decimal? transportDistanceKm,
        decimal? transportWeightKg,
        decimal? useLifetime,
        decimal? useFrequency,
        decimal? useConsumptionPerUse) =>
        Derive(kind, new Dictionary<string, decimal?>
        {
            ["value"] = directValue,
            ["distanceKm"] = transportDistanceKm,
            ["weightKg"] = transportWeightKg,
            ["lifetime"] = useLifetime,
            ["frequency"] = useFrequency,
            ["consumptionPerUse"] = useConsumptionPerUse
        }, directUnitCode);

    /// <summary>
    /// Recomputes a stored derivation. Withdrawn formulas still validate so historical data stays reproducible. Direct
    /// amounts predate structured inputs and are accepted as stored.
    /// </summary>
    public static void ValidateDerived(
        ActivityDataKind kind,
        string formulaId,
        string formulaInputsJson,
        decimal derivedValue,
        ManagedFormula? managedFormula = null)
    {
        if (string.Equals(formulaId, DirectFormulaId, StringComparison.Ordinal))
        {
            return;
        }

        if (ManagedFormula.IsManaged(formulaId))
        {
            if (managedFormula is null || managedFormula.FormulaId != formulaId || managedFormula.Kind != kind)
                throw new InvalidOperationException($"活動類型 {kind} 找不到組織公式 {formulaId}。");
            Verify(managedFormula.Inputs.Select(input => input.Name), managedFormula.Compute, formulaInputsJson, derivedValue);
            return;
        }

        var formula = Find(formulaId);
        if (!string.Equals(formula.Id, ForKind(kind).Id, StringComparison.Ordinal) && formula.Status == FormulaStatus.Published)
        {
            throw new InvalidOperationException($"活動類型 {kind} 不可使用活動量公式 {formulaId}。");
        }

        Verify(formula.Inputs.Select(input => input.Name), formula.Compute, formulaInputsJson, derivedValue);
    }

    /// <summary>Compares at the precision in which activity amounts are stored.</summary>
    private static void Verify(
        IEnumerable<string> names, Func<IReadOnlyDictionary<string, decimal>, decimal> compute, string formulaInputsJson, decimal derivedValue)
    {
        static decimal Stored(decimal value) => decimal.Round(value, ManagedFormula.ResultDecimals, MidpointRounding.AwayFromZero);
        try
        {
            using var inputs = JsonDocument.Parse(formulaInputsJson);
            var values = names.ToDictionary(name => name, name => ReadDecimal(inputs.RootElement, name));
            if (Stored(compute(values)) != Stored(derivedValue))
            {
                throw new InvalidOperationException("活動量公式輸入與保存的推導結果不一致。");
            }
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException("活動量公式輸入不是有效的結構化資料。", exception);
        }
    }

    private static decimal ReadDecimal(JsonElement inputs, string name)
    {
        if (!inputs.TryGetProperty(name, out var value) || !value.TryGetDecimal(out var result) || result < 0m)
        {
            throw new InvalidOperationException($"活動量公式缺少有效的 {name} 輸入。");
        }

        return result;
    }
}
