using CarbonFootprint.Application.Products;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Web.Pages;

/// <summary>Product versions of the organization.</summary>
public sealed class WorkspaceProductModel(WorkspaceShell shell, IProductCatalogue products) : WorkspacePageModel(shell, "product")
{
    protected override bool ListsAllProducts => true;

    public IReadOnlyList<FacilityRecord> Facilities { get; private set; } = [];

    public async Task<IActionResult> OnPostCreateProductAsync(
        string productName,
        string categoryCode,
        Guid facilityId,
        CancellationToken cancellationToken) =>
        await CompleteAsync(await products.CreateProductAsync(Operation(), productName, categoryCode, facilityId, cancellationToken), cancellationToken);

    protected override async Task LoadSectionAsync(CancellationToken cancellationToken) =>
        Facilities = await Db.Facilities.AsNoTracking().OrderBy(item => item.Code).ToArrayAsync(cancellationToken);
}
