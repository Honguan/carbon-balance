using CarbonFootprint.Application.Governance;
using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Domain.Modules.Standards;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Persistence;
using CarbonFootprint.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Web.Pages;

/// <summary>PCR drafts, review, publication and impact.</summary>
public sealed class WorkspacePcrModel(WorkspaceShell shell, IPcrGovernance governance) : WorkspacePageModel(shell, "pcr")
{
    private const int MaxAffectedProjects = 500;

    public bool CanManageFactors { get; private set; }

    /// <summary>True when the creation form was just submitted and is shown again with its errors.</summary>
    public bool IsCreateFormOpen => HttpMethods.IsPost(Request.Method) && string.Equals(Request.Query["handler"], "CreatePcr", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<PcrVersionRecord> PcrVersions { get; private set; } = [];

    public IReadOnlyList<PcrStageRuleRecord> PcrStageRules { get; private set; } = [];

    public IReadOnlyDictionary<Guid, int> PcrAffectedProjectCounts { get; private set; } =
        new Dictionary<Guid, int>();

    public IReadOnlyDictionary<Guid, IReadOnlyList<InventoryProjectVersionRecord>> PcrAffectedProjects { get; private set; } =
        new Dictionary<Guid, IReadOnlyList<InventoryProjectVersionRecord>>();

    public IReadOnlyList<UnitRecord> Units { get; private set; } = [];

    public PcrImpactReason PcrImpact(PcrVersionRecord pcr, InventoryProjectVersionRecord project) =>
        PcrImpactAnalysis.Classify(
            // Raw status: a withdrawn version stays withdrawn even when its source file is no longer verified.
            PcrRuleSetMapper.ToRuleSet(pcr, PcrStageRules.Where(rule => rule.PcrVersionId == pcr.Id)) with { PublicationStatus = Enum.Parse<PcrPublicationStatus>(pcr.PublicationStatus) },
            project.PeriodEnd);

    public async Task<IActionResult> OnPostCreatePcrAsync(
        string registrationNumber,
        int versionNumber,
        string title,
        DateOnly? approvalDate,
        DateOnly? validFrom,
        DateOnly? validTo,
        string sourceReference,
        string standardCode,
        string cccClassification,
        string pcrApplicability,
        string ruleRequirements,
        string productCategoryPatterns,
        string functionalUnitPattern,
        string declaredUnitCode,
        string systemBoundaryCode,
        string permittedAllocationMethods,
        decimal cutoffThresholdPercent,
        string formulaRuleSetVersion,
        int roundingDecimalPlaces,
        string reportingRequirements,
        bool isCustomRule,
        string customRuleJustification,
        IFormFile originalDocument,
        string rawMaterialRequirement,
        string[] rawMaterialKinds,
        string[] rawMaterialRequiredFields,
        string manufacturingRequirement,
        string[] manufacturingKinds,
        string[] manufacturingRequiredFields,
        string distributionRequirement,
        string[] distributionKinds,
        string[] distributionRequiredFields,
        string useRequirement,
        string[] useKinds,
        string[] useRequiredFields,
        string endOfLifeRequirement,
        string[] endOfLifeKinds,
        string[] endOfLifeRequiredFields,
        CancellationToken cancellationToken)
    {
        await using var content = originalDocument is { Length: > 0 } ? originalDocument.OpenReadStream() : null;
        var input = new PcrInput(registrationNumber, versionNumber, title, approvalDate, validFrom, validTo, sourceReference, standardCode,
            cccClassification, pcrApplicability, ruleRequirements, productCategoryPatterns, functionalUnitPattern, declaredUnitCode,
            systemBoundaryCode, permittedAllocationMethods, cutoffThresholdPercent, formulaRuleSetVersion, roundingDecimalPlaces,
            reportingRequirements, isCustomRule, customRuleJustification,
            [
                new PcrStageInput(LifecycleStage.RawMaterial, rawMaterialRequirement, string.Join(',', rawMaterialKinds), string.Join(',', rawMaterialRequiredFields)),
                new PcrStageInput(LifecycleStage.Manufacturing, manufacturingRequirement, string.Join(',', manufacturingKinds), string.Join(',', manufacturingRequiredFields)),
                new PcrStageInput(LifecycleStage.Distribution, distributionRequirement, string.Join(',', distributionKinds), string.Join(',', distributionRequiredFields)),
                new PcrStageInput(LifecycleStage.Use, useRequirement, string.Join(',', useKinds), string.Join(',', useRequiredFields)),
                new PcrStageInput(LifecycleStage.EndOfLife, endOfLifeRequirement, string.Join(',', endOfLifeKinds), string.Join(',', endOfLifeRequiredFields))
            ]);
        var document = new EvidenceUpload(content, originalDocument?.Length ?? 0, originalDocument?.FileName ?? string.Empty,
            originalDocument?.ContentType ?? string.Empty);
        return await CompleteAsync(await governance.CreateAsync(Operation(), input, document, cancellationToken), cancellationToken);
    }

    public async Task<IActionResult> OnPostReviewPcrAsync(Guid pcrVersionId, uint rowVersion,
        CancellationToken cancellationToken) =>
        await CompleteAsync(await governance.ReviewAsync(Operation(), pcrVersionId, rowVersion, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostRejectPcrAsync(Guid pcrVersionId, uint rowVersion,
        CancellationToken cancellationToken) =>
        await CompleteAsync(await governance.RejectAsync(Operation(), pcrVersionId, rowVersion, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostPublishPcrAsync(Guid pcrVersionId, uint rowVersion,
        CancellationToken cancellationToken) =>
        await CompleteAsync(await governance.PublishAsync(Operation(), pcrVersionId, rowVersion, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostWithdrawPcrAsync(Guid pcrVersionId, uint rowVersion,
        CancellationToken cancellationToken) =>
        await CompleteAsync(await governance.WithdrawAsync(Operation(), pcrVersionId, rowVersion, cancellationToken), cancellationToken);

    protected override async Task LoadSectionAsync(CancellationToken cancellationToken)
    {
        CanManageFactors = await IsAllowedAsync(OrganizationPermission.ManageFactors);
        var queries = new WorkspaceQueries(Db);
        var catalogue = await queries.LoadPcrCatalogueAsync(cancellationToken);
        PcrVersions = catalogue.Versions;
        PcrStageRules = catalogue.StageRules;
        Units = await queries.ListUnitsAsync(projectId: null, cancellationToken);
        PcrAffectedProjectCounts = await Db.InventoryProjectVersions.AsNoTracking()
            .Where(item => item.PcrVersionId != null)
            .GroupBy(item => item.PcrVersionId!.Value)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.Key, group => group.Count, cancellationToken);
        PcrAffectedProjects = (await Db.InventoryProjectVersions.AsNoTracking()
                .Where(item => item.PcrVersionId != null)
                .OrderBy(item => item.PeriodEnd).ThenBy(item => item.Id)
                .Take(MaxAffectedProjects)
                .ToArrayAsync(cancellationToken))
            .GroupBy(item => item.PcrVersionId!.Value)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<InventoryProjectVersionRecord>)group.ToArray());
    }
}
