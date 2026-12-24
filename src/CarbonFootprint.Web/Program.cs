using System.Globalization;
using System.Threading.RateLimiting;
using CarbonFootprint.Application.Calculations;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Infrastructure;
using CarbonFootprint.Infrastructure.Evidence;
using CarbonFootprint.Infrastructure.Governance;
using CarbonFootprint.Infrastructure.Identity;
using CarbonFootprint.Infrastructure.Persistence;
using CarbonFootprint.Web.Api;
using CarbonFootprint.Web.Security;
using CarbonFootprint.Web.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);

// 10 MiB file limit plus multipart framing; the deadline covers the whole request including scan and storage.
const long MultipartRequestLimitBytes = 12 * 1024 * 1024;
var MultipartRequestDeadline = TimeSpan.FromSeconds(90);
// Full-size activity imports validate up to 10,000 rows in one request.
var ImportRequestDeadline = TimeSpan.FromMinutes(5);
var buildProvenance = ApplicationBuildProvenance.Resolve(
    typeof(Program).Assembly,
    builder.Environment.IsDevelopment());
if (args.Contains("--build-provenance", StringComparer.Ordinal))
{
    Console.WriteLine(buildProvenance.SourceRevision);
    return;
}
DeploymentSecurity.Validate(builder.Configuration, builder.Environment.EnvironmentName);

var administratorBootstrapToken = builder.Configuration[$"{AdministratorBootstrapOptions.SectionName}:Token"];
if (!builder.Environment.IsDevelopment()
    && !AdministratorBootstrapOptions.IsValidProductionToken(administratorBootstrapToken))
{
    throw new InvalidOperationException(
        "正式環境必須設定 32 至 128 個字元的 AdministratorBootstrap:Token。");
}

builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(buildProvenance);
var authenticationSessionSettings = AuthenticationSessionSettings.Create(
    builder.Configuration,
    builder.Environment.IsDevelopment());
builder.Services.AddSingleton(authenticationSessionSettings);
builder.Services.Configure<SecurityStampValidatorOptions>(options =>
    options.ValidationInterval = authenticationSessionSettings.SecurityStampValidationInterval);
var mfaFreshness = builder.Configuration.GetValue<TimeSpan?>("Security:MfaFreshness")
    ?? MfaAuthentication.DefaultFreshness;
if (mfaFreshness <= TimeSpan.Zero)
{
    throw new InvalidOperationException("Security:MfaFreshness 必須大於零。");
}
builder.Services.AddSingleton(new MfaAuthenticationSettings(mfaFreshness));
builder.Services.AddScoped<IOrganizationScope, HttpOrganizationScope>();
builder.Services.AddScoped<CarbonFootprint.Web.Pages.WorkspaceShell>();
builder.Services.AddCarbonFootprintInfrastructure(
    builder.Configuration,
    useDevelopmentAuthenticationPolicy: builder.Environment.IsDevelopment());
builder.Services.ConfigureApplicationCookie(options =>
{
    options.ExpireTimeSpan = authenticationSessionSettings.IdleTimeout;
    options.SlidingExpiration = true;
    var previousOnSigningIn = options.Events.OnSigningIn;
    var previousOnValidatePrincipal = options.Events.OnValidatePrincipal;
    options.Events.OnSigningIn = async context =>
    {
        await previousOnSigningIn(context);
        var authenticatedAt = context.HttpContext.RequestServices.GetRequiredService<TimeProvider>()
            .GetUtcNow()
            .ToUnixTimeSeconds()
            .ToString(CultureInfo.InvariantCulture);
        context.Properties.Items.TryAdd(AuthenticationSession.StartedAtProperty, authenticatedAt);
        if (context.Principal?.HasClaim(claim => claim.Type == "amr" && claim.Value is "pwd" or "mfa") == true)
        {
            context.Properties.Items.TryAdd(MfaAuthentication.AuthenticatedAtProperty, authenticatedAt);
            if (context.Principal.HasClaim("amr", "mfa"))
            {
                context.Properties.Items.TryAdd(
                    MfaAuthentication.VerifiedAtProperty,
                    authenticatedAt);
            }
        }
    };
    options.Events.OnValidatePrincipal = async context =>
    {
        var authenticationMethod = context.Principal?.FindFirst("amr")?.Value;
        await previousOnValidatePrincipal(context);
        AuthenticationSession.PreserveAuthenticationMethod(context.Principal, authenticationMethod);
        if (context.Principal is not null
            && !AuthenticationSession.IsWithinAbsoluteLifetime(
                context.Properties,
                context.HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow(),
                authenticationSessionSettings.AbsoluteLifetime))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
        }
    };
});
var trustedProxyAddresses = TrustedProxyConfiguration.Parse(builder.Configuration);
builder.Services.Configure<ForwardedHeadersOptions>(options =>
    TrustedProxyConfiguration.Configure(options, trustedProxyAddresses));
