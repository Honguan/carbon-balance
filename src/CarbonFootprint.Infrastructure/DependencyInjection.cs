using CarbonFootprint.Application.Calculations;
using CarbonFootprint.Application.Exports;
using CarbonFootprint.Application.Governance;
using CarbonFootprint.Application.Inventories;
using CarbonFootprint.Application.Organizations;
using CarbonFootprint.Application.Products;
using CarbonFootprint.Application.Readiness;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Identity;
using CarbonFootprint.Infrastructure.Evidence;
using CarbonFootprint.Infrastructure.Organizations;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CarbonFootprint.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddCarbonFootprintInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        bool useDevelopmentAuthenticationPolicy = false)
    {
        var connectionString = configuration.GetConnectionString("Database")
            ?? throw new InvalidOperationException("缺少 ConnectionStrings:Database 設定。");
        services.AddDbContext<CarbonFootprintDbContext>((provider, options) =>
            options.UseNpgsql(connectionString).UseSnakeCaseNamingConvention()
                .AddInterceptors(provider.GetServices<Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor>()));
        services.TryAddScoped<IOrganizationScope, UnscopedOrganizationScope>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<ICalculationRunStore, CalculationRunStore>();
        services.AddScoped<IInventorySnapshotReader, InventorySnapshotReader>();
        services.AddScoped<IPcrGovernance, PcrGovernanceService>();
        services.AddScoped<IFactorGovernance, FactorGovernanceService>();
        services.AddScoped<CarbonFootprint.Application.Factors.IFactorCatalogueSettings, FactorCatalogueSettingsService>();
        services.AddScoped<IInventoryReadiness, InventoryReadinessService>();
        services.AddScoped<IInventoryWorkflow, InventoryWorkflowService>();
        services.AddScoped<IInventoryCalculation, InventoryCalculationService>();
        services.AddScoped<IActivityData, ActivityDataService>();
        services.AddScoped<IAllocationPools, AllocationPoolService>();
        services.AddScoped<IFormulaGovernance, FormulaGovernanceService>();
        services.AddScoped<ITransportRoutes, TransportRouteService>();
        services.AddScoped<EvidenceRetentionService>();
        services.AddScoped<IEvidenceRetention>(provider => provider.GetRequiredService<EvidenceRetentionService>());
        services.AddScoped<CarbonFootprint.Application.Imports.IActivityImport, ActivityImportService>();
        services.AddScoped<IEvidenceDocuments, EvidenceDocumentService>();
        services.AddScoped<IOrganizationAdministration, OrganizationAdministrationService>();
        services.AddScoped<IProductCatalogue, ProductCatalogueService>();
        services.AddScoped<IInventoryProjects, InventoryProjectService>();
        services.AddScoped<IInventoryExport, InventoryExportService>();
        services.AddScoped<IRunReports, RunReportService>();
        services.AddScoped<OrganizationOnboardingService>();
        services.AddScoped<OrganizationInvitationService>();
        services.Configure<AdministratorBootstrapOptions>(
            configuration.GetSection(AdministratorBootstrapOptions.SectionName));
        services.AddScoped<SystemAdministratorService>();
        services.Configure<ObjectStorageOptions>(configuration.GetSection(ObjectStorageOptions.SectionName));
        services.Configure<MalwareScannerOptions>(configuration.GetSection(MalwareScannerOptions.SectionName));
        services.AddScoped<ClamAvMalwareScanner>();
        services.AddSingleton<EvidenceUploadGate>();
        services.AddScoped<EvidenceStorageService>();
        services.AddScoped<IEvidenceStore>(provider => provider.GetRequiredService<EvidenceStorageService>());
        services.Configure<MailOptions>(configuration.GetSection(MailOptions.SectionName));
        services.AddSingleton(provider => new SmtpEgressPolicy(
            provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<MailOptions>>().Value,
            useDevelopmentAuthenticationPolicy));
        services.AddScoped<SmtpEmailSender>();
        services.AddScoped<IEmailSender<ApplicationUser>>(provider => provider.GetRequiredService<SmtpEmailSender>());
        services.AddDefaultIdentity<ApplicationUser>(options =>
            {
                options.SignIn.RequireConfirmedAccount = true;
                options.SignIn.RequireConfirmedEmail = true;
                options.User.RequireUniqueEmail = true;
                options.Lockout.MaxFailedAccessAttempts = 8;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
                options.Password.RequiredLength = useDevelopmentAuthenticationPolicy ? 6 : 12;
                options.Password.RequiredUniqueChars = 1;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<CarbonFootprintDbContext>()
            .AddUserManager<SecurityStampUserManager>()
            .AddSignInManager<EverySignInTwoFactorManager>();
        services.AddScoped<IPasswordValidator<ApplicationUser>, CompromisedPasswordValidator>();
        services.AddScoped<IClaimsTransformation, OrganizationClaimsTransformation>();
        services.ConfigureApplicationCookie(options =>
        {
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.Cookie.SecurePolicy = configuration.GetValue<bool>("Security:RequireHttpsCookies")
                ? CookieSecurePolicy.Always
                : CookieSecurePolicy.SameAsRequest;
        });
        return services;
    }
}
