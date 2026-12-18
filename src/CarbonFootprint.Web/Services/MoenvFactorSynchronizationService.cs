using CarbonFootprint.Domain.Modules.Factors;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

namespace CarbonFootprint.Web.Services;

public sealed record MoenvFactorSynchronizationResult(
    int CreatedCount,
    int UnchangedCount,
    int WithdrawnCount,
    int SkippedCount);

public sealed record MoenvDeploymentSynchronizationResult(
    int OrganizationCount,
    int CreatedCount,
    int UnchangedCount,
    int WithdrawnCount,
    int SkippedCount);

public sealed class MoenvFactorSynchronizationService
{
    private readonly DbContextOptions<CarbonFootprintDbContext> _dbContextOptions;
    private readonly IMoenvFactorSource _factorSource;

    public MoenvFactorSynchronizationService(
        DbContextOptions<CarbonFootprintDbContext> dbContextOptions,
        IMoenvFactorSource factorSource)
    {
        _dbContextOptions = dbContextOptions;
        _factorSource = factorSource;
    }

    public async Task<MoenvDeploymentSynchronizationResult> SynchronizeExistingOrganizationsAsync(
        string correlationId,
        CancellationToken cancellationToken)
    {
        await using var lookupContext = new CarbonFootprintDbContext(
            _dbContextOptions,
            new UnscopedOrganizationScope());
        var organizationIds = await lookupContext.Organizations
            .IgnoreQueryFilters()
            .OrderBy(item => item.Id)
            .Select(item => item.Id)
            .ToArrayAsync(cancellationToken);
        return await SynchronizeAsync(organizationIds, actorId: null, correlationId, cancellationToken);
    }

    public async Task<MoenvFactorSynchronizationResult> SynchronizeOrganizationAsync(
        Guid organizationId,
        Guid? actorId,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var result = await SynchronizeAsync([organizationId], actorId, correlationId, cancellationToken);
        return new MoenvFactorSynchronizationResult(result.CreatedCount, result.UnchangedCount,
            result.WithdrawnCount, result.SkippedCount);
    }

