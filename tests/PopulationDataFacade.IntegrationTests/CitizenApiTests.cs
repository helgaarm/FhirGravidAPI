using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using PopulationDataFacade.CitizenApi;
using Xunit;

namespace PopulationDataFacade.IntegrationTests;

public sealed class CitizenApiTests
{
    [Theory]
    [InlineData("Patient")]
    [InlineData("Observation")]
    [InlineData("Encounter")]
    [InlineData("CareTeam")]
    public async Task Citizen_search_uses_real_DHG_pipeline_and_only_bearer_headers(string resource)
    {
        await using var factory = new CitizenApiFactory();
        using var client = factory.CreateClient();
        var token = factory.Token();
        using var request = factory.Search(resource, token);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, factory.DhgRequests.Count);
        Assert.Equal("/api/maternity-record/v1/status/", factory.DhgRequests[0].Path);
        Assert.EndsWith("/record/" + CitizenApiFactory.RecordId, factory.DhgRequests[1].Path);
        foreach (var outgoing in factory.DhgRequests)
        {
            Assert.Equal("Bearer", outgoing.Scheme);
            Assert.True(outgoing.Token == token);
            Assert.False(outgoing.HasPractitionerHeaders);
        }
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.False(body.Contains(CitizenApiFactory.Patient, StringComparison.Ordinal));
        Assert.DoesNotContain("eyJ", body);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Single(factory.JwksRequests);
    }

    [Fact]
    public async Task Helsenett_uses_its_own_DHG_and_JWKS_addresses_with_the_same_external_token()
    {
        const string jwks = "https://eksternapi-helsenett.hn2.test.nhn.no/sts/oidcprov/v3/jwk";
        await using var factory = new CitizenApiFactory(new()
        {
            ["Dhg:BaseUrl"] = "https://hn.maternity-record.hit.test.nhn.no/api/maternity-record/v1/",
            ["HelsenorgeSts:JwksUri"] = jwks
        });
        using var client = factory.CreateClient();
        var token = factory.Token();
        using var request = factory.Search(token: token);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, factory.DhgRequests.Count);
        Assert.All(factory.DhgRequests, outgoing =>
        {
            Assert.Equal("hn.maternity-record.hit.test.nhn.no", outgoing.Host);
            Assert.Equal("Bearer", outgoing.Scheme);
            Assert.True(outgoing.Token == token);
            Assert.False(outgoing.HasPractitionerHeaders);
        });
        Assert.Equal(jwks, Assert.Single(factory.JwksRequests));
    }

    [Fact]
    public async Task Readiness_reports_configuration_without_fetching_keys_or_clinical_data()
    {
        await using var factory = new CitizenApiFactory();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(factory.JwksRequests);
        Assert.Empty(factory.DhgRequests);
    }

    [Theory]
    [InlineData("sub", "02029012345", HttpStatusCode.Forbidden)]
    [InlineData("act_sub", "02029012345", HttpStatusCode.Forbidden)]
    [InlineData("scp", "other", HttpStatusCode.Forbidden)]
    [InlineData("aud", "other", HttpStatusCode.Unauthorized)]
    [InlineData("iss", "other", HttpStatusCode.Unauthorized)]
    [InlineData("act_type", "fullmakt", HttpStatusCode.Forbidden)]
    public async Task Invalid_authorization_never_reaches_DHG(string claim, string value, HttpStatusCode expected)
    {
        await using var factory = new CitizenApiFactory();
        using var client = factory.CreateClient();
        using var request = factory.Search(token: factory.Token(payload => payload[claim] = value));
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(expected, response.StatusCode);
        Assert.Empty(factory.DhgRequests);
    }

    [Fact]
    public async Task Missing_token_is_a_FHIR_bearer_challenge_without_any_network()
    {
        await using var factory = new CitizenApiFactory();
        using var client = factory.CreateClient();
        using var request = factory.Search();
        request.Headers.Authorization = null;
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(response.Headers.WwwAuthenticate, value => value.Scheme == "Bearer");
        Assert.Equal("application/fhir+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Empty(factory.DhgRequests);
        Assert.Empty(factory.JwksRequests);
    }

    [Theory]
    [InlineData("false", true, "ACTIVE", HttpStatusCode.Forbidden, 1)]
    [InlineData("null", true, "ACTIVE", HttpStatusCode.Forbidden, 1)]
    [InlineData("true", false, "ACTIVE", HttpStatusCode.NotFound, 1)]
    [InlineData("true", true, "DELIVERED", HttpStatusCode.NotFound, 2)]
    public async Task Consent_and_current_pregnancy_are_checked_before_returning_data(
        string consent, bool active, string status, HttpStatusCode expected, int requests)
    {
        await using var factory = new CitizenApiFactory { Consent = consent, Active = active, RecordStatus = status };
        using var client = factory.CreateClient();
        using var request = factory.Search();
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(requests, factory.DhgRequests.Count);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task DHG_errors_are_not_replaced_by_fallback_data_or_DPoP_retries(int status)
    {
        await using var factory = new CitizenApiFactory { DhgError = (HttpStatusCode)status };
        using var client = factory.CreateClient();
        using var request = factory.Search();
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal((HttpStatusCode)status, response.StatusCode);
        Assert.Single(factory.DhgRequests);
    }

    [Fact]
    public async Task Disabled_forwarding_keeps_the_host_live_but_not_ready_and_never_calls_DHG()
    {
        await using var factory = new CitizenApiFactory(new() { ["HelsenorgeSts:Dhg:ForwardIncomingToken"] = "false" });
        using var client = factory.CreateClient();
        using var request = factory.Search();
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Empty(factory.DhgRequests);
        using var ready = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);
        using var live = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }

    [Theory]
    [InlineData("FacadeAuthentication:Mode", "HelseId")]
    [InlineData("HelseIdTestToken:Enabled", "true")]
    [InlineData("DevelopmentTestMode:Enabled", "true")]
    [InlineData("Dhg:Environment", "Production")]
    [InlineData("Dhg:BaseUrl", "https://other.test.nhn.no/api/maternity-record/v1/")]
    [InlineData("Dhg:BaseUrl", "https://hn.maternity-record.hit.nhn.no/api/maternity-record/v1/")]
    [InlineData("Dhg:BaseUrl", "https://maternity-record.hit.test.nhn.no/api/maternity-record/v1/?redirect=other")]
    [InlineData("Dhg:StatusPath", "../history")]
    [InlineData("HelsenorgeSts:Audience", "")]
    [InlineData("HelsenorgeSts:Issuer", "")]
    [InlineData("HelsenorgeSts:Dhg:Audience", "other")]
    [InlineData("HelsenorgeSts:JwksUri", "http://eksternapi.hn2.test.nhn.no/jwk")]
    [InlineData("HelsenorgeSts:JwksUri", "https://eksternapi.helsenorge.no/sts/oidcprov/v3/jwk")]
    [InlineData("HelsenorgeSts:PublicJwks", "{}")]
    [InlineData("urls", "http://0.0.0.0:5384")]
    [InlineData("ReverseProxy:ForwardedHeadersEnabled", "true")]
    [InlineData("PatientContext:PatientIdHmacKey", "")]
    public void Unsafe_configuration_is_rejected_at_startup(string key, string value)
    {
        using var factory = new CitizenApiFactory(new() { [key] = value });
        Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Empty(factory.DhgRequests);
    }

    [Fact]
    public void Production_host_is_rejected()
    {
        using var factory = new CitizenApiFactory(environment: "Production");
        Assert.ThrowsAny<Exception>(() => factory.CreateClient());
    }

    [Fact]
    public async Task Separate_host_and_legacy_local_experiment_run_side_by_side()
    {
        await using var citizen = new CitizenApiFactory();
        await using var existing = new StsLocalFactory();
        using var citizenClient = citizen.CreateClient();
        using var existingClient = existing.CreateClient();
        using var citizenRequest = citizen.Search();
        using var existingRequest = existing.Search();
        using var citizenResponse = await citizenClient.SendAsync(citizenRequest, TestContext.Current.CancellationToken);
        using var existingResponse = await existingClient.SendAsync(existingRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, citizenResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, existingResponse.StatusCode);
        using var foreignToken = citizen.Search(token: existingRequest.Headers.Authorization!.Parameter);
        using var denied = await citizenClient.SendAsync(foreignToken, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Equal(2, citizen.DhgRequests.Count);
        Assert.Single(existing.Population.Requests);
    }

    [Fact]
    public async Task Signing_keys_rotate_from_the_fixed_JWKS_endpoint()
    {
        await using var factory = new CitizenApiFactory();
        using var client = factory.CreateClient();
        using var first = factory.Search();
        using var firstResponse = await client.SendAsync(first, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        var manager = factory.Services.GetRequiredService<IConfigurationManager<OpenIdConnectConfiguration>>();
        factory.RotateKey();
        // Unknown kid triggers the real JwtBearer/IdentityModel refresh path.
        using var rotated = factory.Search();
        using var initial = await client.SendAsync(rotated, TestContext.Current.CancellationToken);
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var configuration = await manager.GetConfigurationAsync(TestContext.Current.CancellationToken);
            if (configuration.SigningKeys.Any(key => key.KeyId == factory.KeyId)) break;
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        using var retry = factory.Search();
        using var response = await client.SendAsync(retry, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, factory.JwksRequests.Count);
        Assert.All(factory.JwksRequests, uri => Assert.Equal(CitizenApiFactory.JwksUri, uri));
        using var oldKey = factory.Search(token: first.Headers.Authorization!.Parameter);
        using var oldResponse = await client.SendAsync(oldKey, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, oldResponse.StatusCode);
    }

    [Fact]
    public async Task JWKS_failure_fails_closed_without_source_access()
    {
        await using var factory = new CitizenApiFactory { JwksFailure = true };
        using var client = factory.CreateClient();
        using var request = factory.Search();
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(factory.DhgRequests);
    }

    [Fact]
    public async Task Staging_hides_Swagger_unless_enabled()
    {
        await using var factory = new CitizenApiFactory(environment: "Staging");
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/swagger/index.html", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var spec = await client.GetAsync("/swagger/v1/swagger.json", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, spec.StatusCode);
    }

    [Fact]
    public async Task Staging_Swagger_documents_and_enforces_the_citizen_bearer_flow()
    {
        await using var factory = new CitizenApiFactory(new() { ["Swagger:PublicTestDocumentation"] = "true" }, "Staging");
        using var client = factory.CreateClient();
        var ct = TestContext.Current.CancellationToken;
        using var ui = await client.GetAsync("/swagger/index.html", ct);
        ui.EnsureSuccessStatusCode();
        Assert.Equal("no-store", ui.Headers.CacheControl?.ToString());
        Assert.Contains("connect-src 'self'", Assert.Single(ui.Headers.GetValues("Content-Security-Policy")));
        using var spec = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json", ct));
        var root = spec.RootElement;
        var scheme = root.GetProperty("components").GetProperty("securitySchemes").GetProperty("HelsenorgeSts");
        Assert.Equal("bearer", scheme.GetProperty("scheme").GetString());
        var paths = root.GetProperty("paths");
        Assert.False(paths.GetProperty("/fhir/metadata").GetProperty("get").TryGetProperty("security", out _));
        foreach (var resource in new[] { "Patient", "Observation", "Encounter", "CareTeam" })
        {
            var post = paths.GetProperty($"/fhir/{resource}/_search").GetProperty("post");
            Assert.True(post.GetProperty("security")[0].TryGetProperty("HelsenorgeSts", out _));
            var form = post.GetProperty("requestBody").GetProperty("content").GetProperty("application/x-www-form-urlencoded");
            Assert.True(form.GetProperty("schema").GetProperty("properties")
                .TryGetProperty(resource == "Patient" ? "identifier" : "patient.identifier", out _));
        }
        using var metadata = JsonDocument.Parse(await client.GetStringAsync("/fhir/metadata", ct));
        Assert.StartsWith("https://", metadata.RootElement.GetProperty("url").GetString());
        using var missing = factory.Search();
        missing.Headers.Authorization = null;
        using var denied = await client.SendAsync(missing, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Empty(factory.JwksRequests);
        Assert.Empty(factory.DhgRequests);
        var token = factory.Token();
        using var valid = factory.Search(token: token);
        using var result = await client.SendAsync(valid, ct);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.Equal(2, factory.DhgRequests.Count);
        Assert.All(factory.DhgRequests, outgoing => Assert.True(outgoing.Token == token));
    }
}

internal sealed class CitizenApiFactory(Dictionary<string, string?>? settings = null, string environment = "Development")
    : WebApplicationFactory<CitizenProgram>
{
    internal const string Patient = "01019012345";
    internal const string RecordId = "0f0b2f66-34f2-490b-a089-aaa6aa4c9825";
    internal const string JwksUri = "https://eksternapi.hn2.test.nhn.no/sts/oidcprov/v3/jwk";
    internal const string Audience = "nhn:maternity-record";
    private RsaSecurityKey signingKey = Key();
    internal string KeyId => signingKey.KeyId;
    internal List<(string Path, string? Scheme, string? Token, bool HasPractitionerHeaders, string Host)> DhgRequests { get; } = [];
    internal System.Collections.Concurrent.ConcurrentBag<string> JwksRequests { get; } = [];
    internal string Consent { get; init; } = "true";
    internal bool Active { get; init; } = true;
    internal string RecordStatus { get; init; } = "ACTIVE";
    internal HttpStatusCode? DhgError { get; init; }
    internal bool JwksFailure { get; init; }
    private string ExpectedJwksUri => settings?.GetValueOrDefault("HelsenorgeSts:JwksUri") ?? JwksUri;
    private string ExpectedDhgHost => new Uri(settings?.GetValueOrDefault("Dhg:BaseUrl") ??
        "https://maternity-record.hit.test.nhn.no/api/maternity-record/v1/").Host;
    internal void RotateKey() => signingKey = Key();

    internal string Token(Action<Dictionary<string, object>>? change = null)
    {
        var now = DateTimeOffset.UtcNow;
        var claims = new Dictionary<string, object>
        {
            ["iss"] = "sikkerhet.helsenorge.no", ["aud"] = Audience,
            ["sub"] = Patient, ["act_sub"] = Patient, ["act_type"] = "segselv",
            ["scp"] = "digitalthelsekortgravide", ["iat"] = now.ToUnixTimeSeconds(),
            ["nbf"] = now.AddSeconds(-1).ToUnixTimeSeconds(), ["exp"] = now.AddMinutes(1).ToUnixTimeSeconds()
        };
        change?.Invoke(claims);
        return new JsonWebTokenHandler().CreateToken(JsonSerializer.Serialize(claims),
            new SigningCredentials(signingKey, SecurityAlgorithms.RsaSha256));
    }

    internal HttpRequestMessage Search(string resource = "Patient", string? token = null) => new(HttpMethod.Post, $"/fhir/{resource}/_search")
    {
        Headers = { Authorization = new AuthenticationHeaderValue("Bearer", token ?? Token()) },
        Content = new FormUrlEncodedContent(new Dictionary<string, string>
        { [resource == "Patient" ? "identifier" : "patient.identifier"] = Patient })
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        var values = new Dictionary<string, string?>
        {
            // Use the published host defaults for issuer, audience, JWKS, forwarding and DHG paths.
            // Exercise the configured audience for both ingress and downstream validation.
            ["FacadeAuthentication:Mode"] = "HelsenorgeSts",
            ["HelsenorgeSts:PublicJwks"] = "", ["HelsenorgeSts:Dhg:Audience"] = "",
            ["PatientContext:PatientIdHmacKey"] = ProductionSwaggerFactory.PatientIdHmacKey,
            ["Dhg:Environment"] = "Test", ["Dhg:MaxTransientRetries"] = "0",
            ["DevelopmentTestMode:Enabled"] = "false", ["HelseIdTestToken:Enabled"] = "false",
            ["HelseIdTestToken:AllowAnonymousHosting"] = "false", ["HelseIdTestToken:AllowAuthenticatedHosting"] = "false",
            ["ReverseProxy:ForwardedHeadersEnabled"] = "false", ["urls"] = "http://127.0.0.1:5384",
            ["HTTP_PORTS"] = "", ["HTTPS_PORTS"] = ""
        };
        if (settings is not null) foreach (var pair in settings) values[pair.Key] = pair.Value;
        foreach (var pair in values) builder.UseSetting(pair.Key, pair.Value);
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IStartupFilter>(new StsRemoteAddressFilter(IPAddress.Loopback));
            services.ConfigureAll<HttpClientFactoryOptions>(options => options.HttpMessageHandlerBuilderActions.Add(handler =>
                handler.PrimaryHandler = new SyntheticNetwork(this)));
        });
    }

    private static RsaSecurityKey Key()
    {
        using var rsa = RSA.Create(2048);
        return new RsaSecurityKey(rsa.ExportParameters(true)) { KeyId = Guid.NewGuid().ToString("N") };
    }

    private sealed class SyntheticNetwork(CitizenApiFactory factory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsoluteUri == factory.ExpectedJwksUri)
            {
                factory.JwksRequests.Add(request.RequestUri.AbsoluteUri);
                Assert.Null(request.Headers.Authorization);
                if (factory.JwksFailure) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                using var rsa = RSA.Create();
                rsa.ImportParameters(factory.signingKey.Parameters);
                var key = JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(rsa.ExportParameters(false)) { KeyId = factory.KeyId });
                return Task.FromResult(Json(JsonSerializer.Serialize(new { keys = new[] { key } })));
            }
            Assert.Equal(factory.ExpectedDhgHost, request.RequestUri.Host);
            factory.DhgRequests.Add((request.RequestUri.AbsolutePath, request.Headers.Authorization?.Scheme,
                request.Headers.Authorization?.Parameter, new[] { "DPoP", "nhn-source-system", "nhn-patient-nin", "nhn-user-role", "nhn-treatment-facility-name" }.Any(request.Headers.Contains), request.RequestUri.Host));
            Assert.True(Guid.TryParse(request.Headers.GetValues("nhn-event-id").Single(), out _));
            if (factory.DhgError is { } error)
            {
                var response = new HttpResponseMessage(error);
                response.Headers.TryAddWithoutValidation("DPoP-Nonce", "irrelevant-to-citizen");
                return Task.FromResult(response);
            }
            Assert.Contains(request.RequestUri.AbsolutePath, new[]
            {
                "/api/maternity-record/v1/status/",
                "/api/maternity-record/v1/record/" + RecordId
            });
            return Task.FromResult(request.RequestUri.AbsolutePath.EndsWith("/status/", StringComparison.Ordinal)
                ? Json($$"""{"hasGivenConsent":{{factory.Consent}},"hasActiveMaternityRecord":{{factory.Active.ToString().ToLowerInvariant()}},"deceased":false,"latestRecordId":"{{RecordId}}"}""")
                : Json(JsonSerializer.Serialize(new
                {
                    metadata = new { recordId = RecordId, recordStatus = new { status = factory.RecordStatus } },
                    mother = new { needsLanguageInterpreter = (bool?)null }
                })));
        }
        private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
        { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
    }
}
