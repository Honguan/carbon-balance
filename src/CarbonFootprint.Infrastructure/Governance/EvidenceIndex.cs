using CarbonFootprint.Domain.Modules.Evidence;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Infrastructure.Governance;

/// <summary>One document version linked to a record. <see cref="MatchesReference"/> is null when no reference hash was given.</summary>
public sealed record EvidenceIndexRow(
    Guid TargetId, Guid LinkId, Guid DocumentId, Guid DocumentVersionId, string Title, string Category, int VersionNumber,
    string OriginalFileName, string ContentType, long SizeBytes, string Sha256, string ScanStatus, string ScanEngine,
    string ScanEngineVersion, string StorageStatus, DateOnly? CoverageStart, DateOnly? CoverageEnd, DateTimeOffset UploadedAt,
    DateTimeOffset? RetentionLockedAt, string ObjectKey, DateTimeOffset LinkedAt, DateTimeOffset? LinkRemovedAt,
    bool? MatchesReference);

/// <summary>Read-only evidence index shared by the workspace, readiness check and exports.</summary>
public static class EvidenceIndex
{
    /// <summary>Links of the given records that are active now, or were active at <paramref name="asOf"/> when given.</summary>
    public static async Task<IReadOnlyList<EvidenceIndexRow>> ReadAsync(
        CarbonFootprintDbContext db, string targetType, IReadOnlyCollection<Guid> targetIds, CancellationToken cancellationToken,
        DateTimeOffset? asOf = null, IReadOnlyDictionary<Guid, string>? referenceHashes = null)
    {
        var links = db.EvidenceLinks.AsNoTracking().Where(item => item.TargetType == targetType && targetIds.Contains(item.TargetId));
        if (asOf is null) links = links.Where(item => item.RemovedAt == null);
        var rows = await (from link in links
                          join version in db.EvidenceDocumentVersions.AsNoTracking() on link.DocumentVersionId equals version.Id
                          join document in db.EvidenceDocuments.AsNoTracking() on version.DocumentId equals document.Id
                          orderby link.TargetId, document.Title, version.VersionNumber, link.Id
                          select new EvidenceIndexRow(link.TargetId, link.Id, document.Id, version.Id, document.Title, document.Category,
                              version.VersionNumber, version.OriginalFileName, version.ContentType, version.SizeBytes, version.Sha256,
                              version.ScanStatus, version.ScanEngine, version.ScanEngineVersion,
                              db.EvidenceDispositions.Any(item => item.DocumentVersionId == version.Id && item.Status == EvidenceDispositionStatus.Approved)
                                  ? "Disposed" : version.StorageStatus,
                              document.CoverageStart, document.CoverageEnd, version.UploadedAt, version.RetentionLockedAt, version.ObjectKey,
                              link.CreatedAt, link.RemovedAt, null))
            .ToArrayAsync(cancellationToken);
        if (asOf is not { } moment)
        {
            return referenceHashes is null ? rows : rows.GroupBy(row => row.TargetId).SelectMany(group => Mark(group, referenceHashes)).ToArray();
        }

        return rows.GroupBy(row => row.TargetId).SelectMany(group =>
        {
            var atMoment = group.Where(row => row.LinkedAt <= moment && (row.LinkRemovedAt == null || row.LinkRemovedAt > moment)).ToArray();
            if (referenceHashes is null) return atMoment;
            var marked = Mark(atMoment, referenceHashes).ToArray();
            if (marked.Length > 0 && marked[0].MatchesReference == true) return marked;
            // A snapshot can record a single document's hash before its link row existed (legacy and imported data):
            // any link to exactly those bytes still proves the reference.
            var exact = group.Where(row => referenceHashes.TryGetValue(row.TargetId, out var reference)
                && string.Equals(reference, row.Sha256, StringComparison.OrdinalIgnoreCase)).ToArray();
            return exact.Length > 0 ? exact.Select(row => row with { MatchesReference = true }) : marked;
        }).ToArray();
    }

    /// <summary>A snapshot stores one hash per record: the digest of the documents linked when it was taken.</summary>
    private static IEnumerable<EvidenceIndexRow> Mark(IEnumerable<EvidenceIndexRow> rows, IReadOnlyDictionary<Guid, string> referenceHashes)
    {
        var set = rows.ToArray();
        if (set.Length == 0) return set;
        var matches = referenceHashes.TryGetValue(set[0].TargetId, out var reference)
            && string.Equals(reference, EvidenceSetDigest.Compute(set.Select(row => row.Sha256)), StringComparison.OrdinalIgnoreCase);
        return set.Select(row => row with { MatchesReference = matches });
    }
}