builder.Services.AddSingleton<CalculationEngine>();
builder.Services.AddScoped<CalculateInventoryHandler>();
builder.Services.Configure<MoenvFactorSourceOptions>(
    builder.Configuration.GetSection(MoenvFactorSourceOptions.SectionName));
builder.Services.AddHttpClient<IMoenvFactorSource, MoenvFactorClient>(client =>
    client.Timeout = TimeSpan.FromSeconds(60));
builder.Services.AddScoped<MoenvFactorSynchronizationService>();
builder.Services.AddScoped<CarbonFootprint.Application.Factors.IFactorCatalogueSync, MoenvFactorSyncOperation>();
builder.Services.AddScoped<IAuthorizationHandler, OrganizationPermissionHandler>();
builder.Services.AddScoped<CarbonFootprint.Application.Operations.IOperationAuthorizer, OperationAuthorizer>();
builder.Services.AddScoped<IAuthorizationHandler, MfaEnabledHandler>();
builder.Services.AddScoped<RefreshAuthenticatorSessionFilter>();
builder.Services.AddScoped<AccountDeletionFilter>();
builder.Services.AddScoped<IdentityErrorDescriber, ZhTwIdentityErrorDescriber>();
builder.Services.AddRazorPages(options =>
{
    options.Conventions.AddAreaPageApplicationModelConvention(
        "Identity", "/Account/Manage/EnableAuthenticator",
        model => model.Filters.Add(new ServiceFilterAttribute(typeof(RefreshAuthenticatorSessionFilter))));
    options.Conventions.AddAreaPageApplicationModelConvention(
        "Identity", "/Account/Manage/DeletePersonalData",
        model => model.Filters.Add(new ServiceFilterAttribute(typeof(AccountDeletionFilter))));
    options.Conventions.AddAreaFolderApplicationModelConvention(
        "Identity", "/Account",
        model => model.Filters.Add(new IdentityTextPageFilter()));
});
builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(allowIntegerValues: false));
    options.SerializerOptions.RespectNullableAnnotations = true;
    options.SerializerOptions.RespectRequiredConstructorParameters = true;
});
var dataProtectionPath = builder.Configuration["DataProtection:KeyPath"];
if (!string.IsNullOrWhiteSpace(dataProtectionPath))
{
    builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(dataProtectionPath));
}
else if (!builder.Environment.IsDevelopment())
{
    throw new InvalidOperationException(
        "正式環境必須設定 DataProtection:KeyPath，才能持久化組織 SMTP 密碼的加密金鑰。");
}
var readinessTimeout = TimeSpan.FromSeconds(3);
builder.Services.AddSingleton<KeyRingReadinessCheck>();
builder.Services.AddHealthChecks()
    .AddDbContextCheck<CarbonFootprintDbContext>("postgresql", tags: ["ready"])
    .AddCheck<ObjectStorageReadinessCheck>("object-storage", tags: ["ready"], timeout: readinessTimeout)
    .AddCheck<MalwareScannerReadinessCheck>("malware-scanner", tags: ["ready"], timeout: readinessTimeout)
    .AddCheck<KeyRingReadinessCheck>("keyring", tags: ["ready"], timeout: readinessTimeout);
