using CarbonFootprint.Web.Services;

namespace CarbonFootprint.Security.Tests;

public sealed class LongListsTests
{
    [Fact]
    public void FirstOfEach_KeepsEveryKindAndCountsWhatIsLeftOut()
    {
        var shown = Enumerable.Repeat("many", 25).Concat(["one"]).Concat(Enumerable.Repeat("exact", 20)).FirstOfEach(item => item).ToArray();

        Assert.Equal(20 + 1 + 20, shown.Length);
        Assert.Equal(("many", 5), Assert.Single(shown, item => item.Hidden > 0));
    }
}
