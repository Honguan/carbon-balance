using System.Security.Claims;
using System.Text.Json;
using CarbonFootprint.Application.Governance;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Application.Readiness;
using CarbonFootprint.Domain.Modules.Calculations;
using CarbonFootprint.Domain.Modules.Inventories;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Infrastructure.Persistence;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;

namespace CarbonFootprint.Web.Api;

/// <summary>
/// JSON endpoints over the governance operations the pages use. They share the signed-in session, organization scope,
/// permissions, MFA, separation of duties and audit; writes also need the antiforgery token from <c>GET /api/governance/token</c>.
/// </summary>
public static class GovernanceApi
{
    public const string Prefix = "/api/governance";
    public const int PageSize = 100;

    public sealed record VersionRequest(uint RowVersion);
    public sealed record DecisionRequest(uint RowVersion, bool Approve, string? Comment = null);
    public sealed record ReasonRequest(uint RowVersion, string? Reason = null);
    public sealed record FactorSupersedeRequest(uint RowVersion, FactorSupersedeInput Input);
    public sealed record SubmitRequest(uint RowVersion, IReadOnlyList<ReadinessAcknowledgement>? Acknowledgements = null);
    public sealed record ReviewRequest(uint RowVersion, InventoryWorkflowStatus Decision, string? Comment = null);
    public sealed record FindingResponseRequest(uint RowVersion, string? Response = null);
    public sealed record FindingCloseRequest(uint RowVersion, bool Accept, string? Resolution = null);
    public sealed record VerificationStartRequest(uint RowVersion, VerificationRequest Input);
    public sealed record VerificationCloseRequest(uint RowVersion, VerificationConclusion Input);
    public sealed record PublishRequest(uint RowVersion, DateOnly ValidUntil);

    public sealed record Page<T>(IReadOnlyList<T> Items, int Total, int PageNumber, int PageSize);
    public sealed record FactorItem(
        Guid Id, uint RowVersion, Guid FactorId, int VersionNumber, string Name, decimal Value, string NumeratorUnitCode, string DenominatorUnitCode,
        string Geography, DateOnly? ValidFrom, DateOnly? ValidTo, string PublicationStatus, string ReviewStatus, string SourceName,
        string SourceDatasetVersion, string LicenseCode, bool IsGlobal, Guid? SupersedesVersionId);
    public sealed record PcrItem(
        Guid Id, uint RowVersion, string RegistrationNumber, int VersionNumber, string Title, DateOnly? ValidFrom, DateOnly? ValidTo,
        string PublicationStatus, string ReviewStatus, bool IsCustomRule, string CustomApprovalStatus, string OriginalDocumentSha256);
    public sealed record FormulaItem(
        Guid Id, uint RowVersion, Guid FormulaKey, int VersionNumber, string Name, string ActivityKind, string Expression, JsonElement Inputs,
        string OutputUnitCode, string Basis, JsonElement TestCases, string Status, string ReviewComment, string WithdrawalReason);
    public sealed record InventoryItem(
        Guid Id, uint RowVersion, Guid ProductVersionId, int VersionNumber, DateOnly PeriodStart, DateOnly PeriodEnd, string FunctionalUnit,
        Guid? PcrVersionId, string WorkflowStatus, DateTimeOffset? SubmittedAt, DateTimeOffset? ReviewedAt, DateTimeOffset? PublishedAt, DateOnly? ValidUntil);
    public sealed record FindingItem(
        Guid Id, uint RowVersion, int CycleNumber, string Phase, string Severity, string Category, string TargetType, Guid TargetId,
        string Description, Guid? OwnerUserId, DateOnly? DueDate, string Status, string? Response, string? Resolution);

    public static void MapGovernanceApi(this IEndpointRouteBuilder routes)
    {
        var api = routes.MapGroup(Prefix).RequireAuthorization().DisableCookieRedirect();
        MapReads(api);

        var write = api.MapGroup(string.Empty).AddEndpointFilter(async (invocation, next) =>
        {
            var antiforgery = invocation.HttpContext.RequestServices.GetRequiredService<IAntiforgery>();
            return await antiforgery.IsRequestValidAsync(invocation.HttpContext)
                ? await next(invocation)
                : Problem(StatusCodes.Status400BadRequest, "缺少或無效的防偽權杖；請先取得 /api/governance/token。");
        });
        MapFactors(write.MapGroup("/factors"));
        MapPcr(write.MapGroup("/pcr"));
        MapFormulas(write.MapGroup("/formulas"));
        MapInventories(write);
    }