builder.Services.Configure<Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckServiceOptions>(options =>
    options.Registrations.Single(check => check.Name == "postgresql").Timeout = readinessTimeout);
var rateLimitPermitCount = builder.Configuration.GetValue("RateLimiting:PermitLimit", 120);
if (rateLimitPermitCount <= 0)
{
    throw new InvalidOperationException("RateLimiting:PermitLimit 必須大於零。");
}
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = (rejected, _) =>
    {
        if (rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var delay))
            rejected.HttpContext.Response.Headers.RetryAfter = Math.Ceiling(delay.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return ValueTask.CompletedTask;
    };
    var globalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = rateLimitPermitCount,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
    var authenticationLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
    {
        var rule = HttpMethods.IsPost(context.Request.Method)
            ? AuthenticationRateLimits.FindRule(context.Request.Path)
            : null;
        if (rule is null)
        {
            return RateLimitPartition.GetNoLimiter("unrestricted");
        }

        var clientAddress = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(
            $"{rule.Name}:{clientAddress}",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = rule.PermitLimit,
                Window = rule.Window,
                QueueLimit = 0
            });
    });
    options.GlobalLimiter = PartitionedRateLimiter.CreateChained(globalLimiter, authenticationLimiter);
});
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor, WorkspaceQueryTelemetry>();
builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource.AddService("carbon-footprint-web"))
    .WithTracing(tracing =>
    {
        tracing.AddAspNetCoreInstrumentation();
        tracing.AddHttpClientInstrumentation();
        if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            tracing.AddOtlpExporter();
        }
    })
    .WithMetrics(metrics =>
    {
        metrics.AddAspNetCoreInstrumentation();
        metrics.AddHttpClientInstrumentation();
        metrics.AddRuntimeInstrumentation();
        metrics.AddMeter(WorkspaceQueryTelemetry.MeterName);
        if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            metrics.AddOtlpExporter();
        }
    });

var cleanOrphanEvidence = args.Contains(OrphanEvidenceCleanup.Command, StringComparer.Ordinal);
if (cleanOrphanEvidence)
{
    builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);
}

var app = builder.Build();

if (cleanOrphanEvidence)
{
    if (!OrphanEvidenceCleanup.TryParse(args, out var delete, out var minimumAge))
    {
        Console.Error.WriteLine(OrphanEvidenceCleanup.Usage);
        Environment.ExitCode = 1;
        return;
    }

    await using var scope = app.Services.CreateAsyncScope();
    try
    {
        using var catalogue = new S3EvidenceObjectCatalogue(builder.Configuration);
        await new OrphanEvidenceCleanup(
            scope.ServiceProvider.GetRequiredService<CarbonFootprintDbContext>(), catalogue, TimeProvider.System, Console.Out)
            .RunAsync(delete, minimumAge, CancellationToken.None);
    }
    catch (Exception exception)
    {
        var reason = exception switch
        {
            OrphanEvidenceCleanupException => exception.Message,
            HttpRequestException { StatusCode: { } status } => $"物件儲存回應 HTTP {(int)status}",
            _ => exception.GetType().Name
        };
        Console.Error.WriteLine($"孤立物件清理中止，未繼續刪除：{reason}");
        Environment.ExitCode = 1;
    }
    return;
}

if (args.Contains("--repair-canonical-manifests", StringComparer.Ordinal))
{
    await using var scope = app.Services.CreateAsyncScope();
    var dbContext = scope.ServiceProvider.GetRequiredService<CarbonFootprintDbContext>();
    var repaired = await CanonicalManifestRepair.RepairAsync(dbContext, CancellationToken.None);
    app.Logger.LogInformation("Restored original canonical bytes for {Count} calculation manifests; original hashes preserved.", repaired);
    return;
}

