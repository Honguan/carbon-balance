using System.Data.Common;
using System.Diagnostics;
using System.Security.Claims;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Infrastructure.Identity;
using CarbonFootprint.Infrastructure.Persistence;
using CarbonFootprint.Web.Pages;
using CarbonFootprint.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace CarbonFootprint.Integration.Tests;

/// <summary>#49: with 120 projects, 10,000 activities and 10,000 factors the workspace reads only what the section renders.</summary>
[Collection(GlobalFactorCatalogueTests.Catalogue)]
public sealed class WorkspaceQueryScopeTests(ITestOutputHelper output)
{
    private const int ProjectCount = 120;
    private const int FactorCount = 10_000;
    private const int ActivitiesPerProject = 84; // 120 × 84 = 10,080 activities
    private const double LatencyBudgetMilliseconds = 3000;

    [Fact]
    public async Task EachSection_ReadsBoundedProjectScopedDataWithinQueryAndLatencyBudgets()
    {
        var organizationId = Guid.NewGuid();
        var reviewerId = Guid.NewGuid();
        var projectIds = await SeedAsync(organizationId, reviewerId);
        var selected = projectIds[^1]; // newest project; the picker lists the newest 100 first

        var governance = await LoadAsync(organizationId, reviewerId, selected, Organization);
        Assert.InRange(governance.Queries, 1, 14);
        Assert.Equal(ProjectCount, governance.Page.InventoryProjectTotal);
        Assert.Equal(CarbonFootprint.Web.Services.WorkspaceQueries.MaxListedProjects, governance.Page.InventoryProjects.Count);
        Assert.Contains(selected, governance.Page.InventoryProjects.Select(item => item.Id));

        // A project outside the newest 100 is still reachable when requested explicitly.
        var oldest = await LoadAsync(organizationId, reviewerId, projectIds[0], Organization);
        Assert.Equal(projectIds[0], oldest.Page.ProjectVersionId);
        Assert.Contains(projectIds[0], oldest.Page.InventoryProjects.Select(item => item.Id));

        // The picker search finds an older inventory by product name, lists the current one after the matches, and takes wildcards literally.
        foreach (var (search, expected) in new[]
        {
            ("legacy_%", new[] { projectIds[0], selected }), ("%", [projectIds[0], selected]),
            ("_", [projectIds[0], selected]), ("S_ope", [selected])
        })
        {
            var found = await LoadAsync(organizationId, reviewerId, selected, (db, shell) =>
            {
                var page = Organization(db, shell);
                page.ProjectQuery = search;
                return page;
            });
            Assert.InRange(found.Queries, 1, 14);
            Assert.Equal(expected, found.Page.InventoryProjects.Select(item => item.Id));
            Assert.Equal(ProjectCount, found.Page.InventoryProjectTotal);
            Assert.Equal(selected, found.Page.ProjectVersionId);
        }

        var factors = await LoadAsync(organizationId, reviewerId, selected, (_, shell) => Factors(shell));
        Assert.InRange(factors.Queries, 1, 20);
        Assert.Equal(CarbonFootprint.Web.Services.WorkspaceQueries.FactorPageSize, factors.Page.Factors.Count);
        Assert.Equal(FactorCount, factors.Page.FactorTotal);
        Assert.Equal(FactorCount / CarbonFootprint.Web.Services.WorkspaceQueries.FactorPageSize, factors.Page.FactorPageCount);
        var second = await LoadAsync(organizationId, reviewerId, selected, (_, shell) => Factors(shell, page: 2));
        Assert.Empty(factors.Page.Factors.Select(item => item.Id).Intersect(second.Page.Factors.Select(item => item.Id)));
        var searched = await LoadAsync(organizationId, reviewerId, selected, (_, shell) => Factors(shell, query: "Needle_%"));
        Assert.Equal(1, searched.Page.FactorTotal);

        var lifecycle = await LoadAsync(organizationId, reviewerId, selected, (_, shell) => new WorkspaceLifecycleModel(shell, null!) { Stage = "raw-material" });
        Assert.InRange(lifecycle.Queries, 1, 25);
        Assert.Equal(ActivitiesPerProject, lifecycle.Page.ActivityTotal);
        Assert.Equal(CarbonFootprint.Web.Services.WorkspaceQueries.ActivityPageSize, lifecycle.Page.Activities.Count);
        Assert.All(lifecycle.Page.Activities, item => Assert.Equal(selected, item.InventoryProjectVersionId));
        Assert.Equal(CarbonFootprint.Web.Services.WorkspaceQueries.MaxSelectableFactors, lifecycle.Page.SelectableFactors.Count);
        Assert.True(lifecycle.Page.SelectableFactorTotal > lifecycle.Page.SelectableFactors.Count);
        Assert.True(lifecycle.Page.ReferencedFactors.Count <= ActivitiesPerProject);
        Assert.All(lifecycle.Page.EvidenceFiles, item => Assert.Contains(item.TargetId, lifecycle.Page.Activities.Select(a => a.Id)));

        var older = await LoadAsync(organizationId, reviewerId, selected, (_, shell) => new WorkspaceLifecycleModel(shell, null!) { Stage = "raw-material", ActivityPage = 2 });
        Assert.Equal(ActivitiesPerProject - lifecycle.Page.Activities.Count, older.Page.Activities.Count);
        Assert.Empty(older.Page.Activities.Select(item => item.Id).Intersect(lifecycle.Page.Activities.Select(item => item.Id)));
        Assert.Equal(lifecycle.Page.StageEmissions, older.Page.StageEmissions);

        // Factor search narrows the offered factors, with wildcards literal; the edited activity's factor stays offered.
        Task<(WorkspaceLifecycleModel Page, int Queries, double Milliseconds)> Search(string? query, Guid? activityId = null) =>
            LoadAsync(organizationId, reviewerId, selected, (_, shell) =>
                new WorkspaceLifecycleModel(shell, null!) { Stage = "raw-material", FactorQuery = query, ActivityId = activityId });
        var needle = await Search("needle_%");
        Assert.InRange(needle.Queries, 1, 25);
        Assert.Equal("Needle_% factor", Assert.Single(needle.Page.SelectableFactors).Name);
        Assert.Equal(1, needle.Page.SelectableFactorTotal);
        Assert.Empty((await Search("r_0")).Page.SelectableFactors);

        var activity = lifecycle.Page.Activities.Single(item => item.Name == "Material 000");
        Assert.DoesNotContain(activity.FactorVersionId, lifecycle.Page.SelectableFactors.Select(item => item.Id)); // beyond the limit
        var editing = await Search(null, activity.Id);
        Assert.Contains(activity.FactorVersionId, editing.Page.SelectableFactors.Select(item => item.Id));
        var editingSearched = await Search("Needle_%", activity.Id);
        Assert.InRange(editingSearched.Queries, 1, 25);
        Assert.Equal(2, editingSearched.Page.SelectableFactors.Count);
        Assert.Contains(activity.FactorVersionId, editingSearched.Page.SelectableFactors.Select(item => item.Id));
        Assert.Equal(1, editingSearched.Page.SelectableFactorTotal);

        var alias = await SeedAliasedGlobalFactorAsync(organizationId);
        Assert.Equal($"{alias}（Global master）", Assert.Single((await Search(alias)).Page.SelectableFactors).Name);

        var calculation = await LoadAsync(organizationId, reviewerId, selected,
            (db, shell) => new WorkspaceCalculationModel(shell, null!, null!, InventoryServices.Readiness(db), null!));
        Assert.InRange(calculation.Queries, 1, 40);
        Assert.Equal(1, calculation.Page.SavedStageCount);
        Assert.NotNull(calculation.Page.Readiness);

        foreach (var (name, result) in new[]
        {
            ("governance", (governance.Queries, governance.Milliseconds)), ("factors", (factors.Queries, factors.Milliseconds)),
            ("lifecycle", (lifecycle.Queries, lifecycle.Milliseconds)), ("calculation", (calculation.Queries, calculation.Milliseconds))
        })
        {
            output.WriteLine($"{name}: {result.Queries} queries, {result.Milliseconds:F0} ms");
            Assert.True(result.Milliseconds < LatencyBudgetMilliseconds, $"{name} took {result.Milliseconds:F0} ms (budget {LatencyBudgetMilliseconds:F0} ms).");
        }
    }

