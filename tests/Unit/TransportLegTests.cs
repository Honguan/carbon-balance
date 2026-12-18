using CarbonFootprint.Domain.Modules.Transport;

namespace CarbonFootprint.Unit.Tests;

public sealed class TransportLegTests
{
    private static readonly TransportLeg Valid = new("出貨", 1, "台中廠", "基隆港", TransportMode.Road, "35t 曳引車", "柴油", "運單 A-1",
        0.8m, 0.5m, false, null, null);

    [Fact]
    public void ValidLeg_HasNoErrors_AndNormalizesBlankText() =>
        Assert.Empty((Valid with { Transshipment = " " }).Normalize().Validate());

    [Theory]
    [InlineData(TransportMode.Road)]
    [InlineData(TransportMode.Rail)]
    [InlineData(TransportMode.Sea)]
    [InlineData(TransportMode.Air)]
    [InlineData(TransportMode.InlandWaterway)]
    public void VehicleModes_RequireAVehicleClass(TransportMode mode) =>
        Assert.Contains("公路、鐵路、海運、內河與空運路段必須填寫車輛／船舶／機型等級。", (Valid with { Mode = mode, VehicleClass = null }).Validate());

    [Fact]
    public void PipelineAndCustom_FollowTheirOwnRules()
    {
        Assert.Empty((Valid with { Mode = TransportMode.Pipeline, VehicleClass = null }).Validate());
        Assert.Contains("自訂運輸方式必須說明。", (Valid with { Mode = TransportMode.Custom }).Validate());
        Assert.Empty((Valid with { Mode = TransportMode.Custom, CustomModeDescription = "輸送帶" }).Validate());
    }

    [Fact]
    public void InvalidRoutes_AreRejected()
    {
        var errors = (Valid with { Sequence = 0, Origin = "", LoadFactor = 0m, EmptyReturnRatio = 1.5m, DistanceSource = " ", Mode = (TransportMode)42 }).Validate();
        Assert.Equal(6, errors.Count);
        Assert.Empty((Valid with { LoadFactor = 1m, EmptyReturnRatio = 0m, Refrigerated = true }).Validate());
    }
}
