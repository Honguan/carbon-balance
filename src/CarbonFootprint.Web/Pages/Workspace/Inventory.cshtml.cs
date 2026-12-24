using CarbonFootprint.Application.Governance;
using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Infrastructure.Persistence;
using CarbonFootprint.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Web.Pages;

/// <summary>Inventory scope, stage applicability and internal review of the selected version.</summary>
public sealed class WorkspaceInventoryModel(WorkspaceShell shell, IInventoryProjects inventories, IInventoryWorkflow workflow)
    : WorkspacePageModel(shell, "inventory")
{
    protected override bool ListsAllProducts => true;

    public bool CanReviewInventory { get; private set; }

    /// <summary>True when the creation form was just submitted and is shown again with its errors.</summary>
    public bool IsCreateFormOpen => HttpMethods.IsPost(Request.Method) && string.Equals(Request.Query["handler"], "CreateInventory", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<PcrVersionRecord> SelectablePcrVersions { get; private set; } = [];

    public IReadOnlyList<LifecycleStageDeclarationRecord> StageDeclarations { get; private set; } = [];

    public IReadOnlyList<UnitRecord> Units { get; private set; } = [];

    public async Task<IActionResult> OnPostCreateInventoryAsync(
        Guid productVersionId,
        DateOnly periodStart,
        DateOnly periodEnd,
        string functionalUnit,
        string declaredUnit,
        string systemBoundary,
        string allocationMethod,
        string allocationReason,
        string exclusions,
        string assumptions,
        string estimationReason,
        Guid pcrVersionId,
        CancellationToken cancellationToken) =>
        await CompleteAsync(await inventories.CreateAsync(Operation(), new InventoryInput(
                productVersionId, periodStart, periodEnd, functionalUnit, declaredUnit, systemBoundary, allocationMethod,
                allocationReason, exclusions, assumptions, estimationReason, pcrVersionId), cancellationToken),
            cancellationToken);

    public async Task<IActionResult> OnPostUpdateDeclarationsAsync(
        Guid inventoryProjectVersionId,
        string? exclusions,
        string? assumptions,
        string? estimationReason,
        uint rowVersion,
        CancellationToken cancellationToken) =>
        await CompleteAsync(await inventories.UpdateDeclarationsAsync(
                Operation(), inventoryProjectVersionId, exclusions, assumptions, estimationReason, rowVersion, cancellationToken),
            cancellationToken, inventoryProjectVersionId);

    public async Task<IActionResult> OnPostSetStageApplicabilityAsync(
        Guid inventoryProjectVersionId,
        StageApplicabilityInput[] stages,
        CancellationToken cancellationToken) =>
        await CompleteAsync(await inventories.SetStageApplicabilityAsync(
            Operation(), inventoryProjectVersionId, stages, cancellationToken), cancellationToken, inventoryProjectVersionId);

    public async Task<IActionResult> OnPostReviewInventoryAsync(
        Guid inventoryProjectVersionId,
        InventoryWorkflowStatus decision,
        string? reviewComment,
        uint rowVersion,
        CancellationToken cancellationToken) =>
        await CompleteAsync(
            await workflow.ReviewAsync(Operation(), inventoryProjectVersionId, decision, reviewComment, rowVersion, cancellationToken),
            cancellationToken, inventoryProjectVersionId);

    protected override async Task LoadSectionAsync(CancellationToken cancellationToken)
    {
        CanReviewInventory = await IsAllowedAsync(OrganizationPermission.ReviewInventory);
        var queries = new WorkspaceQueries(Db);
        SelectablePcrVersions = (await queries.LoadPcrCatalogueAsync(cancellationToken)).Selectable;
        Units = await queries.ListUnitsAsync(projectId: null, cancellationToken);
        if (ProjectVersionId is { } projectId)
        {
            StageDeclarations = await Db.LifecycleStageDeclarations.AsNoTracking()
                .Where(item => item.InventoryProjectVersionId == projectId)
                .OrderBy(item => item.LifecycleStage).ToArrayAsync(cancellationToken);
        }
    }
}
