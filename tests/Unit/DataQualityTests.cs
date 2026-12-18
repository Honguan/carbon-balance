using CarbonFootprint.Domain.Modules.Quality;

namespace CarbonFootprint.Unit.Tests;

public sealed class DataQualityTests
{
    private static DataQualityAssessment Q(decimal? ua, decimal? uf, DataCategory category = DataCategory.Measured) =>
        new(1, 2, 3, 2, 1, category, ua, uf);

    [Fact]
    public void Score_IsTheRoundedMean_AndInvalidInputsAreRejected()
    {
        Assert.Equal(1.8m, Q(null, null).OverallScore);
        Assert.Empty(Q(0.1m, 0.2m).Validate());
        Assert.Equal(3, (Q(1.5m, null) with { Reliability = 6, Category = (DataCategory)9 }).Validate().Count);
        Assert.Single((Q(null, null) with { RulesVersion = "old" }).Validate());
        Assert.True(new DataQualityAssessment(0, 0, 0, 0, 0, DataCategory.Measured, null, null).IsEmpty);
        Assert.False(Q(null, null, DataCategory.Proxy).IsPrimary);
    }

    [Fact]
    public void HandComputedRange_RanksByUncertaintyWidth_AndSharesByCategory()
    {
        var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        // a: 100 × 2 × 1 = 200, ±10 % amount and ±5 % factor → 171 … 231
        // b: 50 × 1 × 0.5 = 25, ±50 % amount → 12.5 … 37.5
        // c: 10 × 1 × 1 = 10, unassessed → 10 … 10
        var report = UncertaintyAnalysis.Analyze([
            (a, "a", 100m, 2m, 1m, Q(0.1m, 0.05m)),
            (b, "b", 50m, 1m, 0.5m, Q(0.5m, null, DataCategory.Proxy)),
            (c, "c", 10m, 1m, 1m, null)]);

        Assert.Equal((235m, 193.5m, 278.5m), (report.Total, report.Low, report.High));
        Assert.Equal([a, b, c], report.ByContribution.Select(item => item.ActivityId));
        Assert.Equal(0.851064m, report.ShareByCategory["Measured"]);
        Assert.Equal(0.106383m, report.ShareByCategory["Proxy"]);
        Assert.Equal(0.042553m, report.ShareByCategory["Unassessed"]);
    }

    [Fact]
    public void FullUncertainty_ClampsAtZero_AndZeroTotalHasZeroShares()
    {
        var report = UncertaintyAnalysis.Analyze([(Guid.NewGuid(), "x", 0m, 1m, 1m, Q(1m, 1m))]);
        Assert.Equal((0m, 0m, 0m), (report.Total, report.Low, report.High));
        Assert.Equal(0m, report.ShareByCategory["Measured"]);
    }
}