    private static void MapReads(RouteGroupBuilder api)
    {
        api.MapGet("/token", (HttpContext http, IAntiforgery antiforgery) =>
        {
            var tokens = antiforgery.GetAndStoreTokens(http);
            return Results.Ok(new { headerName = tokens.HeaderName, token = tokens.RequestToken });
        });

        var read = api.MapGroup(string.Empty).AddEndpointFilter(async (invocation, next) =>
        {
            var http = invocation.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            return await http.RequestServices.GetRequiredService<IOperationAuthorizer>()
                .IsAllowedAsync(Context(http), OrganizationPermission.ViewInventory, requireMfa: false)
                ? await next(invocation) : Forbidden();
        });
        read.MapGet("/factors", (string? status, string? query, int? page, CarbonFootprintDbContext db, CancellationToken cancellationToken) =>
            PageAsync(db.EmissionFactorVersions
                .Where(item => (status == null || item.PublicationStatus == status) && (query == null || item.Name.Contains(query)))
                .OrderBy(item => item.Name).ThenBy(item => item.Id)
                .Select(item => new FactorItem(item.Id, item.RowVersion, item.FactorId, item.VersionNumber, item.Name, item.Value, item.NumeratorUnitCode,
                    item.DenominatorUnitCode, item.Geography, item.ValidFrom, item.ValidTo, item.PublicationStatus, item.ReviewStatus, item.SourceName,
                    item.SourceDatasetVersion, item.LicenseCode, item.OrganizationId == null, item.SupersedesVersionId)), page, cancellationToken));
        read.MapGet("/pcr", (string? status, int? page, CarbonFootprintDbContext db, CancellationToken cancellationToken) =>
            PageAsync(db.PcrVersions.Where(item => status == null || item.PublicationStatus == status)
                .OrderBy(item => item.RegistrationNumber).ThenBy(item => item.VersionNumber).ThenBy(item => item.Id)
                .Select(item => new PcrItem(item.Id, item.RowVersion, item.RegistrationNumber, item.VersionNumber, item.Title, item.ValidFrom, item.ValidTo,
                    item.PublicationStatus, item.ReviewStatus, item.IsCustomRule, item.CustomApprovalStatus, item.OriginalDocumentSha256)), page, cancellationToken));
        read.MapGet("/formulas", async (string? status, int? page, CarbonFootprintDbContext db, CancellationToken cancellationToken) =>
        {
            var records = await PageAsync(db.ManagedFormulas.AsNoTracking().Where(item => status == null || item.Status == status)
                .OrderBy(item => item.Name).ThenBy(item => item.VersionNumber).ThenBy(item => item.Id), page, cancellationToken);
            return new Page<FormulaItem>([.. records.Items.Select(item => new FormulaItem(item.Id, item.RowVersion, item.FormulaKey, item.VersionNumber, item.Name,
                item.ActivityKind, item.Expression,
                JsonSerializer.SerializeToElement(JsonSerializer.Deserialize<ManagedFormulaInput[]>(item.InputsJson), JsonSerializerOptions.Web), item.OutputUnitCode, item.Basis,
                JsonSerializer.SerializeToElement(JsonSerializer.Deserialize<ManagedFormulaTestCase[]>(item.TestCasesJson), JsonSerializerOptions.Web), item.Status,
                item.ReviewComment, item.WithdrawalReason))], records.Total, records.PageNumber, records.PageSize);
        });
        read.MapGet("/inventories", (string? status, int? page, CarbonFootprintDbContext db, CancellationToken cancellationToken) =>
            PageAsync(db.InventoryProjectVersions.Where(item => status == null || item.WorkflowStatus == status)
                .OrderByDescending(item => item.CreatedAt).ThenBy(item => item.Id)
                .Select(item => new InventoryItem(item.Id, item.RowVersion, item.ProductVersionId, item.VersionNumber, item.PeriodStart, item.PeriodEnd,
                    item.FunctionalUnit, item.PcrVersionId, item.WorkflowStatus, item.SubmittedAt, item.ReviewedAt, item.PublishedAt, item.ValidUntil)), page, cancellationToken));
        read.MapGet("/inventories/{id:guid}/findings", (Guid id, int? page, CarbonFootprintDbContext db, CancellationToken cancellationToken) =>
            PageAsync(db.InventoryReviewFindings.Where(item => item.InventoryProjectVersionId == id).OrderBy(item => item.CreatedAt).ThenBy(item => item.Id)
                .Select(item => new FindingItem(item.Id, item.RowVersion, item.CycleNumber, item.Phase, item.Severity, item.Category, item.TargetType, item.TargetId,
                    item.Description, item.OwnerUserId, item.DueDate, item.Status, item.Response, item.Resolution)), page, cancellationToken));
    }

