using CarbonFootprint.Application.Factors;
using CarbonFootprint.Application.Governance;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Infrastructure.Persistence;
using CarbonFootprint.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace CarbonFootprint.Web.Pages;

/// <summary>Emission factor catalogue: drafts, review, publication and official synchronization.</summary>
public sealed class WorkspaceFactorsModel(WorkspaceShell shell, IFactorGovernance governance, IFactorCatalogueSync factorSync)
    : WorkspacePageModel(shell, "factors")
{
    public const int FactorPageSize = WorkspaceQueries.FactorPageSize;

    public bool CanManageFactors { get; private set; }

    public IReadOnlyList<EmissionFactorVersionRecord> Factors { get; private set; } = [];

    public IReadOnlyList<UnitRecord> Units { get; private set; } = [];

    public int FactorTotal { get; private set; }
    public int FactorPageCount { get; private set; } = 1;

    [BindProperty(SupportsGet = true)]
    public int FactorPage { get; set; } = 1;

    [BindProperty(SupportsGet = true)]
    public string? FactorQuery { get; set; }

    public async Task<IActionResult> OnPostCreateFactorAsync(
        string factorName,
        decimal? factorValue,
        string denominatorUnitCode,
        string factorSourceType,
        string factorSourceTypeOther,
        string factorGeography,
        string factorGeographyOther,
        DateOnly? factorValidFrom,
        DateOnly? factorValidTo,
        string sourceDatasetVersion,
        string licenseCode,
        string factorSourceName,
        string factorSourceReference,
        string datasetName,
        string factorOriginalDocumentName,
        string factorApplicability,
        CancellationToken cancellationToken) =>
        await CompleteAsync(await governance.CreateAsync(Operation(), new FactorInput(
                factorName, factorValue, denominatorUnitCode, factorSourceType, factorSourceTypeOther, factorGeography, factorGeographyOther,
                factorValidFrom, factorValidTo, sourceDatasetVersion, licenseCode, factorSourceName, factorSourceReference, datasetName,
                factorOriginalDocumentName, factorApplicability), cancellationToken),
            cancellationToken);

    public async Task<IActionResult> OnPostSyncMoenvFactorsAsync(CancellationToken cancellationToken) =>
        await CompleteAsync(await factorSync.SynchronizeAsync(Operation(), cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostReviewFactorAsync(Guid factorVersionId, uint rowVersion,
        CancellationToken cancellationToken) =>
        await CompleteAsync(await governance.ReviewAsync(Operation(), factorVersionId, rowVersion, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostPublishFactorAsync(Guid factorVersionId, uint rowVersion,
        CancellationToken cancellationToken) =>
        await CompleteAsync(await governance.PublishAsync(Operation(), factorVersionId, rowVersion, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostWithdrawFactorAsync(Guid factorVersionId, uint rowVersion,
        CancellationToken cancellationToken) =>
        await CompleteAsync(await governance.WithdrawAsync(Operation(), factorVersionId, rowVersion, cancellationToken), cancellationToken);

    public async Task<IActionResult> OnPostSupersedeFactorAsync(
        Guid factorVersionId,
        decimal? newFactorValue,
        string newSourceDatasetVersion,
        string newFactorSourceReference,
        string newOriginalDocumentName,
        string newApplicability,
        uint rowVersion,
        CancellationToken cancellationToken) =>
        await CompleteAsync(await governance.SupersedeAsync(Operation(), factorVersionId, new FactorSupersedeInput(
                newFactorValue, newSourceDatasetVersion, newFactorSourceReference, newOriginalDocumentName, newApplicability),
                rowVersion, cancellationToken),
            cancellationToken);

    protected override async Task LoadSectionAsync(CancellationToken cancellationToken)
    {
        CanManageFactors = await IsAllowedAsync(OrganizationPermission.ManageFactors);
        var queries = new WorkspaceQueries(Db);
        var page = await queries.ListFactorsAsync(FactorQuery, FactorPage, cancellationToken);
        (Factors, FactorTotal, FactorPageCount, FactorPage) = (page.Items, page.Total, page.PageCount, page.Page);
        Units = await queries.ListUnitsAsync(ProjectVersionId, cancellationToken);
    }
}
