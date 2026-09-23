using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using PopulationDataFacade.Infrastructure.Dhg;
using PopulationDataFacade.Infrastructure.HelseId;
using Xunit;

namespace PopulationDataFacade.IntegrationTests;

public sealed class AuthenticatedTestHostingTests
{
    [Theory]
    [InlineData("Production", "Test", false, true)]
    [InlineData("Development", "Test", false, true)]
    [InlineData("Staging", "Production", false, true)]
    [InlineData("Staging", "Test", true, true)]
    [InlineData("Staging", "Test", false, false)]
    public void Hosted_test_tokens_reject_unsafe_or_incomplete_configuration(
        string environment, string dhgEnvironment, bool anonymous, bool enabled)
    {
        using var original = new RealGatewayAuthenticationFactory();
        using var factory = Configure(original, environment, dhgEnvironment, anonymous, enabled);

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());

        Assert.Contains("AllowAuthenticatedHosting requires Staging", exception.Message);
    }

    [Theory]
    [InlineData("/fhir/Patient/patient-1")]
    [InlineData("/swagger/v1/swagger.json")]
    [InlineData("/openapi/v1.json")]
    public async Task Hosted_test_tokens_preserve_incoming_authentication(string path)
    {
        await using var original = new RealGatewayAuthenticationFactory();
        await using var factory = Configure(original);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(response.Headers.WwwAuthenticate, challenge => challenge.Scheme == "DPoP");
    }

    [Fact]
    public async Task Hosted_test_tokens_start_without_private_JWKs_and_accept_a_valid_gateway_identity()
    {
        await using var original = new RealGatewayAuthenticationFactory();
        await using var factory = Configure(original);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/openapi/v1.json");
        request.Headers.TryAddWithoutValidation("Authorization", "DPoP " + original.CreateAccessToken());
        request.Headers.TryAddWithoutValidation("X-Auth-Gateway-Secret", RealGatewayAuthenticationFactory.SharedSecret);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        Assert.IsType<HelseIdTestTokenAuthorizationProvider>(
            scope.ServiceProvider.GetRequiredService<IDhgAuthorizationProvider>());
    }

    [Theory]
    [InlineData("missing-gateway")]
    [InlineData("wrong-audience")]
    [InlineData("invalid-signature")]
    public async Task Hosted_test_tokens_do_not_bypass_gateway_or_JWT_validation(string scenario)
    {
        await using var original = new RealGatewayAuthenticationFactory();
        await using var factory = Configure(original);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/openapi/v1.json");
        request.Headers.TryAddWithoutValidation("Authorization", "DPoP " + original.CreateAccessToken(scenario));
        if (scenario != "missing-gateway")
            request.Headers.TryAddWithoutValidation("X-Auth-Gateway-Secret", RealGatewayAuthenticationFactory.SharedSecret);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("/swagger/index.html")]
    [InlineData("/swagger/index.js")]
    [InlineData("/swagger/index.css")]
    [InlineData("/swagger/test-auth.js")]
    [InlineData("/swagger/v1/swagger.json")]
    [InlineData("/openapi/v1.json")]
    public async Task Public_test_documentation_loads_without_credentials(string path)
    {
        await using var original = new RealGatewayAuthenticationFactory();
        await using var factory = Configure(original, publicSwagger: true);
        using var client = factory.CreateClient();
        using var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("synthetic-test-auth-key", body);
        if (path == "/swagger/index.html") Assert.Contains("/swagger/test-auth.js", body);
        if (path == "/swagger/index.js") Assert.Contains("fhirSwagger.authorize", body);
    }

    [Theory]
    [InlineData("/fhir/Patient/patient-1")]
    [InlineData("/fhir/Observation")]
    [InlineData("/test/patient-context/synthetic")]
    public async Task Public_documentation_does_not_open_clinical_or_test_support_operations(string path)
    {
        await using var original = new RealGatewayAuthenticationFactory();
        await using var factory = Configure(original, publicSwagger: true);
        using var client = factory.CreateClient();
        using var response = path.StartsWith("/test/", StringComparison.Ordinal)
            ? await client.PostAsync(path, null, TestContext.Current.CancellationToken)
            : await client.GetAsync(path, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public void Public_test_documentation_cannot_be_enabled_in_production()
    {
        using var original = new RealGatewayAuthenticationFactory();
        using var factory = original.WithWebHostBuilder(builder =>
            builder.UseSetting("Swagger:PublicTestDocumentation", "true"));
        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("PublicTestDocumentation requires explicit Staging", exception.Message);
    }

    internal static WebApplicationFactory<Program> Configure(
        RealGatewayAuthenticationFactory original,
        string environment = "Staging",
        string dhgEnvironment = "Test",
        bool anonymous = false,
        bool enabled = true,
        bool publicSwagger = false) => original.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("Swagger:PublicTestDocumentation", publicSwagger.ToString());
            builder.UseSetting("Dhg:Environment", dhgEnvironment);
            builder.UseSetting("DevelopmentTestMode:Enabled", anonymous.ToString());
            builder.UseSetting("HelseId:ClientAssertionJwk", "");
            builder.UseSetting("HelseId:DPoPJwk", "");
            builder.UseSetting("HelseIdTestToken:Enabled", enabled.ToString());
            builder.UseSetting("HelseIdTestToken:AllowAuthenticatedHosting", "true");
            builder.UseSetting("HelseIdTestToken:AuthKey", "synthetic-test-auth-key");
            builder.UseSetting("HelseIdTestToken:OrgnrParent", "123456789");
            builder.UseSetting("HelseIdTestToken:OrgnrChild", "987654321");
            builder.UseSetting("HelseIdTestToken:PractitionerNationalIdentityNumber", "12345678901");
            builder.UseSetting("HelseIdTestToken:PractitionerHprNumber", "1234567");
            builder.UseSetting("HelseIdTestToken:PractitionerName", "Synthetic practitioner");
            builder.UseSetting("HelseIdTestToken:UserRoleCode", "LE");
            builder.UseSetting("HelseIdTestToken:TreatmentFacilityName", "Synthetic test facility");
        });
}
