using System.Data;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CarbonFootprint.Domain.Modules.Calculations;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Infrastructure.Persistence;

/// <param name="ArchiveSha256">SHA-256 of hashes.sha256, which lists the SHA-256 of every other file in the archive.</param>
public sealed record AuditArchiveArtifact(
    byte[] Bytes, string AuditJsonSha256, DateTimeOffset? CutoffTimestamp, Guid? CutoffId, string ArchiveSha256);

/// <summary>
/// Verification archive for an existing run (see docs/architecture/verification-archive.md): run-derived inputs and results,
/// cutoff-bounded audit events, review records and a hash list. It records evidence for verifiers; it is not a certification.
/// </summary>
public sealed class AuditArchive(CarbonFootprintDbContext db, IOrganizationScope organizationScope)
{
    public async Task<AuditArchiveArtifact?> BuildAsync(Guid runId, CancellationToken cancellationToken,
        DateTimeOffset? cutoffTimestamp = null, Guid? cutoffId = null)
    {
        if (!organizationScope.OrganizationId.HasValue) return null;
        if (cutoffTimestamp.HasValue != cutoffId.HasValue) throw new ArgumentException("Audit cutoff 必須同時提供 timestamp 與 ID。");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var organizationId = organizationScope.OrganizationId.Value;
        var run = await db.CalculationRuns.AsNoTracking().SingleOrDefaultAsync(
            item => item.OrganizationId == organizationId && item.Id == runId, cancellationToken);
        if (run is null) return null;
        if (!CanonicalManifest.HasValidSha256(run.CanonicalInputManifest, run.InputSha256))
            throw new InvalidOperationException("Calculation manifest 雜湊不符，無法匯出稽核 archive。");
        var lines = await db.CalculationLineItems.AsNoTracking().Where(item => item.CalculationRunId == runId).ToArrayAsync(cancellationToken);
        // Only immutable run references seed discovery; current project/PCR/evidence links can change after a cutoff.
        var resources = new HashSet<Guid> { runId, run.ProjectVersionId };
        using var manifest = JsonDocument.Parse(run.CanonicalInputManifest);
        if (manifest.RootElement.TryGetProperty("productVersionId", out var productVersion)
            && productVersion.TryGetGuid(out var productVersionId)) resources.Add(productVersionId);
        foreach (var line in lines) { resources.Add(line.ActivityId); resources.Add(line.FactorVersionId); }
        var directEvents = await db.AuditEvents.AsNoTracking().Where(item => item.OrganizationId == organizationId && resources.Contains(item.ResourceId))
            .ToArrayAsync(cancellationToken);
        bool Included(AuditEventRecord item) => !cutoffTimestamp.HasValue || item.Timestamp < cutoffTimestamp
            || (item.Timestamp == cutoffTimestamp && string.CompareOrdinal(item.Id.ToString("D"), cutoffId!.Value.ToString("D")) <= 0);
        var correlations = directEvents.Where(Included).Select(item => item.CorrelationId).Distinct().ToArray();
        var events = await db.AuditEvents.AsNoTracking().Where(item => item.OrganizationId == organizationId
                && (resources.Contains(item.ResourceId) || correlations.Contains(item.CorrelationId)))
            .OrderBy(item => item.Timestamp).ThenBy(item => item.Id).ToArrayAsync(cancellationToken);
        if (cutoffTimestamp.HasValue)
            events = events.Where(Included).ToArray();
        else if (events.Length > 0) { cutoffTimestamp = events[^1].Timestamp; cutoffId = events[^1].Id; }
        var rows = events.Select(item => new Dictionary<string, object?>
        {
            ["id"] = item.Id,
            ["timestamp"] = item.Timestamp,
            ["actorId"] = item.ActorId,
            ["organizationId"] = item.OrganizationId,
            ["action"] = item.Action,
            ["resourceType"] = item.ResourceType,
            ["resourceId"] = item.ResourceId,
            ["beforeHash"] = item.BeforeHash,
            ["afterHash"] = item.AfterHash,
            ["correlationId"] = item.CorrelationId,
            ["metadata"] = ReadMetadata(item.MetadataJson)
        }).ToArray();
        var auditJson = AuditWriter.Canonical(new Dictionary<string, object?>
        {
            ["archiveSchemaVersion"] = "audit-archive-v1",
            ["organizationId"] = organizationId,
            ["runId"] = runId,
            ["projectVersionId"] = run.ProjectVersionId,
            ["inputManifestSha256"] = run.InputSha256,
            ["cutoffTimestamp"] = cutoffTimestamp,
            ["cutoffId"] = cutoffId,
            ["resourceIds"] = events.Select(item => item.ResourceId).Append(runId).Append(run.ProjectVersionId)
                .Distinct().OrderBy(id => id.ToString("D"), StringComparer.Ordinal).ToArray(),
            ["events"] = rows,
            ["scope"] = "tenant immutable run/project/activity/factor references and cutoff-bounded shared correlations; excludes global system audit",
            ["pcrReference"] = "unknown: existing canonical manifest contains a PCR label but no immutable PCR resource ID; no current project inference"
        });
        var auditHash = AuditWriter.Sha256(auditJson);
        var files = new List<(string Name, byte[] Content)>
        {
            ("audit.json", Utf8(auditJson)),
            ("audit.sha256", Utf8(auditHash + "  audit.json\n")),
            ("canonical-input-manifest.json", Utf8(run.CanonicalInputManifest)),
            ("canonical-input-manifest.sha256", Utf8(run.InputSha256 + "  canonical-input-manifest.json\n"))
        };
        files.AddRange(await VerificationArchiveContent.BuildAsync(db, run, lines, cutoffTimestamp, cutoffId, cancellationToken));
        var hashList = string.Concat(files.OrderBy(file => file.Name, StringComparer.Ordinal)
            .Select(file => $"{Convert.ToHexStringLower(SHA256.HashData(file.Content))}  {file.Name}\n"));
        var hashBytes = Utf8(hashList);
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files.Append(("hashes.sha256", hashBytes)).OrderBy(file => file.Item1, StringComparer.Ordinal))
                WriteEntry(zip, name, content);
        }
        await transaction.CommitAsync(cancellationToken);
        return new AuditArchiveArtifact(buffer.ToArray(), auditHash, cutoffTimestamp, cutoffId, Convert.ToHexStringLower(SHA256.HashData(hashBytes)));
    }

    private static object? ReadMetadata(string json)
    {
        using var document = JsonDocument.Parse(json);
        return Read(document.RootElement);
        static object? Read(JsonElement element) => element.ValueKind switch
        {
            JsonValueKind.Object => element.EnumerateObject().ToDictionary(property => property.Name, property => Read(property.Value)),
            JsonValueKind.Array => element.EnumerateArray().Select(Read).ToArray(),
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.GetDecimal(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => null,
            _ => throw new InvalidOperationException("Audit metadata 格式無效。")
        };
    }

    private static byte[] Utf8(string text) => new UTF8Encoding(false).GetBytes(text);

    private static void WriteEntry(ZipArchive zip, string name, byte[] content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var stream = entry.Open();
        stream.Write(content);
    }
}