    private static void MapFactors(RouteGroupBuilder api)
    {
        api.MapPost("", async (FactorInput body, HttpContext http, IFactorGovernance factors, CancellationToken cancellationToken) =>
            Respond(await factors.CreateAsync(Context(http), body, cancellationToken)));
        api.MapPost("/{id:guid}/supersede", async (Guid id, FactorSupersedeRequest body, HttpContext http, IFactorGovernance factors, CancellationToken cancellationToken) =>
            Respond(await factors.SupersedeAsync(Context(http), id, body.Input, body.RowVersion, cancellationToken)));
        api.MapPost("/{id:guid}/review", async (Guid id, VersionRequest body, HttpContext http, IFactorGovernance factors, CancellationToken cancellationToken) =>
            Respond(await factors.ReviewAsync(Context(http), id, body.RowVersion, cancellationToken)));
        api.MapPost("/{id:guid}/publish", async (Guid id, VersionRequest body, HttpContext http, IFactorGovernance factors, CancellationToken cancellationToken) =>
            Respond(await factors.PublishAsync(Context(http), id, body.RowVersion, cancellationToken)));
        api.MapPost("/{id:guid}/withdraw", async (Guid id, VersionRequest body, HttpContext http, IFactorGovernance factors, CancellationToken cancellationToken) =>
            Respond(await factors.WithdrawAsync(Context(http), id, body.RowVersion, cancellationToken)));
    }

    private static void MapPcr(RouteGroupBuilder api)
    {
        api.MapPost("/{id:guid}/review", async (Guid id, VersionRequest body, HttpContext http, IPcrGovernance pcr, CancellationToken cancellationToken) =>
            Respond(await pcr.ReviewAsync(Context(http), id, body.RowVersion, cancellationToken)));
        api.MapPost("/{id:guid}/reject", async (Guid id, VersionRequest body, HttpContext http, IPcrGovernance pcr, CancellationToken cancellationToken) =>
            Respond(await pcr.RejectAsync(Context(http), id, body.RowVersion, cancellationToken)));
        api.MapPost("/{id:guid}/publish", async (Guid id, VersionRequest body, HttpContext http, IPcrGovernance pcr, CancellationToken cancellationToken) =>
            Respond(await pcr.PublishAsync(Context(http), id, body.RowVersion, cancellationToken)));
        api.MapPost("/{id:guid}/withdraw", async (Guid id, VersionRequest body, HttpContext http, IPcrGovernance pcr, CancellationToken cancellationToken) =>
            Respond(await pcr.WithdrawAsync(Context(http), id, body.RowVersion, cancellationToken)));
    }

    private static void MapFormulas(RouteGroupBuilder api)
    {
        api.MapPost("", async (FormulaDraftInput body, HttpContext http, IFormulaGovernance formulas, CancellationToken cancellationToken) =>
            Respond(await formulas.DraftAsync(Context(http), body, cancellationToken)));
        api.MapPost("/{id:guid}/review", async (Guid id, DecisionRequest body, HttpContext http, IFormulaGovernance formulas, CancellationToken cancellationToken) =>
            Respond(await formulas.ReviewAsync(Context(http), id, body.RowVersion, body.Approve, body.Comment, cancellationToken)));
        api.MapPost("/{id:guid}/withdraw", async (Guid id, ReasonRequest body, HttpContext http, IFormulaGovernance formulas, CancellationToken cancellationToken) =>
            Respond(await formulas.WithdrawAsync(Context(http), id, body.RowVersion, body.Reason, cancellationToken)));
    }

