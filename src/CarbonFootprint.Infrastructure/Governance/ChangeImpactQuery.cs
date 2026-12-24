using CarbonFootprint.Domain.Modules.Evidence;
using CarbonFootprint.Domain.Modules.Factors;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Standards;
using CarbonFootprint.Domain.Modules.Units;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Infrastructure.Governance;

/// <summary>Why an inventory version's latest calculation may no longer be valid.</summary>
public enum ChangeImpactReason
{
    FactorWithdrawn,
    FactorSuperseded,
    PcrWithdrawn,
    PcrSuperseded,
    PcrExpired,
    FormulaChanged,
    UnitCatalogueChanged,
    EvidenceInvalid
}

public sealed record ChangeImpactRow(
    Guid ProjectVersionId, string ProductName, int InventoryVersion, string WorkflowStatus, Guid? LatestRunId,
    ChangeImpactReason Reason, string Subject, string Detail);

/// <summary>
/// Lists inventory versions affected by governed changes. Read-only; terminal versions (superseded, expired, revoked) are
/// left out because they can no longer be relied on anyway. <c>projectVersionId</c> limits the list to one inventory version.
/// </summary>
public static class ChangeImpactQuery
{
    private static readonly string[] Terminal =
    [
        nameof(InventoryWorkflowStatus.Superseded), nameof(InventoryWorkflowStatus.Expired), nameof(InventoryWorkflowStatus.Revoked)
    ];

