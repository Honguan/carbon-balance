using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using CarbonFootprint.Application.Governance;
using CarbonFootprint.Application.Operations;
using CarbonFootprint.Domain.Modules.Organizations;
using CarbonFootprint.Web.Api;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CarbonFootprint.Security.Tests;

/// <summary>Contract of <c>/api/governance</c>: routes, sign-in, antiforgery, input and response shapes.</summary>
public sealed class GovernanceApiTests(WebSecurityTests.Factory factory) : IClassFixture<WebSecurityTests.Factory>
{
    private static readonly WebApplicationFactoryClientOptions NoRedirect = new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") };
    private static readonly string[] Routes =
    [
        "GET /factors", "GET /formulas", "GET /inventories", "GET /inventories/{id:guid}/findings", "GET /pcr", "GET /token",
        "POST /factors", "POST /factors/{id:guid}/publish", "POST /factors/{id:guid}/review", "POST /factors/{id:guid}/supersede", "POST /factors/{id:guid}/withdraw",
        "POST /findings/{id:guid}/close", "POST /findings/{id:guid}/respond",
        "POST /formulas", "POST /formulas/{id:guid}/review", "POST /formulas/{id:guid}/withdraw",
        "POST /inventories/{id:guid}/conclude-verification", "POST /inventories/{id:guid}/expire", "POST /inventories/{id:guid}/findings",
        "POST /inventories/{id:guid}/publish", "POST /inventories/{id:guid}/request-verification", "POST /inventories/{id:guid}/review",
        "POST /inventories/{id:guid}/revoke", "POST /inventories/{id:guid}/samples", "POST /inventories/{id:guid}/samples/{sampleId:guid}/remove",
        "POST /inventories/{id:guid}/start-review", "POST /inventories/{id:guid}/start-verification", "POST /inventories/{id:guid}/submit",
        "POST /pcr/{id:guid}/publish", "POST /pcr/{id:guid}/reject", "POST /pcr/{id:guid}/review", "POST /pcr/{id:guid}/withdraw"
    ];

    [Fact]
    public async Task EveryRoute_IsListed_AndAnswers401WithoutASession()
    {
        using var client = factory.CreateClient(NoRedirect);
        var routes = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(item => item.RoutePattern.RawText!.StartsWith(GovernanceApi.Prefix, StringComparison.Ordinal))
            .Select(item => $"{item.Metadata.GetRequiredMetadata<HttpMethodMetadata>().HttpMethods.Single()} {item.RoutePattern.RawText![GovernanceApi.Prefix.Length..].TrimEnd('/')}")
            .Order(StringComparer.Ordinal);
        Assert.Equal(Routes, routes);

        foreach (var route in Routes)
        {
            var parts = route.Split(' ');
            var path = GovernanceApi.Prefix + parts[1].Replace("{id:guid}", Guid.NewGuid().ToString()).Replace("{sampleId:guid}", Guid.NewGuid().ToString());
            using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(parts[0]), path));
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{route}: {response.StatusCode}");
        }
    }

    [Fact]
    public async Task Writes_NeedAnAntiforgeryTokenAndRowVersion_AndMapEveryOutcome()
    {
        var governance = new FakeFactorGovernance();
        using var signedIn = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddAuthentication(options => options.DefaultAuthenticateScheme = options.DefaultChallengeScheme = "Test")
                .AddScheme<AuthenticationSchemeOptions, SignedInHandler>("Test", null);
            services.AddScoped<IFactorGovernance>(_ => governance);
            services.AddScoped<IOperationAuthorizer, DenyAll>();
            services.AddScoped<IClaimsTransformation, NoopClaimsTransformation>();
        }));
        using var client = signedIn.CreateClient(NoRedirect);
        var url = $"{GovernanceApi.Prefix}/factors/{Guid.NewGuid()}/publish";

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"{GovernanceApi.Prefix}/factors")).StatusCode);
        using (var refused = await client.PostAsJsonAsync(url, new { rowVersion = 7 }))
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Null(governance.RowVersion);

        var token = await client.GetFromJsonAsync<JsonElement>($"{GovernanceApi.Prefix}/token");
        client.DefaultRequestHeaders.Add(token.GetProperty("headerName").GetString()!, token.GetProperty("token").GetString());
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        foreach (var (result, status) in new[]
        {
            (OperationResult.Success("ok", resourceId: Guid.Empty), 200), (OperationResult.BadRequest, 400), (OperationResult.Forbidden, 403),
            (OperationResult.NotFound, 404), (OperationResult.Conflict, 409), (OperationResult.Invalid("factor", ["甲", "乙"]), 422)
        })
        {
            governance.Result = result;
            using var response = await client.PostAsJsonAsync(url, new { rowVersion = 7 });
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(status, (int)response.StatusCode);
            Assert.Equal(7u, governance.RowVersion);
            if (status == 200) Assert.Equal((Guid.Empty, "ok"), (body.GetProperty("id").GetGuid(), body.GetProperty("message").GetString()));
            else Assert.False(string.IsNullOrEmpty(body.GetProperty("title").GetString()));
            if (status == 422) Assert.Equal(["甲", "乙"], body.GetProperty("errors").EnumerateArray().Select(item => item.GetString()));
        }

        governance.RowVersion = null;
        foreach (var (path, body) in new (string, object)[]
        {
            (url, new { }), (url, new { rowVersion = "x" }),
            ($"{GovernanceApi.Prefix}/factors/{Guid.NewGuid()}/supersede", new { rowVersion = 1, input = (object?)null }),
            ($"{GovernanceApi.Prefix}/formulas", new { name = "x" }),
            ($"{GovernanceApi.Prefix}/inventories/{Guid.NewGuid()}/review", new { rowVersion = 1, decision = 5 })
        })
        {
            using var response = await client.PostAsJsonAsync(path, body);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{path}: {response.StatusCode}");
        }
        Assert.Null(governance.RowVersion);
    }

    private sealed class SignedInHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        private static readonly string UserId = Guid.NewGuid().ToString();

        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, UserId)], Scheme.Name)), Scheme.Name)));
    }

    private sealed class DenyAll : IOperationAuthorizer
    {
        public Task<bool> IsAllowedAsync(OperationContext context, OrganizationPermission permission, bool requireMfa) => Task.FromResult(false);
    }

    private sealed class FakeFactorGovernance : IFactorGovernance
    {
        public OperationResult Result { get; set; } = OperationResult.BadRequest;
        public uint? RowVersion { get; set; }

        private Task<OperationResult> Record(uint? rowVersion)
        {
            RowVersion = rowVersion;
            return Task.FromResult(Result);
        }

        public Task<OperationResult> CreateAsync(OperationContext context, FactorInput input, CancellationToken cancellationToken) => Record(0);
        public Task<OperationResult> SupersedeAsync(OperationContext context, Guid factorVersionId, FactorSupersedeInput input, uint rowVersion, CancellationToken cancellationToken) => Record(rowVersion);
        public Task<OperationResult> ReviewAsync(OperationContext context, Guid factorVersionId, uint rowVersion, CancellationToken cancellationToken) => Record(rowVersion);
        public Task<OperationResult> PublishAsync(OperationContext context, Guid factorVersionId, uint rowVersion, CancellationToken cancellationToken) => Record(rowVersion);
        public Task<OperationResult> WithdrawAsync(OperationContext context, Guid factorVersionId, uint rowVersion, CancellationToken cancellationToken) => Record(rowVersion);
    }
}