    private async Task<MoenvDeploymentSynchronizationResult> SynchronizeAsync(
        Guid[] organizationIds, Guid? actorId, string correlationId, CancellationToken cancellationToken)
    {
        var batchId = Guid.NewGuid();
        for (var attempt = 1; ; attempt++)
        {
            MoenvFactorDownload? download = null;
            string? inputSha256 = null;
            var sourceVersions = Array.Empty<string>();
            var phase = "download";
            var completedOrganizations = 0;
            var created = 0;
            var unchanged = 0;
            var withdrawn = 0;

            async Task RecordOutcomeAsync(string outcome, Exception? error = null, int retryAfterSeconds = 0)
            {
                await using var auditContext = new CarbonFootprintDbContext(_dbContextOptions, new UnscopedOrganizationScope());
                new AuditWriter(auditContext).AppendSystem(
                    $"factor.synchronization.{outcome}", "FactorSynchronization", batchId, actorId, MoenvFactorClient.DatasetReference,
                    null, null, $"Independent synchronization attempt outcome: {outcome}; no catalogue state mutation",
                    correlationId, operation: "attempt", metadata: new Dictionary<string, object?>
                    {
                        ["BatchId"] = batchId,
                        ["Attempt"] = attempt,
                        ["Outcome"] = outcome,
                        ["Phase"] = phase,
                        ["OrganizationIds"] = organizationIds,
                        ["CompletedOrganizations"] = completedOrganizations,
                        ["InputSha256"] = inputSha256,
                        ["InputHashKind"] = "ordered-source-record-sha256-list-v1",
                        ["SourceVersions"] = sourceVersions,
                        ["CreatedCount"] = created,
                        ["UnchangedCount"] = unchanged,
                        ["WithdrawnCount"] = withdrawn,
                        ["SkippedCount"] = download?.SkippedCount,
                        ["ErrorCode"] = error?.Data["MoenvErrorCode"] as string ?? error?.GetType().Name,
                        ["HttpStatusCode"] = (int?)(error as HttpRequestException)?.StatusCode,
                        ["RetryAfterSeconds"] = retryAfterSeconds
                    });
                // Persist cancellation/failure separately from catalogue writes; never log request URLs or keys.
                await auditContext.SaveChangesAsync(CancellationToken.None);
            }

            await RecordOutcomeAsync("started");
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (organizationIds.Length == 0)
                {
                    await RecordOutcomeAsync("skipped-no-organizations");
                    return new MoenvDeploymentSynchronizationResult(0, 0, 0, 0, 0);
                }
                download = await _factorSource.DownloadAsync(cancellationToken);
                inputSha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
                    string.Join('\n', download.Records.Select(record => record.SourceRecordSha256).Order(StringComparer.Ordinal)))));
                sourceVersions = download.Records.Select(record => $"CFP_P_02-{record.AnnouncementYear?.ToString() ?? "未標示年份"}")
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
                phase = "apply";
                var result = await SynchronizeGlobalCatalogueAsync(actorId, correlationId, download, cancellationToken);
                created = result.CreatedCount;
                unchanged = result.UnchangedCount;
                withdrawn = result.WithdrawnCount;
                completedOrganizations = organizationIds.Length;
                await RecordOutcomeAsync("completed");
                return new MoenvDeploymentSynchronizationResult(organizationIds.Length, created, unchanged, withdrawn, download.SkippedCount);
            }
            catch (Exception exception)
            {
                var transient = exception is HttpRequestException { StatusCode: null or System.Net.HttpStatusCode.RequestTimeout or System.Net.HttpStatusCode.TooManyRequests }
                    || exception is HttpRequestException { StatusCode: >= System.Net.HttpStatusCode.InternalServerError }
                    || exception is TaskCanceledException && !cancellationToken.IsCancellationRequested;
                var retryAfterSeconds = phase == "download" && transient && attempt < 3 && !cancellationToken.IsCancellationRequested
                    ? 1 << (attempt - 1) : 0;
                await RecordOutcomeAsync(cancellationToken.IsCancellationRequested ? "cancelled" : "failed", exception, retryAfterSeconds);
                if (retryAfterSeconds == 0)
                {
                    throw;
                }
                await Task.Delay(TimeSpan.FromSeconds(retryAfterSeconds), cancellationToken);
            }
        }
    }

    /// <summary>
    /// Applies the download to the global catalogue once, whichever organization asked: versions are stored with no
    /// organization, matched by stable source record key, superseded when the record changes and withdrawn when the
    /// record disappears from a non-empty download. Organization copies from before the global catalogue are left as
    /// they are so historical references keep their values.
    /// </summary>
    private async Task<MoenvFactorSynchronizationResult> SynchronizeGlobalCatalogueAsync(
        Guid? actorId, string correlationId, MoenvFactorDownload download, CancellationToken cancellationToken)
    {
        await using var dbContext = new CarbonFootprintDbContext(_dbContextOptions, new UnscopedOrganizationScope());
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        // Serializes concurrent synchronizations so two requests cannot both create the same new factor.
        await dbContext.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtext('global-factor-catalogue'))", cancellationToken);
        var globalVersions = await dbContext.EmissionFactorVersions.IgnoreQueryFilters()
            .Where(item => item.OrganizationId == null && item.SourceReference == MoenvFactorClient.DatasetReference)
            .ToArrayAsync(cancellationToken);
        var latestByKey = globalVersions.GroupBy(item => item.SourceRecordKey, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.MaxBy(item => item.VersionNumber)!, StringComparer.Ordinal);
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var createdCount = 0;
        var unchangedCount = 0;
        foreach (var source in download.Records)
        {
            var sourceName = string.IsNullOrWhiteSpace(source.DepartmentName) ? "環境部氣候變遷署" : source.DepartmentName.Trim();
            // shortcut: CFP_P_02 has no record id, so name+unit+department is the stable key; a renamed record becomes a new factor.
            var key = BuildExternalFactorKey(source.Name, source.DenominatorUnitCode, sourceName);
            if (!seenKeys.Add(key)) continue;
            latestByKey.TryGetValue(key, out var current);
            var datasetVersion = $"CFP_P_02-{source.AnnouncementYear?.ToString() ?? "未標示年份"}";
            if (current is not null
                && current.PublicationStatus == FactorPublicationStatus.Published.ToString()
                && current.Value == source.Value
                && string.Equals(current.SourceDatasetVersion, datasetVersion, StringComparison.Ordinal)
                && string.Equals(current.OriginalDocumentSha256, source.SourceRecordSha256, StringComparison.Ordinal))
            {
                unchangedCount++;
                continue;
            }

            var publishedAt = DateTimeOffset.UtcNow;
            if (current is { } predecessor && predecessor.PublicationStatus == FactorPublicationStatus.Published.ToString())
            {
                Withdraw(dbContext, predecessor, "factor.version.auto-withdrawn", actorId, correlationId, publishedAt);
                // Release the one-published-per-key index before the successor is inserted.
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            var factor = new EmissionFactorVersionRecord
            {
                Id = Guid.NewGuid(),
                OrganizationId = null,
                SourceRecordKey = key,
                FactorId = current?.FactorId ?? Guid.NewGuid(),
                VersionNumber = (current?.VersionNumber ?? 0) + 1,
                Name = source.Name,
                Value = source.Value,
                NumeratorUnitCode = "kgCO2e",
                DenominatorUnitCode = source.DenominatorUnitCode,
                Geography = "TW",
                ValidFrom = source.AnnouncementYear.HasValue ? new DateOnly(source.AnnouncementYear.Value, 1, 1) : null,
                ValidTo = null,
                PublicationStatus = FactorPublicationStatus.Published.ToString(),
                SourceDatasetVersion = datasetVersion,
                LicenseCode = "政府資料開放授權條款第1版",
                SourceType = "government-database",
                SourceName = sourceName,
                SourceReference = MoenvFactorClient.DatasetReference,
                DatasetName = "環境部碳足跡排放係數",
                OriginalDocumentName = $"CFP_P_02-record-{source.SourceRecordSha256[..12]}.json",
                OriginalDocumentSha256 = source.SourceRecordSha256,
                Applicability = "環境部公開資料的宣告單位已對應受控單位；選用時仍須確認盤查邊界與適用性。",
                ReviewStatus = FactorReviewStatus.NotRequired.ToString(),
                PublishedAt = publishedAt,
                SupersedesVersionId = current?.Id
            };
            dbContext.EmissionFactorVersions.Add(factor);
            AuditSystem(dbContext, factor, "factor.version.synced", actorId, correlationId);
            latestByKey[key] = factor;
            createdCount++;
        }

        var removedCount = 0;
        if (download.Records.Count > 0)
        {
            foreach (var removed in latestByKey.Values.Where(item => !seenKeys.Contains(item.SourceRecordKey)
                         && item.PublicationStatus == FactorPublicationStatus.Published.ToString()))
            {
                Withdraw(dbContext, removed, "factor.version.source-removed", actorId, correlationId, DateTimeOffset.UtcNow);
                removedCount++;
            }
        }

        new AuditWriter(dbContext).AppendSystem("factor.synchronization.applied", "FactorCatalogue", Guid.Empty, actorId,
            MoenvFactorClient.DatasetReference, null, null, "Global catalogue synchronization summary; mutations recorded per factor version",
            correlationId, operation: "attempt", metadata: new Dictionary<string, object?>
            {
                ["CreatedCount"] = createdCount,
                ["UnchangedCount"] = unchangedCount,
                ["WithdrawnRemovedCount"] = removedCount,
                ["SkippedCount"] = download.SkippedCount
            });
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new MoenvFactorSynchronizationResult(createdCount, unchangedCount, removedCount, download.SkippedCount);
    }

    private static void Withdraw(CarbonFootprintDbContext dbContext, EmissionFactorVersionRecord factor, string action,
        Guid? actorId, string correlationId, DateTimeOffset withdrawnAt)
    {
        factor.PublicationStatus = FactorPublicationStatus.Withdrawn.ToString();
        factor.WithdrawnAt = withdrawnAt;
        AuditSystem(dbContext, factor, action, actorId, correlationId);
    }

    private static void AuditSystem(CarbonFootprintDbContext dbContext, EmissionFactorVersionRecord factor, string action,
        Guid? actorId, string correlationId)
    {
        dbContext.ChangeTracker.DetectChanges();
        var entry = dbContext.Entry(factor);
        new AuditWriter(dbContext).AppendSystem(action, "EmissionFactorVersion", factor.Id, actorId, MoenvFactorClient.DatasetReference,
            entry.State == EntityState.Added ? null : AuditProjection.Capture(entry, original: true), AuditProjection.Capture(entry),
            "Controlled MOENV source synchronization", correlationId,
            metadata: new Dictionary<string, object?> { ["sourceRecordSha256"] = factor.OriginalDocumentSha256 });
    }

    private static string BuildExternalFactorKey(string name, string unitCode, string sourceName) =>
        $"{name.Trim()}\u001f{unitCode.Trim()}\u001f{sourceName.Trim()}";

}