    public static async Task<IReadOnlyList<ChangeImpactRow>> ListAsync(
        CarbonFootprintDbContext db, CancellationToken cancellationToken, Guid? projectVersionId = null)
    {
        var projects = await (from project in db.InventoryProjectVersions.AsNoTracking()
                              join product in db.ProductVersions.AsNoTracking() on project.ProductVersionId equals product.Id
                              where !Terminal.Contains(project.WorkflowStatus) && (projectVersionId == null || project.Id == projectVersionId)
                              select new { Project = project, product.NameZhTw }).ToArrayAsync(cancellationToken);
        var projectIds = projects.Select(item => item.Project.Id).ToArray();
        var latestRuns = (await db.CalculationRuns.AsNoTracking().Where(item => projectIds.Contains(item.ProjectVersionId))
                .Select(item => new { item.Id, item.ProjectVersionId, item.CreatedAt, item.RuleSetVersion, item.UnitCatalogueVersion })
                .ToArrayAsync(cancellationToken))
            .GroupBy(item => item.ProjectVersionId).ToDictionary(group => group.Key, group => group.MaxBy(item => item.CreatedAt)!);
        var activities = await db.ActivityData.AsNoTracking()
            .Where(item => projectIds.Contains(item.InventoryProjectVersionId) && item.RetiredAt == null)
            .Select(item => new { item.Id, item.InventoryProjectVersionId, item.Name, item.FactorVersionId, item.EvidenceSha256 })
            .ToArrayAsync(cancellationToken);
        var activitiesByProject = activities.ToLookup(item => item.InventoryProjectVersionId);
        var factorIds = activities.Select(item => item.FactorVersionId).Distinct().ToArray();
        var factors = await db.EmissionFactorVersions.AsNoTracking().Where(item => factorIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        var published = FactorPublicationStatus.Published.ToString();
        var successors = (await db.EmissionFactorVersions.AsNoTracking()
            .Where(item => item.SupersedesVersionId != null && factorIds.Contains(item.SupersedesVersionId.Value) && item.PublicationStatus == published)
            .Select(item => new { Superseded = item.SupersedesVersionId!.Value, item.Id, item.VersionNumber })
            .ToArrayAsync(cancellationToken)).ToLookup(item => item.Superseded);
        var pcrIds = projects.Where(item => item.Project.PcrVersionId != null).Select(item => item.Project.PcrVersionId!.Value).Distinct().ToArray();
        var pcrs = await db.PcrVersions.AsNoTracking().Where(item => pcrIds.Contains(item.Id)).ToDictionaryAsync(item => item.Id, cancellationToken);
        var stageRules = (await db.PcrStageRules.AsNoTracking().Where(item => pcrIds.Contains(item.PcrVersionId)).ToArrayAsync(cancellationToken))
            .ToLookup(item => item.PcrVersionId);
        var activityIds = activities.Select(item => item.Id).ToArray();
        var evidence = await (from link in db.EvidenceLinks.AsNoTracking()
                              join version in db.EvidenceDocumentVersions.AsNoTracking() on link.DocumentVersionId equals version.Id
                              where link.TargetType == EvidenceTargetTypes.Activity && link.RemovedAt == null && activityIds.Contains(link.TargetId)
                              select new { link.TargetId, version.Sha256, version.ScanStatus, version.OriginalFileName }).ToArrayAsync(cancellationToken);
        var evidenceByActivity = evidence.ToLookup(item => item.TargetId);

        var rows = new List<ChangeImpactRow>();
        foreach (var (project, productName) in projects.Select(item => (item.Project, item.NameZhTw)))
        {
            var run = latestRuns.GetValueOrDefault(project.Id);
            void Add(ChangeImpactReason reason, string subject, string detail) =>
                rows.Add(new(project.Id, productName, project.VersionNumber, project.WorkflowStatus, run?.Id, reason, subject, detail));

            foreach (var group in activitiesByProject[project.Id].GroupBy(item => item.FactorVersionId))
            {
                if (!factors.TryGetValue(group.Key, out var factor)) continue;
                var subject = $"{factor.Name} 第 {factor.VersionNumber} 版";
                if (factor.PublicationStatus == FactorPublicationStatus.Withdrawn.ToString())
                    Add(ChangeImpactReason.FactorWithdrawn, subject, $"{group.Count()} 筆活動使用已撤回係數");
                foreach (var successor in successors[group.Key])
                    Add(ChangeImpactReason.FactorSuperseded, subject, $"已由第 {successor.VersionNumber} 版取代；{group.Count()} 筆活動受影響");
            }

            if (project.PcrVersionId is { } pcrId && pcrs.TryGetValue(pcrId, out var pcr))
            {
                var ruleSet = PcrRuleSetMapper.ToRuleSet(pcr, stageRules[pcrId])
                    with
                { PublicationStatus = Enum.Parse<PcrPublicationStatus>(pcr.PublicationStatus) };
                var subject = $"{pcr.RegistrationNumber} 第 {pcr.VersionNumber} 版";
                switch (PcrImpactAnalysis.Classify(ruleSet, project.PeriodEnd))
                {
                    case PcrImpactReason.Withdrawn: Add(ChangeImpactReason.PcrWithdrawn, subject, "PCR 已撤回"); break;
                    case PcrImpactReason.Superseded: Add(ChangeImpactReason.PcrSuperseded, subject, "PCR 已有新版取代"); break;
                    case PcrImpactReason.Expired: Add(ChangeImpactReason.PcrExpired, subject, $"PCR 於 {pcr.ValidTo:yyyy-MM-dd} 到期，早於盤查迄日"); break;
                }
                if (run is not null && run.RuleSetVersion != pcr.FormulaRuleSetVersion)
                    Add(ChangeImpactReason.FormulaChanged, subject, $"計算使用公式規則 {run.RuleSetVersion}，目前 PCR 要求 {pcr.FormulaRuleSetVersion}");
            }

            if (run is not null && run.UnitCatalogueVersion != UnitCatalogue.CurrentVersion)
                Add(ChangeImpactReason.UnitCatalogueChanged, run.UnitCatalogueVersion, $"計算使用單位目錄 {run.UnitCatalogueVersion}，目前版本為 {UnitCatalogue.CurrentVersion}");

            foreach (var activity in activitiesByProject[project.Id])
            {
                var linked = evidenceByActivity[activity.Id].ToArray();
                var unclean = linked.Where(item => item.ScanStatus != MalwareScanStatus.Clean.ToString()).Select(item => item.OriginalFileName).ToArray();
                if (unclean.Length > 0)
                    Add(ChangeImpactReason.EvidenceInvalid, activity.Name, $"佐證未通過掃描：{string.Join("、", unclean)}");
                else if (linked.Length > 0 && EvidenceSetDigest.Compute(linked.Select(item => item.Sha256)) != activity.EvidenceSha256)
                    Add(ChangeImpactReason.EvidenceInvalid, activity.Name, "連結佐證與活動記錄的雜湊不一致");
            }
        }
        return rows.OrderBy(item => item.ProductName, StringComparer.Ordinal).ThenBy(item => item.InventoryVersion)
            .ThenBy(item => item.Reason).ThenBy(item => item.Subject, StringComparer.Ordinal).ToArray();
    }
}
