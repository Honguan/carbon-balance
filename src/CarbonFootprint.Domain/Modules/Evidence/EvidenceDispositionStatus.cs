namespace CarbonFootprint.Domain.Modules.Evidence;

/// <summary>Status codes of an evidence disposition; only Requested may change.</summary>
public static class EvidenceDispositionStatus
{
    public const string Requested = "Requested";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
}
