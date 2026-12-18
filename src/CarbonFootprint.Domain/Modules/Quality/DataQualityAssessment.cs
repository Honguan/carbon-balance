namespace CarbonFootprint.Domain.Modules.Quality;

public enum DataCategory
{
    Measured = 1,
    Calculated = 2,
    SupplierSpecific = 3,
    Estimated = 4,
    Proxy = 5
}

/// <summary>
/// Structured data quality of one activity under scoring rules <see cref="RulesVersion"/>: five pedigree-style
/// dimensions scored 1 (best) to 5 (worst), the data category, and optional relative uncertainties (e.g. 0.1 = ±10 %)
/// of the activity amount and the factor. Values are stored with the activity and copied into the manifest, so a run
/// keeps the rules version it was scored with.
/// </summary>
public sealed record DataQualityAssessment(
    int Reliability,
    int Completeness,
    int Temporal,
    int Geographical,
    int Technological,
    DataCategory Category,
    decimal? ActivityUncertainty,
    decimal? FactorUncertainty,
    string RulesVersion = DataQualityAssessment.CurrentRulesVersion)
{
    /// <summary>Engineering default pending domain review: unweighted mean of the five scores.</summary>
    public const string CurrentRulesVersion = "dqi-pedigree-mean-v1";

    public bool IsEmpty => Reliability == 0 && Completeness == 0 && Temporal == 0 && Geographical == 0 && Technological == 0;

    public bool IsPrimary => Category is DataCategory.Measured or DataCategory.Calculated or DataCategory.SupplierSpecific;

    /// <summary>Mean of the five scores, rounded half-to-even to one decimal; 1.0 is the best.</summary>
    public decimal OverallScore => Math.Round((Reliability + Completeness + Temporal + Geographical + Technological) / 5m, 1, MidpointRounding.ToEven);

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (new[] { Reliability, Completeness, Temporal, Geographical, Technological }.Any(score => score is < 1 or > 5))
            errors.Add("資料品質五個面向都必須評分 1（最佳）至 5（最差）。");
        if (!Enum.IsDefined(Category)) errors.Add("資料類別不在受控清單中。");
        if (ActivityUncertainty is < 0m or > 1m || FactorUncertainty is < 0m or > 1m)
            errors.Add("相對不確定度必須介於 0 與 1（例如 0.1 代表 ±10%）。");
        if (RulesVersion != CurrentRulesVersion) errors.Add("資料品質評分規則版本不是目前版本。");
        return errors;
    }
}

public sealed record UncertaintyLine(Guid ActivityId, string Name, decimal Emissions, decimal Low, decimal High, DataQualityAssessment? Quality);

public sealed record UncertaintyReport(
    decimal Total,
    decimal Low,
    decimal High,
    IReadOnlyList<UncertaintyLine> ByContribution,
    IReadOnlyDictionary<string, decimal> ShareByCategory);

/// <summary>
/// Deterministic interval propagation: each line's emissions range from (amount × (1 − u_a)) × (factor × (1 − u_f)) × allocation
/// to the same with (1 + u), clamped at zero, and the product range is the sum of line bounds. This is a conservative
/// worst-case range, not a statistical confidence interval; Monte Carlo is not offered.
/// </summary>
public static class UncertaintyAnalysis
{
    public static UncertaintyReport Analyze(IReadOnlyList<(Guid ActivityId, string Name, decimal Amount, decimal Factor, decimal Allocation, DataQualityAssessment? Quality)> lines)
    {
        var results = lines.Select(line =>
        {
            var ua = line.Quality?.ActivityUncertainty ?? 0m;
            var uf = line.Quality?.FactorUncertainty ?? 0m;
            var emissions = line.Amount * line.Factor * line.Allocation;
            var low = Math.Max(0m, line.Amount * (1m - ua) * line.Factor * (1m - uf) * line.Allocation);
            var high = line.Amount * (1m + ua) * line.Factor * (1m + uf) * line.Allocation;
            return new UncertaintyLine(line.ActivityId, line.Name, emissions, Math.Min(low, emissions), Math.Max(high, emissions), line.Quality);
        }).ToArray();
        var total = results.Sum(item => item.Emissions);
        var shares = results.GroupBy(item => item.Quality is null ? "Unassessed" : item.Quality.Category.ToString())
            .ToDictionary(group => group.Key, group => total == 0m ? 0m : Math.Round(group.Sum(item => item.Emissions) / total, 6, MidpointRounding.ToEven));
        return new UncertaintyReport(total, results.Sum(item => item.Low), results.Sum(item => item.High),
            results.OrderByDescending(item => item.High - item.Low).ThenBy(item => item.ActivityId).ToArray(), shares);
    }
}
