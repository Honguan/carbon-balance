using System.Text.RegularExpressions;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Units;

namespace CarbonFootprint.Domain.Modules.Calculations;

/// <summary>Status codes of a managed formula: Draft → Published or Rejected, Published → Withdrawn.</summary>
public static class ManagedFormulaStatus
{
    public const string Draft = "Draft";
    public const string Published = "Published";
    public const string Rejected = "Rejected";
    public const string Withdrawn = "Withdrawn";
}

/// <param name="Name">Name used in the expression and as the key of the stored inputs.</param>
/// <param name="UnitCode">A catalogue code, two codes joined by "/", or "1" for a ratio.</param>
public sealed record ManagedFormulaInput(string Name, string Label, string UnitCode);

/// <param name="Expected">Independently calculated result; the formula must equal it at the precision given here.</param>
public sealed record ManagedFormulaTestCase(IReadOnlyDictionary<string, decimal> Inputs, decimal Expected);

/// <summary>
/// One immutable version of an organization's activity-amount formula. It replaces how a non-transport activity's amount is
/// derived; factor and allocation are applied afterwards exactly as for built-in formulas.
/// </summary>
/// <param name="IsCurrent">False once withdrawn; not part of the canonical manifest.</param>
public sealed partial record ManagedFormula(
    Guid Id, int VersionNumber, string Name, ActivityDataKind Kind, string Expression,
    IReadOnlyList<ManagedFormulaInput> Inputs, string OutputUnitCode, bool IsCurrent = true)
{
    public const string IdPrefix = "managed-";
    public const string DimensionlessUnit = "1";
    public const int MaxInputs = 6;
    public const int ResultDecimals = 12;
    private const decimal MaxResult = 1_000_000_000_000_000m;

    public string FormulaId => $"{IdPrefix}{Id:N}";

    public static bool IsManaged(string formulaId) => formulaId.StartsWith(IdPrefix, StringComparison.Ordinal);

    /// <summary>Checks the definition, its unit dimensions and every test case; an empty list means it may be saved.</summary>
    public IReadOnlyList<string> Validate(UnitCatalogue units, IReadOnlyList<ManagedFormulaTestCase> testCases)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 200) errors.Add("公式名稱為必填，最多 200 個字元。");
        if (!Enum.IsDefined(Kind) || ActivityAmountFormula.IsTransport(Kind)) errors.Add("請選擇非運輸的活動類型；運輸算法另行決定。");
        if (Inputs.Count is 0 or > MaxInputs) errors.Add($"輸入必須為 1 至 {MaxInputs} 項。");
        if (Inputs.Any(item => !InputName().IsMatch(item.Name))) errors.Add("輸入代號須以小寫英文字母開頭，只含英數字，最多 30 個字元。");
        if (Inputs.Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Inputs.Count) errors.Add("輸入代號不可重複。");
        if (Inputs.Any(item => string.IsNullOrWhiteSpace(item.Label) || item.Label.Length > 100)) errors.Add("每項輸入都要有名稱，最多 100 個字元。");
        if (testCases.Count == 0 || testCases.All(item => item.Expected == 0m)) errors.Add("至少需要一組結果不為零的手算案例。");
        if (errors.Count > 0) return errors;

        try
        {
            var expression = FormulaExpression.Parse(Expression);
            var used = expression.InputNames();
            var declared = Inputs.Select(item => item.Name).ToArray();
            errors.AddRange(used.Except(declared, StringComparer.Ordinal).Select(name => $"算式使用了未宣告的輸入 {name}。"));
            errors.AddRange(declared.Except(used, StringComparer.Ordinal).Select(name => $"輸入 {name} 沒有用在算式中。"));
            if (errors.Count > 0) return errors;
            var result = expression.Dimension(Inputs.ToDictionary(item => item.Name, item => DimensionOf(units, item.UnitCode)));
            var output = FormulaDimension.Of(units.Get(OutputUnitCode).Dimension);
            if (!result.Equals(output)) errors.Add($"算式結果的單位維度是 {result}，與輸出單位 {OutputUnitCode}（{output}）不符。");
            for (var index = 0; index < testCases.Count; index++)
            {
                var actual = Compute(testCases[index].Inputs);
                if (decimal.Round(actual, testCases[index].Expected.Scale, MidpointRounding.AwayFromZero) != testCases[index].Expected)
                    errors.Add($"案例 {index + 1}：算式得到 {actual:0.############}，與手算結果 {testCases[index].Expected} 不符。");
            }
        }
        catch (InvalidOperationException exception)
        {
            errors.Add(exception.Message);
        }
        return errors;
    }

    /// <summary>Result rounded half away from zero to the stored precision; every declared input is required and non-negative.</summary>
    public decimal Compute(IReadOnlyDictionary<string, decimal> inputs)
    {
        foreach (var input in Inputs)
            if (!inputs.TryGetValue(input.Name, out var value) || value < 0m)
                throw new InvalidOperationException($"「{input.Label}」必須填寫非負數值。");
        var result = decimal.Round(FormulaExpression.Parse(Expression).Evaluate(inputs), ResultDecimals, MidpointRounding.AwayFromZero);
        return result is >= 0m and <= MaxResult ? result : throw new InvalidOperationException("公式結果為負值或過大，請檢查輸入值。");
    }

    public DerivedActivityAmount Derive(IReadOnlyDictionary<string, decimal?> submitted)
    {
        var values = Inputs.Where(input => submitted.GetValueOrDefault(input.Name) is not null)
            .ToDictionary(input => input.Name, input => submitted[input.Name]!.Value);
        var result = Compute(values);
        var trace = string.Join("、", Inputs.Select(input => $"{input.Name}={values[input.Name]}"));
        return new DerivedActivityAmount(result, OutputUnitCode, FormulaId, values, $"{Name} 第 {VersionNumber} 版（{trace}）= {result:0.############} {OutputUnitCode}");
    }

    private static FormulaDimension DimensionOf(UnitCatalogue units, string unitCode)
    {
        if (unitCode == DimensionlessUnit) return FormulaDimension.None;
        var parts = unitCode.Split('/');
        if (parts.Length > 2) throw new InvalidOperationException($"單位 {unitCode} 最多只能有一個「/」。");
        var numerator = FormulaDimension.Of(units.Get(parts[0]).Dimension);
        return parts.Length == 1 ? numerator : numerator.Combine(FormulaDimension.Of(units.Get(parts[1]).Dimension), -1);
    }

    [GeneratedRegex(@"\A[a-z][A-Za-z0-9]{0,29}\z", RegexOptions.CultureInvariant)]
    private static partial Regex InputName();
}
