using System.Text.Json;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Domain.Modules.Quality;
using CarbonFootprint.Infrastructure.Persistence;
using CarbonFootprint.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Web.Pages;

/// <summary>
/// Data quality and uncertainty of the latest calculation run, recomputed from its immutable manifest only, so the
/// figures stay reproducible after the activities or scoring rules change.
/// </summary>
[Authorize]
public sealed class QualityModel(CarbonFootprintDbContext db, IAuthorizationService authorization) : PageModel
{
    [BindProperty(SupportsGet = true)] public Guid ProjectVersionId { get; set; }
    public CalculationRunRecord? Run { get; private set; }
    public UncertaintyReport? Report { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!(await authorization.AuthorizeAsync(User, null, new OrganizationPermissionRequirement(OrganizationPermission.ViewInventory))).Succeeded)
            return Forbid();
        if (!await db.InventoryProjectVersions.AnyAsync(item => item.Id == ProjectVersionId, cancellationToken)) return NotFound();
        Run = await db.CalculationRuns.AsNoTracking().Where(item => item.ProjectVersionId == ProjectVersionId)
            .OrderByDescending(item => item.CreatedAt).FirstOrDefaultAsync(cancellationToken);
        if (Run is not null) Report = UncertaintyAnalysis.Analyze(ReadLines(Run.CanonicalInputManifest));
        return Page();
    }

    /// <summary>Activities as frozen in the manifest; older manifests without assessments read as unassessed.</summary>
    internal static IReadOnlyList<(Guid, string, decimal, decimal, decimal, DataQualityAssessment?)> ReadLines(string manifest)
    {
        using var document = JsonDocument.Parse(manifest);
        if (!document.RootElement.TryGetProperty("activities", out var activities)) return [];
        return activities.EnumerateArray().Select(item =>
        {
            DataQualityAssessment? quality = null;
            if (item.TryGetProperty("qualityAssessment", out var q) && q.ValueKind == JsonValueKind.Object)
            {
                decimal? Optional(string name) => q.GetProperty(name).ValueKind == JsonValueKind.Number ? q.GetProperty(name).GetDecimal() : null;
                quality = new DataQualityAssessment(q.GetProperty("reliability").GetInt32(), q.GetProperty("completeness").GetInt32(),
                    q.GetProperty("temporal").GetInt32(), q.GetProperty("geographical").GetInt32(), q.GetProperty("technological").GetInt32(),
                    Enum.Parse<DataCategory>(q.GetProperty("category").GetString()!), Optional("activityUncertainty"), Optional("factorUncertainty"),
                    q.GetProperty("rulesVersion").GetString()!);
            }
            return (item.GetProperty("id").GetGuid(), item.GetProperty("name").GetString() ?? string.Empty, item.GetProperty("canonicalValue").GetDecimal(),
                item.GetProperty("factorValue").GetDecimal(), item.GetProperty("allocationFactor").GetDecimal(), quality);
        }).ToArray();
    }
}
