using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PopulationDataFacade.Core;
using Xunit;

namespace PopulationDataFacade.IntegrationTests;

public sealed class PostSearchIncludeTests(FhirFacadeFactory factory) : IClassFixture<FhirFacadeFactory>
{
    [Theory]
    [InlineData("Observation", null)]
    [InlineData("Observation", "")]
    [InlineData("Observation", " \t ")]
    [InlineData("Encounter", null)]
    [InlineData("Encounter", "")]
    [InlineData("Encounter", " \t ")]
    [InlineData("CareTeam", null)]
    [InlineData("CareTeam", "")]
    [InlineData("CareTeam", " \t ")]
    public async Task Omitted_or_blank_include_returns_only_matching_resources(string resource, string? include)
    {
        var service = new CountingService();
        await using var configured = WithService(service);
        using var client = configured.CreateClient();
        using var request = include is null
            ? FhirApiTests.Search(resource)
            : FhirApiTests.Search(resource, ("_include", include));
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, service.Calls);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var entries = json.RootElement.GetProperty("entry").EnumerateArray().ToArray();
        Assert.NotEmpty(entries);
        Assert.Equal(entries.Length, json.RootElement.GetProperty("total").GetInt32());
        Assert.All(entries, entry =>
        {
            Assert.Equal("match", entry.GetProperty("search").GetProperty("mode").GetString());
            Assert.Equal(resource, entry.GetProperty("resource").GetProperty("resourceType").GetString());
        });
    }

    [Fact]
    public async Task Post_returns_mother_fetus_and_encounter_from_one_snapshot_with_resolvable_references()
    {
        var service = new CountingService();
        await using var configured = WithService(service);
        using var client = configured.CreateClient();
        using var request = FhirApiTests.Search("Observation",
            ("_include", ""),
            ("_include", "Observation:subject"), ("_include", "Observation:focus"),
            ("_include", "Observation:encounter"), ("_include", "Observation:subject"),
            ("_include", " \t "));
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var entries = json.RootElement.GetProperty("entry").EnumerateArray().ToArray();
        Assert.Equal(1, service.Calls);
        Assert.Equal(json.RootElement.GetProperty("total").GetInt32(),
            entries.Count(entry => entry.GetProperty("search").GetProperty("mode").GetString() == "match"));
        Assert.Equal(3, entries.Count(entry => entry.GetProperty("search").GetProperty("mode").GetString() == "include"));
        Assert.Equal(entries.Length, entries.Select(entry => entry.GetProperty("fullUrl").GetString()).Distinct().Count());
        var fetalEntry = Assert.Single(entries, entry => entry.GetProperty("resource").GetProperty("id").GetString() == "obs-fetal-heart-rate");
        var observation = fetalEntry.GetProperty("resource");
        foreach (var reference in new[] { observation.GetProperty("subject"), observation.GetProperty("focus")[0], observation.GetProperty("encounter") })
        {
            var absolute = new Uri(new Uri(fetalEntry.GetProperty("fullUrl").GetString()!),
                "../" + reference.GetProperty("reference").GetString()).AbsoluteUri;
            Assert.Single(entries, entry => entry.GetProperty("fullUrl").GetString() == absolute);
        }
    }

    [Theory]
    [InlineData("Encounter", "Encounter:patient")]
    [InlineData("CareTeam", "CareTeam:patient")]
    public async Task Other_clinical_searches_can_include_the_mother(string resource, string include)
    {
        using var client = factory.CreateClient();
        using var request = FhirApiTests.Search(resource, ("_include", include));
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var included = Assert.Single(json.RootElement.GetProperty("entry").EnumerateArray(),
            entry => entry.GetProperty("search").GetProperty("mode").GetString() == "include");
        Assert.Equal("Patient", included.GetProperty("resource").GetProperty("resourceType").GetString());
    }

    [Theory]
    [InlineData("Observation", "_include", "*")]
    [InlineData("Observation", "_include", "Observation:focus,Observation:subject")]
    [InlineData("Observation", "_include", "Patient:link")]
    [InlineData("Observation", "_include:iterate", "Observation:focus")]
    [InlineData("Observation", "_revinclude", "Observation:focus")]
    [InlineData("Patient", "_include", "Observation:focus")]
    [InlineData("Encounter", "_include", "Observation:subject")]
    public async Task Unsupported_inclusions_fail_before_reading_the_source(string resource, string parameter, string value)
    {
        var service = new CountingService();
        await using var configured = WithService(service);
        using var client = configured.CreateClient();
        using var request = FhirApiTests.Search(resource, ("_include", ""), (parameter, value));
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, service.Calls);
    }

    [Fact]
    public async Task Empty_search_does_not_include_unrelated_patients()
    {
        using var client = factory.CreateClient();
        using var request = FhirApiTests.Search("Observation", ("code", "urn:test|unknown"),
            ("_include", "Observation:subject"), ("_include", "Observation:focus"));
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, json.RootElement.GetProperty("total").GetInt32());
        Assert.False(json.RootElement.TryGetProperty("entry", out _));
    }

    [Theory]
    [InlineData("/fhir/Patient/patient-1", "GET")]
    [InlineData("/fhir/Observation?patient=patient-1", "GET")]
    [InlineData("/fhir/Encounter?patient=patient-1", "GET")]
    [InlineData("/fhir/CareTeam?patient=patient-1", "GET")]
    [InlineData("/test/patient-context/synthetic_1", "POST")]
    public async Task Retired_routes_are_not_available_even_in_local_test_mode(string path, string method)
    {
        await using var local = new DevelopmentTestModeFactory();
        using var client = local.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private WebApplicationFactory<Program> WithService(CountingService service) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IPopulationDataService>();
            services.AddSingleton<IPopulationDataService>(service);
        }));

    private sealed class CountingService : IPopulationDataService
    {
        public int Calls { get; private set; }
        public Task<PopulationSnapshot> GetSnapshotAsync(PatientRequestContext context, CancellationToken cancellationToken)
        {
            Calls++;
            return new FixedPopulationDataService().GetSnapshotAsync(context, cancellationToken);
        }
    }
}