    private static WorkspaceModel Organization(CarbonFootprintDbContext db, WorkspaceShell shell) => new(shell, null!, null!, null!, null!);

    private static WorkspaceFactorsModel Factors(WorkspaceShell shell, int page = 1, string? query = null) =>
        new(shell, null!, null!) { FactorPage = page, FactorQuery = query };

    private static async Task<string> SeedAliasedGlobalFactorAsync(Guid organizationId)
    {
        var factorId = Guid.NewGuid();
        var alias = $"Alias {factorId:N}";
        await using (var catalogue = Db(null)) // global versions are written by the unscoped catalogue
        {
            catalogue.EmissionFactorVersions.Add(Factor(Guid.NewGuid(), null, factorId, "Global master",
                Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(factorId.ToByteArray()))));
            await catalogue.SaveChangesAsync();
        }
        await using var db = Db(organizationId);
        db.OrganizationFactorSettings.Add(new OrganizationFactorSettingRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            FactorId = factorId,
            Alias = alias
        });
        await db.SaveChangesAsync();
        return alias;
    }

    private static EmissionFactorVersionRecord Factor(Guid id, Guid? organizationId, Guid factorId, string name, string sha256) => new()
    {
        Id = id,
        OrganizationId = organizationId,
        FactorId = factorId,
        VersionNumber = 1,
        Name = name,
        Value = 1m,
        NumeratorUnitCode = "kgCO2e",
        DenominatorUnitCode = "kg",
        Geography = "TW",
        ValidFrom = new DateOnly(2026, 1, 1),
        PublicationStatus = "Published",
        SourceDatasetVersion = "v1",
        LicenseCode = "CC0",
        SourceType = "government-database",
        SourceName = "MOENV",
        SourceReference = "https://example.test/factor",
        DatasetName = "dataset",
        OriginalDocumentName = "factor.csv",
        OriginalDocumentSha256 = sha256,
        Applicability = "global",
        ReviewStatus = "Approved"
    };

    private static async Task<List<Guid>> SeedAsync(Guid organizationId, Guid reviewerId)
    {
        var productId = Guid.NewGuid();
        var productVersionId = Guid.NewGuid();
        var legacyProductVersionId = Guid.NewGuid(); // the oldest inventory's product, named with LIKE wildcards
        await using (var db = Db(organizationId))
        {
            db.Organizations.Add(new OrganizationRecord { Id = organizationId, Name = "Scope fixture" });
            db.Users.Add(new ApplicationUser { Id = reviewerId, UserName = $"scope-{reviewerId:N}" });
            db.Products.Add(new ProductRecord { Id = productId, OrganizationId = organizationId, Name = "Scope" });
            db.ProductVersions.Add(new ProductVersionRecord
            {
                Id = productVersionId,
                OrganizationId = organizationId,
                ProductId = productId,
                VersionNumber = 1,
                NameZhTw = "Scope"
            });
            db.ProductVersions.Add(new ProductVersionRecord
            {
                Id = legacyProductVersionId,
                OrganizationId = organizationId,
                ProductId = productId,
                VersionNumber = 2,
                NameZhTw = "Legacy_% product"
            });
            await db.SaveChangesAsync();
        }

        // Unique per organization: a published global factor with the same source hash hides these.
        var sourceSha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(organizationId.ToByteArray()));
        var factorIds = new List<Guid>();
        for (var batch = 0; batch < FactorCount; batch += 1000)
        {
            await using var db = Db(organizationId);
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            for (var index = batch; index < batch + 1000; index++)
            {
                var id = Guid.NewGuid();
                factorIds.Add(id);
                db.EmissionFactorVersions.Add(Factor(id, organizationId, Guid.NewGuid(),
                    index == 4321 ? "Needle_% factor" : $"Factor {index:D5}", sourceSha256));
            }
            await db.SaveChangesAsync();
        }

        var projectIds = new List<Guid>();
        for (var projectIndex = 0; projectIndex < ProjectCount; projectIndex++)
        {
            await using var db = Db(organizationId);
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            var projectId = Guid.NewGuid();
            projectIds.Add(projectId);
            db.InventoryProjectVersions.Add(new InventoryProjectVersionRecord
            {
                Id = projectId,
                OrganizationId = organizationId,
                ProductVersionId = projectIndex == 0 ? legacyProductVersionId : productVersionId,
                VersionNumber = projectIndex + 1,
                PeriodStart = new DateOnly(2026, 1, 1),
                PeriodEnd = new DateOnly(2026, 12, 31),
                FunctionalUnit = "1 kg product",
                PcrVersion = "none",
                WorkflowStatus = "Draft",
                CreatedAt = DateTimeOffset.UtcNow.AddSeconds(projectIndex)
            });
            for (var index = 0; index < ActivitiesPerProject; index++)
            {
                var activityId = Guid.NewGuid();
                db.ActivityData.Add(new ActivityDataRecord
                {
                    Id = activityId,
                    OrganizationId = organizationId,
                    InventoryProjectVersionId = projectId,
                    LifecycleStage = (int)LifecycleStage.RawMaterial,
                    Name = $"Material {index:D3}",
                    ActivityKind = "Material",
                    RawValue = 1m,
                    RawUnitCode = "kg",
                    CanonicalValue = 1m,
                    CanonicalUnitCode = "kg",
                    AmountFormulaId = ActivityAmountFormula.DirectFormulaId,
                    FormulaInputsJson = "{}",
                    ConversionRuleVersion = "units-p0-v2",
                    PeriodStart = new DateOnly(2026, 1, 1),
                    PeriodEnd = new DateOnly(2026, 12, 31),
                    FactorVersionId = factorIds[(projectIndex * ActivitiesPerProject + index) % factorIds.Count],
                    AllocationFactor = 1m,
                    EvidenceSha256 = new string('b', 64),
                    DataQuality = "measured"
                });
                if (index % 4 == 0)
                {
                    InventoryServices.AddEvidence(db, organizationId, activityId, new string('b', 64));
                }
            }
            await db.SaveChangesAsync();
        }
        return projectIds;
    }

    private static async Task<(T Page, int Queries, double Milliseconds)> LoadAsync<T>(
        Guid organizationId, Guid actorId, Guid projectId, Func<CarbonFootprintDbContext, WorkspaceShell, T> create) where T : WorkspacePageModel
    {
        var counter = new QueryCounter();
        await using var db = new CarbonFootprintDbContext(
            new DbContextOptionsBuilder<CarbonFootprintDbContext>(Options()).AddInterceptors(counter).Options, new Scope(organizationId));
        using var services = new ServiceCollection().AddSingleton(db).AddLogging()
            .AddIdentityCore<ApplicationUser>().AddEntityFrameworkStores<CarbonFootprintDbContext>().Services.BuildServiceProvider();
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actorId.ToString())], "test"))
        };
        var page = create(db, InventoryServices.Shell(db, new AllowAll(), new Scope(organizationId), services.GetRequiredService<UserManager<ApplicationUser>>()));
        page.PageContext = new PageContext { HttpContext = http };
        page.TempData = new TempDataDictionary(http, new NoTempData());
        page.ProjectVersionId = projectId;
        await page.OnGetAsync(default); // warm-up compiles the queries so the measured run is steady-state
        counter.Reset();
        var watch = Stopwatch.StartNew();
        Assert.IsType<PageResult>(await page.OnGetAsync(default));
        watch.Stop();
        return (page, counter.Count, watch.Elapsed.TotalMilliseconds);
    }

    private static DbContextOptions<CarbonFootprintDbContext> Options() => new DbContextOptionsBuilder<CarbonFootprintDbContext>()
        .UseNpgsql(Environment.GetEnvironmentVariable("CARBON_TEST_DB_CONNECTION") ?? throw new InvalidOperationException("Isolated database required"))
        .UseSnakeCaseNamingConvention().Options;
    private static CarbonFootprintDbContext Db(Guid? organizationId) => new(Options(), new Scope(organizationId));
    private sealed record Scope(Guid? Id) : IOrganizationScope { public Guid? OrganizationId => Id; }
    private sealed class AllowAll : IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, IEnumerable<IAuthorizationRequirement> requirements) => Task.FromResult(AuthorizationResult.Success());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName) => Task.FromResult(AuthorizationResult.Success());
    }
    private sealed class NoTempData : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
    private sealed class QueryCounter : DbCommandInterceptor
    {
        public int Count { get; private set; }
        public void Reset() => Count = 0;
        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Count++;
            return result;
        }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Count++;
            return ValueTask.FromResult(result);
        }
    }
}
