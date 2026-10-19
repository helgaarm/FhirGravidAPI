using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PopulationDataFacade.Core;
using PopulationDataFacade.Infrastructure.Dhg;
using PopulationDataFacade.Infrastructure.HelseId;
using Xunit;

namespace PopulationDataFacade.IntegrationTests;

public sealed class AnonymousTestHostingTests
{
    [Theory]
    [InlineData("Production", "Test", true, false, false)]
    [InlineData("Development", "Test", true, false, false)]
    [InlineData("Staging", "Production", true, false, false)]
    [InlineData("Staging", "Test", false, false, false)]
    [InlineData("Staging", "Test", true, true, false)]
    [InlineData("Staging", "Test", true, false, true)]
    public void Anonymous_hosting_requires_explicit_unmixed_Staging_test_configuration(
        string environment, string dhg, bool enabled, bool authenticated, bool development)
    {
        using var original = new RealGatewayAuthenticationFactory();
        using var hosted = Configure(original);
        using var factory = hosted.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("Dhg:Environment", dhg);
            builder.UseSetting("HelseIdTestToken:Enabled", enabled.ToString());
            builder.UseSetting("HelseIdTestToken:AllowAuthenticatedHosting", authenticated.ToString());
            builder.UseSetting("DevelopmentTestMode:Enabled", development.ToString());
        });
        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("AllowAnonymousHosting requires Staging", exception.Message);
    }

    [Theory]
    [InlineData("/swagger/index.html")]
    [InlineData("/swagger/index.js")]
    [InlineData("/swagger/v1/swagger.json")]
    [InlineData("/openapi/v1.json")]
    [InlineData("/fhir/metadata")]
    public async Task Swagger_and_metadata_work_without_credentials(string path)
    {
        await using var original = new RealGatewayAuthenticationFactory();
        await using var factory = Configure(original);
        using var client = factory.CreateClient();
        using var response = await client.GetAsync(path, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("fhirSwagger.authorize", body);
        Assert.DoesNotContain("/swagger/test-auth.js", body);
        Assert.DoesNotContain("synthetic-test-auth-key", body);
        using var scope = factory.Services.CreateScope();
        Assert.IsType<HelseIdTestTokenAuthorizationProvider>(scope.ServiceProvider.GetRequiredService<IDhgAuthorizationProvider>());
    }

    [Theory]
    [InlineData("Patient", "identifier")]
    [InlineData("Observation", "patient.identifier")]
    [InlineData("Encounter", "patient.identifier")]
    [InlineData("CareTeam", "patient.identifier")]
    public async Task Anonymous_POST_search_reaches_the_data_service_without_a_subject_token(string resource, string field)
    {
        await using var original = new RealGatewayAuthenticationFactory();
        var capture = new CapturingPopulationService();
        await using var factory = Configure(original).WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IPopulationDataService>();
            services.AddSingleton<IPopulationDataService>(capture);
        }));
        using var client = factory.CreateClient();
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { [field] = "01019012345" });
        using var response = await client.PostAsync($"/fhir/{resource}/_search", form, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(capture.Context);
        Assert.Empty(capture.Context.SubjectToken);
        Assert.NotEqual(capture.Context.NationalIdentityNumber, capture.Context.LogicalId);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("01019012345", body);
        using var json = JsonDocument.Parse(body);
        Assert.Equal("Bundle", json.RootElement.GetProperty("resourceType").GetString());
    }

    [Fact]
    public async Task Forwarded_https_scheme_is_used_in_metadata_and_bundle_references()
    {
        await using var original = new RealGatewayAuthenticationFactory();
        await using var hosted = Configure(original);
        await using var factory = hosted.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ReverseProxy:ForwardedHeadersEnabled", "true");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IPopulationDataService>();
                services.AddSingleton<IPopulationDataService, FixedPopulationDataService>();
            });
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("http://localhost")
        });
        client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        using var metadataResponse = await client.GetAsync("/fhir/metadata", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, metadataResponse.StatusCode);
        using var metadata = JsonDocument.Parse(await metadataResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("https://localhost/fhir/metadata", metadata.RootElement.GetProperty("url").GetString());

        using var form = new FormUrlEncodedContent(new KeyValuePair<string, string>[]
        {
            new("patient.identifier", "01019012345"),
            new("_include", "Observation:subject"),
            new("_include", "Observation:focus"),
            new("_include", "Observation:encounter")
        });
        using var response = await client.PostAsync("/fhir/Observation/_search", form, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var bundle = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var entries = bundle.RootElement.GetProperty("entry").EnumerateArray().ToArray();
        var urls = entries.Select(entry => entry.GetProperty("fullUrl").GetString()!).ToHashSet();
        Assert.All(urls, url => Assert.StartsWith("https://localhost/fhir/", url));
        var fetalObservation = entries.Single(entry => entry.GetProperty("resource").GetProperty("id").GetString() == "obs-fetal-heart-rate")
            .GetProperty("resource");
        foreach (var reference in new[] { fetalObservation.GetProperty("subject"), fetalObservation.GetProperty("focus")[0], fetalObservation.GetProperty("encounter") })
            Assert.Contains("https://localhost/fhir/" + reference.GetProperty("reference").GetString(), urls);
    }

    [Fact]
    public async Task Anonymous_search_still_validates_input_before_requesting_DHG()
    {
        await using var original = new RealGatewayAuthenticationFactory();
        await using var factory = Configure(original);
        using var client = factory.CreateClient();
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["identifier"] = "invalid" });
        using var response = await client.PostAsync("/fhir/Patient/_search", form, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static WebApplicationFactory<Program> Configure(RealGatewayAuthenticationFactory original) =>
        AuthenticatedTestHostingTests.Configure(original, publicSwagger: true).WithWebHostBuilder(builder =>
        {
            builder.UseSetting("HelseIdTestToken:AllowAuthenticatedHosting", "false");
            builder.UseSetting("HelseIdTestToken:AllowAnonymousHosting", "true");
        });

    private sealed class CapturingPopulationService : IPopulationDataService
    {
        public PatientRequestContext? Context { get; private set; }
        public Task<PopulationSnapshot> GetSnapshotAsync(PatientRequestContext context, CancellationToken cancellationToken)
        {
            Context = context;
            return new FixedPopulationDataService().GetSnapshotAsync(context, cancellationToken);
        }
    }
}