    private static void MapInventories(RouteGroupBuilder api)
    {
        var inventory = api.MapGroup("/inventories/{id:guid}");
        inventory.MapPost("/submit", async (Guid id, SubmitRequest body, HttpContext http, IInventoryWorkflow workflow, CancellationToken cancellationToken) =>
            Respond(await workflow.SubmitAsync(Context(http), id, body.RowVersion, [.. (body.Acknowledgements ?? []).Where(item => item is not null)], cancellationToken)));
        inventory.MapPost("/start-review", async (Guid id, VersionRequest body, HttpContext http, IInventoryWorkflow workflow, CancellationToken cancellationToken) =>
            Respond(await workflow.StartReviewAsync(Context(http), id, body.RowVersion, cancellationToken)));
        inventory.MapPost("/review", async (Guid id, ReviewRequest body, HttpContext http, IInventoryWorkflow workflow, CancellationToken cancellationToken) =>
            Respond(await workflow.ReviewAsync(Context(http), id, body.Decision, body.Comment, body.RowVersion, cancellationToken)));
        inventory.MapPost("/findings", async (Guid id, ReviewFindingInput body, HttpContext http, IInventoryWorkflow workflow, CancellationToken cancellationToken) =>
            Respond(await workflow.AddFindingAsync(Context(http), id, body, cancellationToken)));
        inventory.MapPost("/request-verification", async (Guid id, VerificationStartRequest body, HttpContext http, IInventoryWorkflow workflow, CancellationToken cancellationToken) =>
            Respond(await workflow.RequestVerificationAsync(Context(http), id, body.Input, body.RowVersion, cancellationToken)));
        inventory.MapPost("/start-verification", async (Guid id, VersionRequest body, HttpContext http, IInventoryWorkflow workflow, CancellationToken cancellationToken) =>
            Respond(await workflow.StartVerificationAsync(Context(http), id, body.RowVersion, cancellationToken)));
        inventory.MapPost("/samples", async (Guid id, VerificationSampleInput body, HttpContext http, IInventoryWorkflow workflow, CancellationToken cancellationToken) =>
            Respond(await workflow.AddSampleAsync(Context(http), id, body, cancellationToken)));
        inventory.MapPost("/samples/{sampleId:guid}/remove", async (Guid id, Guid sampleId, HttpContext http, IInventoryWorkflow workflow, CancellationToken cancellationToken) =>
            Respond(await workflow.RemoveSampleAsync(Context(http), id, sampleId, cancellationToken)));
        inventory.MapPost("/conclude-verification", async (Guid id, VerificationCloseRequest body, HttpContext http, IInventoryWorkflow workflow, CancellationToken cancellationToken) =>
            Respond(await workflow.ConcludeVerificationAsync(Context(http), id, body.Input, body.RowVersion, cancellationToken)));
        inventory.MapPost("/publish", async (Guid id, PublishRequest body, HttpContext http, IInventoryWorkflow workflow, CancellationToken cancellationToken) =>
            Respond(await workflow.PublishAsync(Context(http), id, body.ValidUntil, body.RowVersion, cancellationToken)));
        inventory.MapPost("/expire", async (Guid id, VersionRequest body, HttpContext http, IInventoryWorkflow workflow, CancellationToken cancellationToken) =>
            Respond(await workflow.ExpireAsync(Context(http), id, body.RowVersion, cancellationToken)));
        inventory.MapPost("/revoke", async (Guid id, ReasonRequest body, HttpContext http, IInventoryWorkflow workflow, CancellationToken cancellationToken) =>
            Respond(await workflow.RevokeAsync(Context(http), id, body.Reason, body.RowVersion, cancellationToken)));

        var finding = api.MapGroup("/findings/{id:guid}");
        finding.MapPost("/respond", async (Guid id, FindingResponseRequest body, HttpContext http, IInventoryWorkflow workflow, CancellationToken cancellationToken) =>
            Respond(await workflow.RespondToFindingAsync(Context(http), id, body.Response, body.RowVersion, cancellationToken)));
        finding.MapPost("/close", async (Guid id, FindingCloseRequest body, HttpContext http, IInventoryWorkflow workflow, CancellationToken cancellationToken) =>
            Respond(await workflow.CloseFindingAsync(Context(http), id, body.Accept, body.Resolution, body.RowVersion, cancellationToken)));
    }

    private static async Task<Page<T>> PageAsync<T>(IQueryable<T> source, int? page, CancellationToken cancellationToken)
    {
        var number = Math.Clamp(page ?? 1, 1, int.MaxValue / PageSize);
        return new Page<T>(await source.Skip((number - 1) * PageSize).Take(PageSize).ToArrayAsync(cancellationToken),
            await source.CountAsync(cancellationToken), number, PageSize);
    }

    private static OperationContext Context(HttpContext http) => new(
        http.User, Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null,
        http.TraceIdentifier, AuditWriter.RequestSessionReference(http));

    private static IResult Respond(OperationResult result) => result.Status switch
    {
        OperationStatus.Succeeded => Results.Ok(new { id = result.ResourceId, message = result.Message }),
        OperationStatus.Forbidden => Forbidden(),
        OperationStatus.NotFound => Problem(StatusCodes.Status404NotFound, "找不到此紀錄。"),
        OperationStatus.Conflict => Problem(StatusCodes.Status409Conflict, "此紀錄已被變更；請重新讀取 rowVersion 後再操作。"),
        OperationStatus.Invalid => Problem(StatusCodes.Status422UnprocessableEntity, "資料未通過檢查。", result.Details ?? [result.Message]),
        _ => Problem(StatusCodes.Status400BadRequest, "目前狀態不允許此操作。")
    };

    private static IResult Forbidden() => Problem(StatusCodes.Status403Forbidden, "沒有權限，或此操作需要以兩步驟驗證登入。");

    private static IResult Problem(int status, string title, IReadOnlyList<string>? errors = null) =>
        Results.Problem(statusCode: status, title: title, extensions: errors is null ? null : new Dictionary<string, object?> { ["errors"] = errors });
}
