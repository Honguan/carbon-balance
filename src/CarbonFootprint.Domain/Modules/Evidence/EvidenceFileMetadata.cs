namespace CarbonFootprint.Domain.Modules.Evidence;

public enum MalwareScanStatus
{
    Pending,
    Clean,
    Rejected,
    Failed
}

public sealed record EvidenceFileMetadata(
    Guid Id,
    Guid OrganizationId,
    string ObjectKey,
    string OriginalFileName,
    string ContentType,
    long SizeBytes,
    string Sha256,
    MalwareScanStatus ScanStatus);


/// <summary>Controlled evidence category codes; display names live with the UI.</summary>
public static class EvidenceCategories
{
    public const string Other = "Other";
    public const string FactorSource = "FactorSource";
    public const string VerificationStatement = "VerificationStatement";

    public static readonly IReadOnlyList<string> All =
    [
        "Invoice", "UtilityBill", "MeterRecord", "SupplierDeclaration", "TransportDocument",
        "LaboratoryReport", "CalculationWorkbook", "Correspondence", FactorSource, VerificationStatement, Other
    ];

    public static bool IsKnown(string? code) => code is not null && All.Contains(code, StringComparer.Ordinal);
}

/// <summary>Record types an evidence document version can be linked to.</summary>
public static class EvidenceTargetTypes
{
    public const string Activity = "Activity";
    public const string Factor = "Factor";
    public const string ReviewFinding = "ReviewFinding";
    public const string Verification = "Verification";
    public const string VerificationSample = "VerificationSample";
    public const string PcrVersion = "PcrVersion";
    public const string AllocationPool = "AllocationPool";
    public const string CalculationRun = "CalculationRun";
}

/// <summary>
/// One stable hash for the set of documents linked to a record. A single document keeps its own SHA-256,
/// so manifests written before multi-document evidence still match.
/// </summary>
public static class EvidenceSetDigest
{
    public static string? Compute(IEnumerable<string> sha256s)
    {
        var hashes = sha256s.Select(item => item.Trim().ToLowerInvariant()).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).ToArray();
        return hashes.Length switch
        {
            0 => null,
            1 => hashes[0],
            _ => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(string.Join('\n', hashes))))
        };
    }
}