if (args.Contains("--migrate", StringComparer.Ordinal))
{
    await using var scope = app.Services.CreateAsyncScope();
    var dbContext = scope.ServiceProvider.GetRequiredService<CarbonFootprintDbContext>();
    await dbContext.Database.MigrateAsync();

    var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
    foreach (var roleName in SystemRoles.All)
    {
        if (!await roleManager.RoleExistsAsync(roleName))
        {
            var roleResult = await roleManager.CreateAsync(new IdentityRole<Guid>(roleName));
            if (!roleResult.Succeeded)
            {
                var errors = string.Join(", ", roleResult.Errors.Select(error => error.Description));
                throw new InvalidOperationException($"無法建立系統角色 {roleName}: {errors}");
            }
        }
    }

    return;
}

if (args.Contains("--sync-factors", StringComparer.Ordinal))
{
    var moenvOptions = builder.Configuration
        .GetSection(MoenvFactorSourceOptions.SectionName)
        .Get<MoenvFactorSourceOptions>() ?? new MoenvFactorSourceOptions();
    if (args.Contains("--deployment", StringComparer.Ordinal) && !moenvOptions.ImportOnDeployment)
    {
        app.Logger.LogInformation("Deployment factor synchronization is disabled; database migration is unaffected.");
        return;
    }
    await using var scope = app.Services.CreateAsyncScope();
    try
    {
        var synchronizationService = scope.ServiceProvider
            .GetRequiredService<MoenvFactorSynchronizationService>();
        var result = await synchronizationService.SynchronizeExistingOrganizationsAsync(
            $"deployment-{Guid.NewGuid():N}",
            CancellationToken.None);
        app.Logger.LogInformation(
            "Deployment MOENV factor import completed for {OrganizationCount} organizations: {CreatedCount} global versions created, {WithdrawnCount} removed source records withdrawn, {UnchangedCount} unchanged, {SkippedCount} skipped.",
            result.OrganizationCount,
            result.CreatedCount,
            result.WithdrawnCount,
            result.UnchangedCount,
            result.SkippedCount);
    }
    catch (Exception exception)
    {
        app.Logger.LogError("Factor synchronization failed ({ErrorCode}); inspect FactorSynchronization audit events and retry --sync-factors. Database migration and web startup are independent.", exception.Data["MoenvErrorCode"] as string ?? exception.GetType().Name);
        Environment.ExitCode = 1;
    }
    return;
}

if (args.Contains("--expire-inventories", StringComparer.Ordinal))
{
    await using var scope = app.Services.CreateAsyncScope();
    try
    {
        var result = await InventoryWorkflowService.ExpireOverdueAsync(
            scope.ServiceProvider.GetRequiredService<DbContextOptions<CarbonFootprintDbContext>>(),
            $"expire-inventories-{Guid.NewGuid():N}",
            CancellationToken.None);
        app.Logger.LogInformation(
            "Inventory expiry completed: {ExpiredCount} expired, {SkippedCount} skipped after a concurrent change (version ids: [{SkippedVersionIds}]).",
            result.ExpiredCount,
            result.SkippedVersionIds.Count,
            result.SkippedVersionIds);
    }
    catch (Exception exception)
    {
        app.Logger.LogError("Inventory expiry failed ({ErrorType}); versions already expired stay committed, retry --expire-inventories.", exception.GetBaseException().GetType().Name);
        Environment.ExitCode = 1;
    }
    return;
}

if (!string.IsNullOrWhiteSpace(dataProtectionPath))
{
    KeyRingReadinessCheck.Initialize(app.Services, dataProtectionPath);
}

app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseStatusCodePages(async statusCodeContext =>
{
    var httpContext = statusCodeContext.HttpContext;
    if (httpContext.Response.StatusCode == StatusCodes.Status400BadRequest
        && httpContext.Request.Path.StartsWithSegments("/Identity/Account")
        && !httpContext.Response.HasStarted)
    {
        httpContext.Response.Redirect("/Identity/Account/Login?requestExpired=true");
        return;
    }

    await StatusPages.WriteAsync(httpContext);
});

