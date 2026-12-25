using System.Text.RegularExpressions;

namespace CarbonFootprint.Architecture.Tests;

/// <summary>
/// Ratchet for issue #48: domain state transitions live behind application operations, not in Razor handlers.
/// Extracted aggregates must stay at zero; remaining ones may only shrink as they are extracted.
/// </summary>
public sealed class RazorHandlerBoundaryTests
{
    // Inventory submit/review transitions are extracted; keep this at zero.
    private const int RemainingWorkflowStatusAssignments = 0;

    /// <summary>Application operations each workspace page may call. A new feature gets its own page, not a new entry here.</summary>
    private static readonly Dictionary<string, string[]> WorkspacePageOperations = new(StringComparer.Ordinal)
    {
        ["Workspace"] = ["IOrganizationAdministration", "IProductCatalogue"],
        ["Product"] = ["IProductCatalogue"],
        ["Pcr"] = ["IPcrGovernance"],
        ["Inventory"] = ["IInventoryProjects", "IInventoryWorkflow"],
        ["Factors"] = ["IFactorGovernance", "IFactorCatalogueSync"],
        ["Lifecycle"] = ["IActivityData"],
        ["Calculation"] = ["IInventoryCalculation", "IInventoryWorkflow", "IInventoryReadiness", "IInventoryExport"]
    };

    [Fact]
    public void ExtractedGovernanceTransitions_DoNotReappearInRazorPageModels()
    {
        var forbidden = new Regex(
            @"\b(pcr|factor|predecessor|current)\.(PublicationStatus|ReviewStatus|CustomApprovalStatus|WithdrawnAt|PublishedAt|DeprecatedAt|ReviewedAt|ReviewedBy)\s*=(?!=)");

        foreach (var file in PageModelFiles())
        {
            var matches = forbidden.Matches(File.ReadAllText(file));
            Assert.True(matches.Count == 0,
                $"{Path.GetFileName(file)} assigns governance state directly ({matches.FirstOrDefault()?.Value}); use IPcrGovernance/IFactorGovernance.");
        }
    }

    [Fact]
    public void InventoryWorkflowTransitions_OnlyShrinkInRazorPageModels()
    {
        var assignment = new Regex(@"\.WorkflowStatus\s*=(?!=)");
        var count = PageModelFiles().Sum(file => assignment.Matches(File.ReadAllText(file)).Count);

        Assert.True(count <= RemainingWorkflowStatusAssignments,
            $"Razor handlers assign WorkflowStatus {count} times (budget {RemainingWorkflowStatusAssignments}); move transitions into an application operation.");
    }

    [Fact]
    public void WorkspacePages_OwnOnlyTheirFeatureOperations()
    {
        var pages = Path.Combine(RepositoryRoot(), "src/CarbonFootprint.Web/Pages");
        var files = Directory.EnumerateFiles(Path.Combine(pages, "Workspace"), "*.cshtml.cs")
            .Append(Path.Combine(pages, "Workspace.cshtml.cs"))
            .ToDictionary(file => Path.GetFileName(file).Replace(".cshtml.cs", string.Empty, StringComparison.Ordinal), File.ReadAllText);
        var operation = new Regex(@"\bI[A-Z]\w+(?= \w+[,)])");

        Assert.Equal(WorkspacePageOperations.Keys.Order(StringComparer.Ordinal), files.Keys.Order(StringComparer.Ordinal));
        foreach (var (page, source) in files)
        {
            var header = source[source.IndexOf("public sealed class", StringComparison.Ordinal)..source.IndexOf("\n{", StringComparison.Ordinal)];
            Assert.Equal(WorkspacePageOperations[page].Order(StringComparer.Ordinal),
                operation.Matches(header).Select(match => match.Value).Order(StringComparer.Ordinal));
        }
        Assert.DoesNotContain("OnPost", File.ReadAllText(Path.Combine(pages, "WorkspacePageModel.cs")), StringComparison.Ordinal);
    }

    [Fact]
    public void RazorPageModels_NeverWriteToTheDatabase()
    {
        var write = new Regex(@"\bSaveChanges(Async)?\(|\bExecute(Update|Delete|Sql\w*)(Async)?\(|\bnew AuditWriter\(");
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "src/CarbonFootprint.Web/Pages"), "*.cs", SearchOption.AllDirectories))
        {
            var match = write.Match(File.ReadAllText(file));
            Assert.False(match.Success, $"{Path.GetFileName(file)} writes to the database directly ({match.Value}); use an application operation.");
        }
    }

    private static IEnumerable<string> PageModelFiles() =>
        Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "src/CarbonFootprint.Web/Pages"), "*.cshtml.cs", SearchOption.AllDirectories);

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Directory.Packages.props"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root is required.");
    }
}
