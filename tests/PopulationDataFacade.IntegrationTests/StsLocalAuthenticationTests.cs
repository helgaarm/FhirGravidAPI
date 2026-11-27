using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using PopulationDataFacade.Api.Security;
using PopulationDataFacade.Core;
using Xunit;

namespace PopulationDataFacade.IntegrationTests;

public sealed class StsLocalAuthenticationTests
{
    [Theory]
    [InlineData("Patient")]
    [InlineData("Observation")]
    [InlineData("Encounter")]
    [InlineData("CareTeam")]
    public async Task Signed_citizen_token_authorizes_only_its_patient(string resource)
    {
        await using var factory = new StsLocalFactory();
        using var client = factory.CreateClient();
        using var request = factory.Search(resource);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var context = Assert.Single(factory.Population.Requests);
        Assert.True(context.NationalIdentityNumber == StsLocalFactory.Patient);
        Assert.True(context.Citizen?.ActorNationalIdentityNumber == StsLocalFactory.Patient);
        Assert.Equal("segselv", context.Citizen?.RepresentationType);
        Assert.NotEqual(context.NationalIdentityNumber, context.LogicalId);
        await AssertNoSensitiveResponse(response);
    }

    [Theory]
    [InlineData("Patient")]
    [InlineData("Observation")]
    [InlineData("Encounter")]
    [InlineData("CareTeam")]
    public async Task Different_body_nin_is_forbidden_before_source_access(string resource)
    {
        await using var factory = new StsLocalFactory();
        using var client = factory.CreateClient();
        using var request = factory.Search(resource, patient: StsLocalFactory.Actor);
        request.Headers.TryAddWithoutValidation("X-Test-Subject", StsLocalFactory.Actor);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await AssertDenied(factory, response, HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("missing-authorization")]
    [InlineData("dpop")]
    [InlineData("duplicate-authorization")]
    [InlineData("invalid-signature")]
    [InlineData("unknown-kid")]
    [InlineData("missing-kid")]
    [InlineData("wrong-issuer")]
    [InlineData("wrong-audience")]
    [InlineData("multiple-audiences")]
    [InlineData("expired")]
    [InlineData("not-yet-valid")]
    [InlineData("future-issued-at")]
    [InlineData("missing-exp")]
    [InlineData("missing-nbf")]
    [InlineData("missing-iat")]
    [InlineData("wrong-type")]
    [InlineData("unsupported-algorithm")]
    [InlineData("missing-sub")]
    [InlineData("missing-act_sub")]
    [InlineData("missing-act_type")]
    [InlineData("invalid-sub")]
    [InlineData("duplicate-sub")]
    [InlineData("duplicate-actor")]
    public async Task Invalid_tokens_are_rejected_by_the_real_JWT_handler(string scenario)
    {
        await using var factory = new StsLocalFactory();
        using var client = factory.CreateClient();
        using var request = factory.Search(scenario: scenario);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await AssertDenied(factory, response, HttpStatusCode.Unauthorized);
        Assert.Contains(response.Headers.WwwAuthenticate, challenge => challenge.Scheme == "Bearer");
    }

    [Theory]
    [InlineData("missing-scope")]
    [InlineData("helseid-scope")]
    [InlineData("space-separated-scope")]
    [InlineData("scope-prefix")]
    [InlineData("duplicate-scope")]
    [InlineData("unknown-representation")]
    [InlineData("fullmakt")]
    [InlineData("foreldrerepresentasjon")]
    [InlineData("self-with-other-actor")]
    [InlineData("inconsistent-detail")]
    public async Task Scope_and_representation_must_be_explicitly_authorized(string scenario)
    {
        await using var factory = new StsLocalFactory();
        using var client = factory.CreateClient();
        using var request = factory.Search(scenario: scenario);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await AssertDenied(factory, response, HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("fullmakt", "fullmakt_ordinar")]
    [InlineData("foreldrerepresentasjon", "foreldreansvar_dagligomsorg")]
    public async Task Allowed_representation_keeps_actor_separate_from_authorized_patient(string type, string detail)
    {
        await using var factory = new StsLocalFactory(settings: new() { ["StsLocal:AllowedRepresentationTypes:0"] = type });
        using var client = factory.CreateClient();
        using var request = factory.Search(scenario: type);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var context = Assert.Single(factory.Population.Requests);
        Assert.True(context.NationalIdentityNumber == StsLocalFactory.Patient);
        Assert.True(context.Citizen?.ActorNationalIdentityNumber == StsLocalFactory.Actor);
        Assert.Equal(type, context.Citizen?.RepresentationType);
        Assert.Equal(detail, context.Citizen?.RepresentationDetail);
        await AssertNoSensitiveResponse(response);
    }

    [Fact]
    public async Task Representation_does_not_authorize_searching_for_the_actor()
    {
        await using var factory = new StsLocalFactory(settings: new() { ["StsLocal:AllowedRepresentationTypes:0"] = "fullmakt" });
        using var client = factory.CreateClient();
        using var request = factory.Search(scenario: "fullmakt", patient: StsLocalFactory.Actor);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await AssertDenied(factory, response, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Explicit_representation_allowlist_does_not_implicitly_keep_self_access()
    {
        await using var factory = new StsLocalFactory(settings: new() { ["StsLocal:AllowedRepresentationTypes:0"] = "fullmakt" });
        using var client = factory.CreateClient();
        using var request = factory.Search();
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        await AssertDenied(factory, response, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Comma_separated_scope_and_optional_includes_keep_one_authorized_snapshot()
    {
        await using var factory = new StsLocalFactory();
        using var client = factory.CreateClient();
        using var request = factory.Search("Observation", "multiple-scopes", includes: true);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Single(factory.Population.Requests);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var entries = json.RootElement.GetProperty("entry").EnumerateArray().ToArray();
        Assert.Equal(3, json.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(3, entries.Count(entry => entry.GetProperty("search").GetProperty("mode").GetString() == "include"));
        var fetalObservation = entries.Single(entry => entry.GetProperty("resource").GetProperty("id").GetString() == "obs-fetal-heart-rate")
            .GetProperty("resource");
        Assert.Equal("Patient/fetus-1", fetalObservation.GetProperty("focus")[0].GetProperty("reference").GetString());
        Assert.Contains(entries, entry => entry.GetProperty("resource").GetProperty("id").GetString() == "fetus-1");
        await AssertNoSensitiveResponse(response);
    }

    [Fact]
    public async Task Runtime_DHG_access_is_disabled_without_network_calls_or_fallback()
    {
        await using var factory = new StsLocalFactory(useTestPopulation: false);
        using var client = factory.CreateClient();
        using var request = factory.Search();
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("Outgoing DHG authorization is not configured", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, factory.OutgoingRequests);
        await AssertNoSensitiveResponse(response);
    }

    [Fact]
    public async Task Metadata_and_Swagger_remain_available_locally_without_a_token()
    {
        await using var factory = new StsLocalFactory(useTestPopulation: false);
        using var client = factory.CreateClient();
        using var metadata = await client.GetAsync("/fhir/metadata", TestContext.Current.CancellationToken);
        using var swagger = await client.GetAsync("/swagger/v1/swagger.json", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, metadata.StatusCode);
        Assert.Equal(HttpStatusCode.OK, swagger.StatusCode);
        using var json = JsonDocument.Parse(await swagger.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("bearer", json.RootElement.GetProperty("components").GetProperty("securitySchemes")
            .GetProperty(StsLocalAuthentication.Scheme).GetProperty("scheme").GetString());
        Assert.True(json.RootElement.GetProperty("paths").GetProperty("/fhir/Patient/_search").GetProperty("post").TryGetProperty("security", out _));
        Assert.Equal(0, factory.OutgoingRequests);
    }

    [Theory]
    [InlineData("Staging", null, null)]
    [InlineData("Production", null, null)]
    [InlineData("Development", "Dhg:Environment", "Production")]
    [InlineData("Development", "DevelopmentTestMode:Enabled", "true")]
    [InlineData("Development", "HelseIdTestToken:Enabled", "true")]
    [InlineData("Development", "HelseIdTestToken:AllowAnonymousHosting", "true")]
    [InlineData("Development", "HelseIdTestToken:AllowAuthenticatedHosting", "true")]
    [InlineData("Development", "ReverseProxy:ForwardedHeadersEnabled", "true")]
    [InlineData("Development", "urls", "http://0.0.0.0:5284")]
    [InlineData("Development", "urls", "")]
    [InlineData("Development", "HTTP_PORTS", "5284")]
    [InlineData("Development", "HTTPS_PORTS", "5284")]
    [InlineData("Development", "Kestrel:Endpoints:Public:Url", "http://*:5284")]
    [InlineData("Development", "StsLocal:Issuer", "")]
    [InlineData("Development", "StsLocal:Audience", "")]
    [InlineData("Development", "StsLocal:PublicJwks", "")]
    [InlineData("Development", "StsLocal:AllowedRepresentationTypes:0", "unknown")]
    [InlineData("Development", "FacadeAuthentication:Mode", "Unknown")]
    public void Unsafe_or_incomplete_local_configuration_fails_at_startup(string environment, string? key, string? value)
    {
        using var factory = new StsLocalFactory(environment: environment,
            settings: key is null ? null : new() { [key] = value });
        Assert.ThrowsAny<Exception>(() => factory.CreateClient());
    }

    [Fact]
    public async Task Non_loopback_clients_cannot_bypass_the_boundary_with_forwarded_headers()
    {
        await using var factory = new StsLocalFactory(remoteAddress: "192.0.2.1");
        using var client = factory.CreateClient();
        using var request = factory.Search();
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", "127.0.0.1");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        await AssertDenied(factory, response, HttpStatusCode.Forbidden);
    }

    private static async Task AssertDenied(StsLocalFactory factory, HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("application/fhir+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Empty(factory.Population.Requests);
        Assert.Equal(0, factory.OutgoingRequests);
        await AssertNoSensitiveResponse(response);
    }

    private static async Task AssertNoSensitiveResponse(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.False(body.Contains(StsLocalFactory.Patient, StringComparison.Ordinal));
        Assert.False(body.Contains(StsLocalFactory.Actor, StringComparison.Ordinal));
        Assert.DoesNotContain("eyJ", body);
    }
}

public sealed class StsLocalFactory(
    bool useTestPopulation = true,
    string environment = "Development",
    Dictionary<string, string?>? settings = null,
    string remoteAddress = "127.0.0.1") : WebApplicationFactory<Program>
{
    internal const string Patient = "01019012345";
    internal const string Actor = "02029012345";
    private const string Issuer = "urn:local:sts-citizen-tests";
    private const string Audience = "urn:local:fhir-citizen-tests";
    private readonly RsaSecurityKey signingKey = CreateKey();
    internal RecordingStsPopulation Population { get; } = new();
    internal int OutgoingRequests;

    internal HttpRequestMessage Search(string resource = "Patient", string scenario = "valid", string patient = Patient, bool includes = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/fhir/{resource}/_search");
        var token = CreateToken(scenario);
        if (scenario != "missing-authorization") request.Headers.Authorization = new AuthenticationHeaderValue(scenario == "dpop" ? "DPoP" : "Bearer", token);
        if (scenario == "duplicate-authorization") request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        var fields = new List<KeyValuePair<string, string>> { new(resource == "Patient" ? "identifier" : "patient.identifier", patient) };
        if (includes)
            fields.AddRange(new[] { "Observation:subject", "Observation:focus", "Observation:encounter" }.Select(value => new KeyValuePair<string, string>("_include", value)));
        request.Content = new FormUrlEncodedContent(fields);
        return request;
    }

    private string CreateToken(string scenario)
    {
        var now = DateTimeOffset.UtcNow;
        var payload = new Dictionary<string, object>
        {
            ["iss"] = scenario == "wrong-issuer" ? "urn:local:other-issuer" : Issuer,
            ["aud"] = scenario == "multiple-audiences" ? new[] { Audience, "other" } : scenario == "wrong-audience" ? "other" : Audience,
            ["sub"] = Patient,
            ["act_sub"] = Patient,
            ["act_type"] = "segselv",
            ["act_type_detail"] = "ingen_representasjon",
            ["scp"] = "digitalthelsekortgravide",
            ["iat"] = (scenario == "future-issued-at" ? now.AddMinutes(5) : now).ToUnixTimeSeconds(),
            ["nbf"] = (scenario == "not-yet-valid" ? now.AddMinutes(5) : now.AddMinutes(-2)).ToUnixTimeSeconds(),
            ["exp"] = (scenario == "expired" ? now.AddMinutes(-1) : now.AddMinutes(10)).ToUnixTimeSeconds()
        };
        if (scenario.StartsWith("missing-", StringComparison.Ordinal)) payload.Remove(scenario[8..]);
        switch (scenario)
        {
            case "missing-scope": payload.Remove("scp"); break;
            case "helseid-scope": payload.Remove("scp"); payload["scope"] = "digitalthelsekortgravide"; break;
            case "space-separated-scope": payload["scp"] = "other digitalthelsekortgravide"; break;
            case "multiple-scopes": payload["scp"] = "other, digitalthelsekortgravide,third"; break;
            case "scope-prefix": payload["scp"] = "digitalthelsekortgravide.extra"; break;
            case "duplicate-scope": payload["scp"] = new[] { "digitalthelsekortgravide", "other" }; break;
            case "invalid-sub": payload["sub"] = "not-a-nin"; break;
            case "duplicate-sub": payload["sub"] = new[] { Patient, Actor }; break;
            case "duplicate-actor": payload["act_sub"] = new[] { Patient, Actor }; break;
            case "unknown-representation": payload["act_type"] = "unknown"; break;
            case "self-with-other-actor": payload["act_sub"] = Actor; break;
            case "inconsistent-detail": payload["act_type_detail"] = "fullmakt_ordinar"; break;
            case "fullmakt":
            case "foreldrerepresentasjon":
                payload["act_sub"] = Actor;
                payload["act_type"] = scenario;
                payload["act_type_detail"] = scenario == "fullmakt" ? "fullmakt_ordinar" : "foreldreansvar_dagligomsorg";
                break;
        }
        var key = scenario == "invalid-signature" ? CreateKey() : new RsaSecurityKey(signingKey.Parameters);
        key.KeyId = scenario switch { "unknown-kid" => "unknown", "missing-kid" => null, _ => signingKey.KeyId };
        var credentials = scenario == "unsupported-algorithm"
            ? new SigningCredentials(new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)), SecurityAlgorithms.HmacSha256)
            : new SigningCredentials(key, SecurityAlgorithms.RsaSha256);
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(JsonSerializer.Serialize(payload), credentials,
            new Dictionary<string, object> { ["typ"] = scenario == "wrong-type" ? "at+jwt" : "JWT" });
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        using var rsa = RSA.Create();
        rsa.ImportParameters(signingKey.Parameters);
        var publicKey = JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(rsa.ExportParameters(false)) { KeyId = signingKey.KeyId });
        builder.UseEnvironment(environment);
        var configuration = new Dictionary<string, string?>
        {
            ["FacadeAuthentication:Mode"] = "HelsenorgeStsLocal",
            ["StsLocal:Issuer"] = Issuer,
            ["StsLocal:Audience"] = Audience,
            ["StsLocal:PublicJwks"] = JsonSerializer.Serialize(new { keys = new[] { publicKey } }),
            ["DevelopmentTestMode:Enabled"] = "false",
            ["HelseIdTestToken:Enabled"] = "false",
            ["HelseIdTestToken:AllowAnonymousHosting"] = "false",
            ["HelseIdTestToken:AllowAuthenticatedHosting"] = "false",
            ["HelseId:ClientId"] = "",
            ["HelseId:ClientAssertionJwk"] = "",
            ["HelseId:DPoPJwk"] = "",
            ["AuthGateway:SharedSecret"] = "",
            ["Dhg:Environment"] = "Test",
            ["PatientContext:PatientIdHmacKey"] = ProductionSwaggerFactory.PatientIdHmacKey,
            ["ReverseProxy:ForwardedHeadersEnabled"] = "false",
            ["Swagger:PublicTestDocumentation"] = "false",
            ["urls"] = "http://127.0.0.1:5284",
            ["HTTP_PORTS"] = "",
            ["HTTPS_PORTS"] = ""
        };
        if (settings is not null) foreach (var setting in settings) configuration[setting.Key] = setting.Value;
        foreach (var setting in configuration) builder.UseSetting(setting.Key, setting.Value);
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IStartupFilter>(new StsRemoteAddressFilter(IPAddress.Parse(remoteAddress)));
            services.ConfigureAll<HttpClientFactoryOptions>(options => options.HttpMessageHandlerBuilderActions.Add(handler =>
                handler.PrimaryHandler = new RejectNetworkHandler(() => Interlocked.Increment(ref OutgoingRequests))));
            if (useTestPopulation)
            {
                services.RemoveAll<IPopulationDataService>();
                services.AddSingleton<IPopulationDataService>(Population);
            }
        });
    }

    private static RsaSecurityKey CreateKey()
    {
        using var rsa = RSA.Create(2048);
        return new RsaSecurityKey(rsa.ExportParameters(true)) { KeyId = Guid.NewGuid().ToString("N") };
    }
}

public sealed class RecordingStsPopulation : IPopulationDataService
{
    internal List<PatientRequestContext> Requests { get; } = [];
    public Task<PopulationSnapshot> GetSnapshotAsync(PatientRequestContext context, CancellationToken cancellationToken)
    {
        Requests.Add(context);
        return new FixedPopulationDataService().GetSnapshotAsync(context, cancellationToken);
    }
}

internal sealed class StsRemoteAddressFilter(IPAddress address) : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => application =>
    {
        application.Use(async (context, nextMiddleware) =>
        {
            context.Connection.RemoteIpAddress = address;
            await nextMiddleware();
        });
        next(application);
    };
}

internal sealed class RejectNetworkHandler(Action onRequest) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        onRequest();
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }
}