app.Use(async (context, next) =>
{
    const string headerName = "X-Correlation-ID";
    var correlationId = context.Request.Headers[headerName].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(correlationId) || correlationId.Length > 100)
    {
        correlationId = Guid.NewGuid().ToString("N");
    }

    context.TraceIdentifier = correlationId;
    context.Response.Headers[headerName] = correlationId;
    using (app.Logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId }))
    {
        await next(context);
    }
});

app.Use(async (context, next) =>
{
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers.XFrameOptions = "DENY";
    context.Response.Headers.ContentSecurityPolicy =
        "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; script-src 'self'";
    await next(context);
});

var disabledIdentityPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    "/Identity/Account/ConfirmEmailChange",
    "/Identity/Account/ExternalLogin",
    "/Identity/Account/Manage/ExternalLogins"
};

app.Use(async (context, next) =>
{
    if (context.Request.Path.Value is { } path && disabledIdentityPaths.Contains(path))
    {
        context.Response.Redirect("/Identity/Account/Login");
        return;
    }

    await next(context);
});

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRateLimiter();
app.UseRouting();
app.Use((context, next) => WorkspaceQueryTelemetry.MeasureAsync(context, next, app.Logger));
app.UseAuthentication();
// Every multipart form belongs to a signed-in page. Anonymous requests are challenged and excess uploads refused
// before the body is read, so neither reaches model-binding temp storage.
app.Use(async (context, next) =>
{
    if (!HttpMethods.IsPost(context.Request.Method) || !context.Request.HasFormContentType
        || !context.Request.ContentType!.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase))
    {
        await next(context);
        return;
    }

    if (context.User.Identity?.IsAuthenticated != true)
    {
        await context.ChallengeAsync();
        return;
    }

    using var lease = context.RequestServices.GetRequiredService<EvidenceUploadGate>().TryEnter();
    if (lease is null)
    {
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        context.Response.Headers.RetryAfter = "5";
        return;
    }

    if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
    {
        limit.MaxRequestBodySize = MultipartRequestLimitBytes;
    }

    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
    deadline.CancelAfter(context.Request.Path.StartsWithSegments("/Import") ? ImportRequestDeadline : MultipartRequestDeadline);
    context.RequestAborted = deadline.Token;
    await next(context);
});
app.Use(async (context, next) =>
{
    if ((context.Request.Path.Equals("/Identity/Account/LoginWith2fa")
            || context.Request.Path.Equals("/Identity/Account/LoginWithRecoveryCode"))
        && !(await context.AuthenticateAsync(IdentityConstants.TwoFactorUserIdScheme)).Succeeded)
    {
        context.Response.Redirect("/Identity/Account/Login");
        return;
    }

    if (context.Request.Path.StartsWithSegments("/Identity/Account/Manage"))
    {
        var authentication = await context.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (!MfaAuthentication.IsFresh(
            authentication,
            context.User,
            context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow(),
            context.RequestServices.GetRequiredService<MfaAuthenticationSettings>().Freshness,
            requireMfa: false))
        {
            var returnUrl = Uri.EscapeDataString(context.Request.Path + context.Request.QueryString);
            context.Response.Redirect($"/Identity/Account/Login?returnUrl={returnUrl}");
            return;
        }
    }

    await next(context);
});
app.UseAuthorization();
app.MapStaticAssets();
app.MapHealthChecks("/health/live", new() { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new()
{
    Predicate = check => check.Tags.Contains("ready"),
    ResponseWriter = (context, report) => context.Response.WriteAsJsonAsync(new
    {
        status = report.Status.ToString(),
        components = report.Entries.ToDictionary(entry => entry.Key, entry => entry.Value.Status.ToString())
    }, context.RequestAborted)
});
app.MapRazorPages().WithStaticAssets();
app.MapGovernanceApi();
app.Run();

public partial class Program;
