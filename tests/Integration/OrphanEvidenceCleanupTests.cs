using System.Net;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using CarbonFootprint.Infrastructure.Evidence;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using static CarbonFootprint.Integration.Tests.ActivityDataServiceTests;

namespace CarbonFootprint.Integration.Tests;

/// <summary>Operator cleanup of stored evidence that no organization's records reference.</summary>
public sealed class OrphanEvidenceCleanupTests
{
    private static readonly TimeSpan Day = TimeSpan.FromHours(24);

    // Structured columns, and columns whose names resemble a storage location, that never hold an object key.
    // A new column belongs in OrphanEvidenceCleanup.ReferencedKeys unless it is known to hold something else.
    private static readonly string[] NotStorageKeys =
    [
        "app.activity_data_versions.formula_inputs_json", "app.activity_data_versions.quality_assessment_json",
        "app.activity_data_versions.transport_leg_json", "app.transport_route_templates.legs_json", "app.activity_import_batches.errors_json",
        "app.audit_events.metadata_json", "app.calculation_line_items.formula_inputs_json",
        "app.calculation_runs.data_quality_summary_json", "app.emission_factor_versions.source_record_key",
        "app.evidence_document_versions.storage_status", "app.managed_formulas.formula_key", "app.managed_formulas.inputs_json",
        "app.managed_formulas.test_cases_json", "identity.system_audit_events.metadata_json",
        "identity.user_logins.provider_key", "staging.conflicts.conflict_key"
    ];

    [Fact]
    public async Task Delete_RemovesOnlyOldOrphans_AcrossOrganizationsAndPages()
    {
        var (first, second) = (await AddOrganizationAsync(), await AddOrganizationAsync());
        var (evidence, pcr, orphan, otherOrphan) = (Key(first), Key(second), Key(first), Key(second));
        var (young, undated, unknown) = (Key(first), Key(first), Key(Guid.NewGuid()));
        await ReferenceFromEvidenceAsync(first, evidence);
        await ReferenceFromPcrAsync(second, pcr);
        string[] outside =
        [
            "system/readiness-sentinel", $"other/{orphan}", $"organizations/{first:N}/reports/{Guid.NewGuid():N}",
            $"organizations/{first:N}/evidence/notes.txt", $"{orphan}/child", $"{orphan}\n"
        ];
        var store = new FakeCatalogue([
            .. outside.Select(Old), Old(evidence), Old(orphan), new(young, DateTimeOffset.UtcNow.AddHours(-23)), new(undated, null), Old(unknown),
            .. Enumerable.Range(0, 600).Select(_ => Old(Key(first))), Old(pcr), Old(otherOrphan)]);

        var (report, lines) = await RunAsync(store, delete: false);
        Assert.Equal(new OrphanEvidenceCleanupResult(607, 2, 2, 1, 602, 0), report);
        Assert.Empty(store.Deleted);
        Assert.Contains($"孤立\t{orphan}", lines);
        Assert.Contains($"孤立\t{otherOrphan}", lines);
        Assert.DoesNotContain(evidence, lines);
        Assert.DoesNotContain(pcr, lines);

        var (result, _) = await RunAsync(store, delete: true);
        Assert.Equal(602, result.Deleted);
        Assert.Contains(orphan, store.Deleted);
        Assert.Contains(otherOrphan, store.Deleted);
        Assert.Empty(store.Deleted.Intersect([evidence, pcr, young, undated, unknown, .. outside]));
    }

    [Fact]
    public async Task ReferenceCommittedAfterListing_KeepsTheObject()
    {
        var organizationId = await AddOrganizationAsync();
        var (viaEvidence, viaPcr, orphan) = (Key(organizationId), Key(organizationId), Key(organizationId));
        var store = new FakeCatalogue([Old(orphan), Old(viaEvidence), Old(viaPcr)])
        {
            BeforeDelete = async key =>
            {
                if (key != orphan) return;
                await ReferenceFromEvidenceAsync(organizationId, viaEvidence);
                await ReferenceFromPcrAsync(organizationId, viaPcr);
            }
        };

        var (result, lines) = await RunAsync(store, delete: true);

        Assert.Equal([orphan], store.Deleted);
        Assert.Equal(1, result.Deleted);
        Assert.Contains($"刪除前已被引用，保留\t{viaEvidence}", lines);
        Assert.Contains($"刪除前已被引用，保留\t{viaPcr}", lines);
    }

