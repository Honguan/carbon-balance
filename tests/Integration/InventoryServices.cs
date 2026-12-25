using CarbonFootprint.Application.Calculations;
using CarbonFootprint.Application.Exports;
using CarbonFootprint.Application.Governance;
using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Application.Organizations;
using CarbonFootprint.Application.Products;
using CarbonFootprint.Infrastructure.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using CarbonFootprint.Application.Readiness;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Persistence;
using CarbonFootprint.Web.Pages;
using CarbonFootprint.Web.Security;
using Microsoft.AspNetCore.Authorization;

namespace CarbonFootprint.Integration.Tests;

/// <summary>Real inventory services over the test database, so page-level tests exercise the same code as production.</summary>
internal static class InventoryServices
{
    public static WorkspaceShell Shell(CarbonFootprintDbContext db, IAuthorizationService authorization, IOrganizationScope scope,
        UserManager<ApplicationUser> users) => new(db, scope, users, authorization);

    public static IInventoryReadiness Readiness(CarbonFootprintDbContext db) =>
        new InventoryReadinessService(db, new InventorySnapshotReader(db));

    public static IInventoryWorkflow Workflow(CarbonFootprintDbContext db, IAuthorizationService authorization, IOrganizationScope scope) =>
        new InventoryWorkflowService(db, new OperationAuthorizer(authorization), scope, Readiness(db));

    // Evidence storage is left out: page-level tests that upload evidence build their own service.
    public static IActivityData Activities(CarbonFootprintDbContext db, IAuthorizationService authorization, IOrganizationScope scope) =>
        new ActivityDataService(db, new OperationAuthorizer(authorization), scope, null!);

    /// <summary>Seeds one clean evidence document, its first version and a link to the given record.</summary>
    public static EvidenceDocumentVersionRecord AddEvidence(
        CarbonFootprintDbContext db, Guid organizationId, Guid targetId, string sha256, string fileName = "evidence.pdf",
        string targetType = "Activity", string scanStatus = "Clean", string category = "Other")
    {
        var now = DateTimeOffset.UtcNow;
        var document = new EvidenceDocumentRecord { Id = Guid.NewGuid(), OrganizationId = organizationId, Title = fileName, Category = category, CreatedAt = now };
        var version = new EvidenceDocumentVersionRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            DocumentId = document.Id,
            VersionNumber = 1,
            ObjectKey = $"test/{Guid.NewGuid():N}",
            OriginalFileName = fileName,
            ContentType = "application/pdf",
            SizeBytes = 1,
            Sha256 = sha256,
            ScanStatus = scanStatus,
            ScanEngine = "ClamAV",
            ScanEngineVersion = "fixture",
            UploadedAt = now
        };
        db.EvidenceDocuments.Add(document);
        db.EvidenceDocumentVersions.Add(version);
        db.EvidenceLinks.Add(new EvidenceLinkRecord
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            DocumentVersionId = version.Id,
            TargetType = targetType,
            TargetId = targetId,
            CreatedAt = now
        });
        return version;
    }

    // Invitations are not exercised through page-level tests; pass a real sender only where SMTP handlers run.
    public static IOrganizationAdministration Organization(CarbonFootprintDbContext db, IAuthorizationService authorization,
        IOrganizationScope scope, SmtpEmailSender emailSender, UserManager<ApplicationUser> userManager) =>
        new OrganizationAdministrationService(db, new OperationAuthorizer(authorization), scope, null!, emailSender, userManager,
            new EphemeralDataProtectionProvider());

    public static IProductCatalogue Products(CarbonFootprintDbContext db, IAuthorizationService authorization, IOrganizationScope scope) =>
        new ProductCatalogueService(db, new OperationAuthorizer(authorization), scope);

    public static IInventoryProjects Inventories(CarbonFootprintDbContext db, IAuthorizationService authorization, IOrganizationScope scope) =>
        new InventoryProjectService(db, new OperationAuthorizer(authorization), scope);

    public static IInventoryExport Export(CarbonFootprintDbContext db, IAuthorizationService authorization,
        IInventorySnapshotReader reader, CalculationBuildProvenance provenance) =>
        new InventoryExportService(db, new OperationAuthorizer(authorization), reader, provenance, Readiness(db));

    public static IRunReports Reports(CarbonFootprintDbContext db, IAuthorizationService authorization, IOrganizationScope scope) =>
        new RunReportService(db, new OperationAuthorizer(authorization), scope);
}
