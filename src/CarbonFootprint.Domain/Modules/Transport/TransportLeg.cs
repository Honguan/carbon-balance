namespace CarbonFootprint.Domain.Modules.Transport;

public enum TransportMode
{
    Road = 1,
    Rail = 2,
    Sea = 3,
    Air = 4,
    InlandWaterway = 5,
    Pipeline = 6,
    Custom = 7
}

/// <summary>
/// One ordered leg of a transport chain, attached to a transport activity. The leg's emissions are that activity's
/// tonne-km × factor × allocation. Load factor, empty return and refrigeration are recorded assumptions: they must already
/// be reflected in the chosen factor, and are not applied again here (method rules pending domain review, ISO 14083).
/// </summary>
public sealed record TransportLeg(
    string ChainName,
    int Sequence,
    string Origin,
    string Destination,
    TransportMode Mode,
    string? VehicleClass,
    string? FuelType,
    string DistanceSource,
    decimal? LoadFactor,
    decimal? EmptyReturnRatio,
    bool Refrigerated,
    string? Transshipment,
    string? CustomModeDescription)
{
    public const int MaxSequence = 1000;

    /// <summary>True when no leg was described (every text field blank); such input means "no transport chain".</summary>
    public bool IsEmpty => new[] { ChainName, Origin, Destination, VehicleClass, FuelType, DistanceSource, Transshipment, CustomModeDescription }
        .All(string.IsNullOrWhiteSpace);

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(ChainName)) errors.Add("運輸鏈名稱為必填。");
        if (Sequence is < 1 or > MaxSequence) errors.Add($"路段順序必須介於 1 與 {MaxSequence}。");
        if (string.IsNullOrWhiteSpace(Origin) || string.IsNullOrWhiteSpace(Destination)) errors.Add("起點與終點為必填。");
        if (!Enum.IsDefined(Mode)) errors.Add("運輸方式不在受控清單中。");
        if (string.IsNullOrWhiteSpace(DistanceSource)) errors.Add("必須說明距離來源（例如地圖路徑、運單或合約）。");
        if (Mode is TransportMode.Road or TransportMode.Air or TransportMode.Sea or TransportMode.InlandWaterway or TransportMode.Rail
            && string.IsNullOrWhiteSpace(VehicleClass))
            errors.Add("公路、鐵路、海運、內河與空運路段必須填寫車輛／船舶／機型等級。");
        if (Mode == TransportMode.Custom && string.IsNullOrWhiteSpace(CustomModeDescription)) errors.Add("自訂運輸方式必須說明。");
        if (LoadFactor is <= 0m or > 1m) errors.Add("裝載率必須大於 0 且不超過 1。");
        if (EmptyReturnRatio is < 0m or > 1m) errors.Add("空車回程比例必須介於 0 與 1。");
        return errors;
    }

    /// <summary>Trimmed copy with blank optional text as null, so stored legs compare by value.</summary>
    public TransportLeg Normalize() => this with
    {
        ChainName = ChainName.Trim(),
        Origin = Origin.Trim(),
        Destination = Destination.Trim(),
        VehicleClass = Clean(VehicleClass),
        FuelType = Clean(FuelType),
        DistanceSource = DistanceSource.Trim(),
        Transshipment = Clean(Transshipment),
        CustomModeDescription = Clean(CustomModeDescription)
    };

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