    [Fact]
    public async Task ListingOrDatabaseFailure_DeletesNothing()
    {
        var organizationId = await AddOrganizationAsync();
        var store = new FakeCatalogue([.. Enumerable.Range(0, 600).Select(_ => Old(Key(organizationId)))]) { ListingFailure = new IOException("listing") };
        await Assert.ThrowsAsync<IOException>(() => RunAsync(store, delete: true));

        var unreachable = new CarbonFootprintDbContext(new DbContextOptionsBuilder<CarbonFootprintDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=none;Username=none;Timeout=2").UseSnakeCaseNamingConvention().Options,
            new UnscopedOrganizationScope());
        store.ListingFailure = null;
        await using (unreachable)
        {
            await Assert.ThrowsAnyAsync<Exception>(() =>
                new OrphanEvidenceCleanup(unreachable, store, TimeProvider.System, TextWriter.Null).RunAsync(true, Day, default));
        }

        Assert.Empty(store.Deleted);
    }

    [Theory]
    [InlineData("--clean-orphan-evidence", true, false, 24)]
    [InlineData("--clean-orphan-evidence --delete", true, true, 24)]
    [InlineData("--clean-orphan-evidence --delete --minimum-age-hours 1", true, true, 1)]
    [InlineData("--clean-orphan-evidence --minimum-age-hours 72", true, false, 72)]
    [InlineData("--clean-orphan-evidence --delete --minimum-age-hours 0", false, null, null)]
    [InlineData("--clean-orphan-evidence --delete --minimum-age-hours -5", false, null, null)]
    [InlineData("--clean-orphan-evidence --delete --minimum-age-hours", false, null, null)]
    [InlineData("--clean-orphan-evidence --delete --minimum-age-hour 72", false, null, null)]
    [InlineData("--clean-orphan-evidence --delete --minimum-age-hours 99999999", false, null, null)]
    public void Arguments_RequireAnExplicitDeleteFlagAndASafeAge(string args, bool valid, bool? delete, int? hours)
    {
        Assert.Equal(valid, OrphanEvidenceCleanup.TryParse(args.Split(' '), out var parsedDelete, out var minimumAge));
        if (!valid) return;
        Assert.Equal(delete, parsedDelete);
        Assert.Equal(TimeSpan.FromHours(hours!.Value), minimumAge);
    }

