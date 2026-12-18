using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Evidence;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Persistence;
using CarbonFootprint.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Web.Pages;

[Authorize]
public sealed class ArchiveReportModel : PageModel
{
    private readonly CarbonFootprintDbContext _dbContext;
    private readonly IAuthorizationService _authorizationService;

    public ArchiveReportModel(CarbonFootprintDbContext dbContext, IAuthorizationService authorizationService)
    {
        _dbContext = dbContext;
        _authorizationService = authorizationService;
    }

    public CalculationRunRecord Run { get; private set; } = null!;

    public InventoryProjectVersionRecord Project { get; private set; } = null!;

    public CanonicalManifest.ReportingRules? PcrRule { get; private set; }

    public IReadOnlyList<CalculationLineRecord> Lines { get; private set; } = [];

    public IReadOnlyList<CalculationWarningRecord> Warnings { get; private set; } = [];

    public IReadOnlyDictionary<Guid, string> EvidenceHashes { get; private set; } = new Dictionary<Guid, string>();

    public DateTimeOffset GeneratedAt { get; } = DateTimeOffset.UtcNow;

    public string ApplicationVersion { get; private set; } = "legacy-unavailable";

    public string SourceRevision { get; private set; } = "legacy-unavailable";

    public string ManifestSchemaVersion { get; private set; } = "legacy-unavailable";

    public string ArchiveFormatVersion { get; private set; } = "legacy-unavailable";

    public string DatasetVersions { get; private set; } = string.Empty;

    public async Task<IActionResult> OnGetAsync(Guid runId, CancellationToken cancellationToken)
    {
        var permission = await _authorizationService.AuthorizeAsync(
            User,
            resource: null,
            new OrganizationPermissionRequirement(OrganizationPermission.ViewInventory));
        var mfa = await _authorizationService.AuthorizeAsync(User, resource: null, new MfaEnabledRequirement());
        if (!permission.Succeeded || !mfa.Succeeded)
        {
            return Forbid();
        }

        var run = await _dbContext.CalculationRuns.AsNoTracking().SingleOrDefaultAsync(item => item.Id == runId, cancellationToken);
        if (run is null)
        {
            return NotFound();
        }
        if (!RunExportValidation.TryReadRules(run, out var rules))
        {
            return RunExportValidation.ConflictResult();
        }
        Run = run;
        if (CanonicalManifest.TryReadBuildProvenance(run.CanonicalInputManifest, out var buildProvenance))
        {
            ApplicationVersion = buildProvenance.ApplicationVersion;
            SourceRevision = buildProvenance.SourceRevision;
            ManifestSchemaVersion = buildProvenance.ManifestSchemaVersion;
            ArchiveFormatVersion = buildProvenance.ArchiveFormatVersion;
        }
        Project = await _dbContext.InventoryProjectVersions.AsNoTracking()
            .SingleAsync(item => item.Id == run.ProjectVersionId, cancellationToken);
        PcrRule = rules;
        Lines = await _dbContext.CalculationLineItems.AsNoTracking()
            .Where(item => item.CalculationRunId == run.Id)
            .OrderBy(item => item.LifecycleStage)
            .ThenBy(item => item.ActivityId)
            .ToArrayAsync(cancellationToken);
        Warnings = await _dbContext.CalculationWarnings.AsNoTracking()
            .Where(item => item.CalculationRunId == run.Id)
            .OrderBy(item => item.Code)
            .ToArrayAsync(cancellationToken);
        var references = CanonicalManifest.ReadEvidenceReferences(run.CanonicalInputManifest, run.InputSha256);
        // The run's evidence is the set of documents linked when it was calculated, kept only when it still matches the snapshot hash.
        EvidenceHashes = (await EvidenceIndex.ReadAsync(_dbContext, EvidenceTargetTypes.Activity, references.Keys.ToArray(), cancellationToken,
                run.CreatedAt, references))
            .Where(item => item.MatchesReference == true)
            .GroupBy(item => item.TargetId)
            .ToDictionary(group => group.Key, group => string.Join(";", group.Select(item => item.Sha256)));
        var factorIds = Lines.Select(item => item.FactorVersionId).Distinct().ToArray();
        DatasetVersions = string.Join(", ", await _dbContext.EmissionFactorVersions.AsNoTracking()
            .Where(item => factorIds.Contains(item.Id))
            .Select(item => item.SourceDatasetVersion)
            .Distinct()
            .OrderBy(item => item)
            .ToArrayAsync(cancellationToken));
        return Page();
    }
}
