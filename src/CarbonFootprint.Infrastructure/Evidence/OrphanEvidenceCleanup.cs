using System.Globalization;
using System.Text.RegularExpressions;
using CarbonFootprint.Domain.Modules.Evidence;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Infrastructure.Evidence;

public sealed record StoredObject(string Key, DateTimeOffset? LastModified);

/// <summary>Operator-only view of the evidence bucket; the seam <see cref="OrphanEvidenceCleanup"/> depends on.</summary>
public interface IEvidenceObjectCatalogue
{
    /// <summary>Lists every object under the prefix; throws when the listing cannot be completed.</summary>
    IAsyncEnumerable<StoredObject> ListAsync(string prefix, CancellationToken cancellationToken);

    Task DeleteAsync(string key, CancellationToken cancellationToken);
}

public sealed record OrphanEvidenceCleanupResult(
    int Scanned, int Referenced, int TooRecent, int UnknownOrganization, int Orphaned, int Deleted);

/// <summary>Failure whose message is safe to show to the operator.</summary>
public sealed class OrphanEvidenceCleanupException(string message) : Exception(message);

/// <summary>Reports, and on explicit request deletes, stored evidence that no database record references.</summary>
public sealed partial class OrphanEvidenceCleanup(
    CarbonFootprintDbContext db, IEvidenceObjectCatalogue catalogue, TimeProvider time, TextWriter output)
{
    public const string Command = "--clean-orphan-evidence";
    public const string Usage = $"用法：{Command} [--delete] [--minimum-age-hours <1 至 87600 的整數，預設 24>]";
    public const int MaximumDeletionsPerRun = 10_000;
    private const string Prefix = "organizations/";
    private const int PageSize = 500;
    private static readonly TimeSpan MinimumAgeFloor = TimeSpan.FromHours(1);

    public static bool TryParse(IReadOnlyList<string> args, out bool delete, out TimeSpan minimumAge)
    {
        delete = false;
        minimumAge = TimeSpan.FromHours(24);
        for (var index = 0; index < args.Count; index++)
        {
            switch (args[index])
            {
                case Command:
                    break;
                case "--delete":
                    delete = true;
                    break;
                case "--minimum-age-hours" when index + 1 < args.Count
                    && int.TryParse(args[index + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var hours)
                    && hours is >= 1 and <= 87_600:
                    minimumAge = TimeSpan.FromHours(hours);
                    index++;
                    break;
                default:
                    return false;
            }
        }

        return true;
    }

    public async Task<OrphanEvidenceCleanupResult> RunAsync(bool delete, TimeSpan minimumAge, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(minimumAge, MinimumAgeFloor);
        var applied = await db.Database.GetAppliedMigrationsAsync(cancellationToken);
        if (!applied.ToHashSet().SetEquals(db.Database.GetMigrations()))
        {
            throw new OrphanEvidenceCleanupException("資料庫 migration 與此版本程式不一致，無法確認所有物件引用。");
        }

        var cutoff = time.GetUtcNow() - minimumAge;
        int scanned = 0, referencedCount = 0, tooRecent = 0, unknownOrganization = 0, orphaned = 0, deleted = 0;
        var candidates = new List<string>();
        await foreach (var page in catalogue.ListAsync(Prefix, cancellationToken).Chunk(PageSize).WithCancellation(cancellationToken))
        {
            var evidence = page.Where(item => EvidenceKey().IsMatch(item.Key)).ToArray();
            var referenced = await ReferencedKeys(db, evidence.Select(item => item.Key).ToArray()).ToHashSetAsync(cancellationToken);
            var organizationIds = evidence.Select(item => OrganizationId(item.Key)).Distinct().ToArray();
            var knownOrganizations = await db.Organizations.IgnoreQueryFilters()
                .Where(item => organizationIds.Contains(item.Id)).Select(item => item.Id).ToHashSetAsync(cancellationToken);
            scanned += evidence.Length;
            foreach (var item in evidence)
            {
                if (referenced.Contains(item.Key))
                {
                    referencedCount++;
                }
                else if (!knownOrganizations.Contains(OrganizationId(item.Key)))
                {
                    unknownOrganization++;
                    await output.WriteLineAsync($"組織不存在，保留\t{item.Key}");
                }
                else if (item.LastModified is null || item.LastModified > cutoff)
                {
                    tooRecent++;
                    await output.WriteLineAsync($"未達最短保留時間，保留\t{item.Key}");
                }
                else
                {
                    orphaned++;
                    await output.WriteLineAsync($"孤立\t{item.Key}");
                    if (delete && candidates.Count < MaximumDeletionsPerRun)
                    {
                        candidates.Add(item.Key);
                    }
                }
            }
        }

        foreach (var key in candidates)
        {
            if (await ReferencedKeys(db, [key]).AnyAsync(cancellationToken))
            {
                await output.WriteLineAsync($"刪除前已被引用，保留\t{key}");
                continue;
            }

            await catalogue.DeleteAsync(key, cancellationToken);
            deleted++;
            await output.WriteLineAsync($"已刪除\t{key}");
        }

        await output.WriteLineAsync(
            $"完成（{(delete ? "刪除模式" : "僅報告，未刪除任何物件")}）：掃描 {scanned}、已引用 {referencedCount}、未達最短保留時間 {tooRecent}、組織不存在 {unknownOrganization}、孤立 {orphaned}、已刪除 {deleted}。");
        if (delete && orphaned > candidates.Count)
        {
            await output.WriteLineAsync($"單次最多刪除 {MaximumDeletionsPerRun} 個物件，請再次執行以處理其餘項目。");
        }

        return new(scanned, referencedCount, tooRecent, unknownOrganization, orphaned, deleted);
    }

    /// <summary>
    /// The given keys that any organization's records reference; covers every column that stores an object key.
    /// A version with an approved disposition no longer references its object.
    /// </summary>
    public static IQueryable<string> ReferencedKeys(CarbonFootprintDbContext db, string[] keys) =>
        db.EvidenceDocumentVersions.IgnoreQueryFilters()
            .Where(item => keys.Contains(item.ObjectKey) && !db.EvidenceDispositions.IgnoreQueryFilters()
                .Any(disposition => disposition.DocumentVersionId == item.Id && disposition.Status == EvidenceDispositionStatus.Approved)).Select(item => item.ObjectKey)
            .Union(db.PcrVersions.IgnoreQueryFilters()
                .Where(item => keys.Contains(item.OriginalDocumentObjectKey)).Select(item => item.OriginalDocumentObjectKey));

    private static Guid OrganizationId(string key) => Guid.ParseExact(key.AsSpan(Prefix.Length, 32), "N");

    // Matches the keys written by EvidenceStorageService.StoreAsync.
    [GeneratedRegex(@"\Aorganizations/[0-9a-f]{32}/evidence/[0-9a-f]{32}\z", RegexOptions.CultureInvariant)]
    private static partial Regex EvidenceKey();
}