    [Fact]
    public async Task AgeBelowTheFloor_IsRejected() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => RunAsync(new FakeCatalogue([]), delete: true, TimeSpan.FromMinutes(59)));

    [Fact]
    public async Task EveryColumnThatCanHoldAnObjectKey_IsCheckedForReferences()
    {
        await using var db = Unscoped();
        var columns = await db.Database.SqlQuery<string>($"""
            SELECT table_schema || '.' || table_name || '.' || column_name AS "Value"
            FROM information_schema.columns
            WHERE table_schema NOT IN ('pg_catalog', 'information_schema')
              AND (data_type IN ('json', 'jsonb', 'ARRAY', 'bytea')
                OR (data_type IN ('text', 'character varying', 'character')
                  AND column_name ~ '(key|object|storage|blob|bucket|path|(^|_)location|attachment|archive)'))
            """).ToArrayAsync();
        var sql = OrphanEvidenceCleanup.ReferencedKeys(db, ["key"]).ToQueryString();

        var uncovered = columns.Except(NotStorageKeys).Where(column =>
        {
            var parts = column.Split('.');
            return !Regex.IsMatch(sql, $@"SELECT (\w+)\.{parts[2]}\b[^;]*?\s+FROM {parts[0]}\.{parts[1]} AS \1\b");
        });

        Assert.Empty(uncovered);
        Assert.Contains("app.evidence_document_versions.object_key", columns);
        Assert.Contains("app.pcr_versions.original_document_object_key", columns);
    }

    [Fact]
    public async Task S3Listing_FollowsPages_AndRejectsFailedOrIncompletePages()
    {
        var first = Page("true", "next", "organizations/a");
        Assert.Equal(["organizations/a", "organizations/b"], (await ListAsync(first, Page("false", "", "organizations/b"))).Select(item => item.Key));
        Assert.Equal(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), (await ListAsync(Page("false", "", "x"))).Single().LastModified);

        await Assert.ThrowsAsync<OrphanEvidenceCleanupException>(() => ListAsync(first, Page("true", "", "organizations/b")));
        await Assert.ThrowsAsync<OrphanEvidenceCleanupException>(() => ListAsync(first, "<Error><Code>InternalError</Code></Error>"));
        await Assert.ThrowsAsync<HttpRequestException>(() => ListAsync(first, null));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("app", "secret")]
    public void OperatorCredentials_AreRequired_AndDifferFromTheApplicationIdentity(string accessKey, string secretKey) =>
        Assert.Throws<OrphanEvidenceCleanupException>(() => new S3EvidenceObjectCatalogue(Configuration(accessKey, secretKey)));

    private static string Page(string truncated, string token, string key) => $"""
        <ListBucketResult xmlns="http://s3.amazonaws.com/doc/2006-03-01/"><IsTruncated>{truncated}</IsTruncated>
        <NextContinuationToken>{token}</NextContinuationToken>
        <Contents><Key>{key}</Key><LastModified>2026-01-02T03:04:05Z</LastModified><Size>1</Size></Contents></ListBucketResult>
        """;

    private static async Task<List<StoredObject>> ListAsync(params string?[] pages)
    {
        using var catalogue = new S3EvidenceObjectCatalogue(Configuration("operator", "secret"), new PageHandler(pages));
        var items = new List<StoredObject>();
        await foreach (var item in catalogue.ListAsync("organizations/", default)) items.Add(item);
        return items;
    }

    private static IConfiguration Configuration(string accessKey, string secretKey) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ObjectStorage:Endpoint"] = "http://storage.test:9000",
            ["ObjectStorage:AccessKey"] = "app",
            ["ObjectStorageOperator:AccessKey"] = accessKey,
            ["ObjectStorageOperator:SecretKey"] = secretKey
        }).Build();

    private static async Task<(OrphanEvidenceCleanupResult Result, string Lines)> RunAsync(
        FakeCatalogue store, bool delete, TimeSpan? minimumAge = null)
    {
        await using var db = Unscoped();
        await using var output = new StringWriter();
        var result = await new OrphanEvidenceCleanup(db, store, TimeProvider.System, output).RunAsync(delete, minimumAge ?? Day, default);
        return (result, output.ToString());
    }

    private static CarbonFootprintDbContext Unscoped() => new(
        new DbContextOptionsBuilder<CarbonFootprintDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("CARBON_TEST_DB_CONNECTION") ?? throw new InvalidOperationException("Isolated database required"))
            .UseSnakeCaseNamingConvention().Options,
        new UnscopedOrganizationScope());

    private static string Key(Guid organizationId) => $"organizations/{organizationId:N}/evidence/{Guid.NewGuid():N}";
    private static StoredObject Old(string key) => new(key, DateTimeOffset.UtcNow.AddHours(-25));

    private static async Task<Guid> AddOrganizationAsync()
    {
        var id = Guid.NewGuid();
        await using var db = Db(id);
        db.Organizations.Add(new OrganizationRecord { Id = id, Name = "Orphan cleanup" });
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task ReferenceFromEvidenceAsync(Guid organizationId, string key)
    {
        await using var db = Db(organizationId);
        var documentId = Guid.NewGuid();
        db.EvidenceDocuments.Add(new EvidenceDocumentRecord { Id = documentId, OrganizationId = organizationId, Title = "t", Category = "Invoice" });
        db.EvidenceDocumentVersions.Add(new EvidenceDocumentVersionRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            DocumentId = documentId,
            VersionNumber = 1,
            ObjectKey = key,
            OriginalFileName = "f",
            ContentType = "text/plain",
            SizeBytes = 1,
            Sha256 = new string('a', 64),
            ScanStatus = "Clean",
            UploadedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private static async Task ReferenceFromPcrAsync(Guid organizationId, string key)
    {
        await using var db = Db(organizationId);
        db.PcrVersions.Add(new PcrVersionRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            RuleSetId = Guid.NewGuid(),
            RegistrationNumber = $"PCR-{Guid.NewGuid():N}",
            VersionNumber = 1,
            Title = "Cleanup PCR",
            PublicationStatus = "Draft",
            SourceReference = "https://example.test/pcr",
            OriginalDocumentObjectKey = key
        });
        await db.SaveChangesAsync();
    }

    private sealed class FakeCatalogue(StoredObject[] objects) : IEvidenceObjectCatalogue
    {
        public List<string> Deleted { get; } = [];
        public Exception? ListingFailure { get; set; }
        public Func<string, Task> BeforeDelete { get; init; } = _ => Task.CompletedTask;

        public async IAsyncEnumerable<StoredObject> ListAsync(string prefix, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            foreach (var item in objects) yield return item;
            if (ListingFailure is not null) throw ListingFailure;
        }

        public async Task DeleteAsync(string key, CancellationToken cancellationToken)
        {
            await BeforeDelete(key);
            Deleted.Add(key);
        }
    }

    private sealed class PageHandler(string?[] pages) : HttpMessageHandler
    {
        private int _next;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var page = pages[_next++];
            return Task.FromResult(page is null
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(page) });
        }
    }
}
