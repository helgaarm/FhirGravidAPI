using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PopulationDataFacade.Core;
using PopulationDataFacade.Infrastructure.Dhg;
using Xunit;

namespace PopulationDataFacade.IntegrationTests;

public sealed class ObservationCodeSearchTests(FhirFacadeFactory factory) : IClassFixture<FhirFacadeFactory>
{
    private const string ThreeCodes = "http://loinc.org|18185-9,http://loinc.org|85354-9,http://loinc.org|29463-7";

    [Fact]
    public async Task Combined_search_returns_three_types_and_includes_from_one_DHG_record_read()
    {
        var dhg = new CountingDhgClient();
        await using var configured = WithDhg(dhg);
        using var client = configured.CreateClient();
        using var request = FhirApiTests.Search("Observation", ("code", ThreeCodes),
            ("_include", "Observation:subject"), ("_include", "Observation:encounter"));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("searchset", json.RootElement.GetProperty("type").GetString());
        Assert.Equal(6, json.RootElement.GetProperty("total").GetInt32());
        var entries = json.RootElement.GetProperty("entry").EnumerateArray().ToArray();
        var matches = entries.Where(entry => entry.GetProperty("search").GetProperty("mode").GetString() == "match").ToArray();
        Assert.Equal(6, matches.Length);
        foreach (var code in new[] { "18185-9", "85354-9", "29463-7" })
            Assert.Equal(2, matches.Count(entry => entry.GetProperty("resource").GetProperty("code").GetProperty("coding")
                .EnumerateArray().Any(coding => coding.GetProperty("system").GetString() == PopulationCodes.Loinc &&
                    coding.GetProperty("code").GetString() == code)));
        Assert.Equal(3, entries.Count(entry => entry.GetProperty("search").GetProperty("mode").GetString() == "include"));
        Assert.Equal(entries.Length, entries.Select(entry => entry.GetProperty("fullUrl").GetString()).Distinct().Count());
        Assert.Equal(1, dhg.StatusCalls);
        Assert.Equal(1, dhg.RecordCalls);
    }

    [Theory]
    [InlineData(null, 7)]
    [InlineData("", 7)]
    [InlineData(" \t ", 7)]
    [InlineData("http://loinc.org|29463-7", 2)]
    [InlineData(ThreeCodes, 6)]
    [InlineData(ThreeCodes + ",http://loinc.org|29463-7,http://snomed.info/sct|27113001", 6)]
    [InlineData("urn:test|unknown,http://loinc.org|29463-7", 2)]
    [InlineData("urn:test|unknown,urn:wrong|29463-7", 0)]
    public async Task Code_lists_preserve_single_blank_unknown_and_duplicate_behavior(string? code, int expectedTotal)
    {
        var dhg = new CountingDhgClient();
        await using var configured = WithDhg(dhg);
        using var client = configured.CreateClient();
        using var request = code is null ? FhirApiTests.Search("Observation") : FhirApiTests.Search("Observation", ("code", code));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(expectedTotal, json.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(1, dhg.StatusCalls);
        Assert.Equal(1, dhg.RecordCalls);
    }

    [Fact]
    public async Task Combined_codes_can_be_restricted_by_category_and_date()
    {
        var dhg = new CountingDhgClient();
        await using var configured = WithDhg(dhg);
        using var client = configured.CreateClient();
        using var request = FhirApiTests.Search("Observation", ("code", ThreeCodes),
            ("category", "vital-signs"), ("date", "ge2026-01-18"));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2, json.RootElement.GetProperty("total").GetInt32());
        Assert.All(json.RootElement.GetProperty("entry").EnumerateArray(), entry =>
            Assert.Equal("2026-01-20", entry.GetProperty("resource").GetProperty("effectiveDateTime").GetString()));
    }

    [Theory]
    [InlineData(",http://loinc.org|18185-9")]
    [InlineData("http://loinc.org|18185-9,")]
    [InlineData("http://loinc.org|18185-9,,http://loinc.org|29463-7")]
    [InlineData("http://loinc.org|18185-9, \t ")]
    [InlineData("18185-9")]
    [InlineData("http://loinc.org|18185-9,sensitive-marker")]
    [InlineData("|18185-9")]
    [InlineData("http://loinc.org|")]
    [InlineData("http://loinc.org|18185-9,|29463-7")]
    [InlineData("http://loinc.org|18185-9,http://loinc.org|")]
    [InlineData("http://loinc.org||18185-9")]
    [InlineData(@"http://loinc.org|18185-9\")]
    [InlineData(@"http://loinc.org|18185-9\q")]
    [InlineData("http://loinc.org|18185-9$other")]
    public async Task Malformed_tokens_fail_before_DHG_access(string code)
    {
        var dhg = new CountingDhgClient();
        await using var configured = WithDhg(dhg);
        using var client = configured.CreateClient();
        using var request = FhirApiTests.Search("Observation", ("code", code));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/fhir+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var json = JsonDocument.Parse(body);
        Assert.Equal("OperationOutcome", json.RootElement.GetProperty("resourceType").GetString());
        Assert.DoesNotContain("sensitive-marker", body);
        Assert.Equal(0, dhg.StatusCalls);
        Assert.Equal(0, dhg.RecordCalls);
    }

    [Fact]
    public async Task Repeated_code_parameters_remain_unsupported_and_do_not_become_OR()
    {
        var dhg = new CountingDhgClient();
        await using var configured = WithDhg(dhg);
        using var client = configured.CreateClient();
        using var request = FhirApiTests.Search("Observation",
            ("code", "http://loinc.org|18185-9"), ("code", "http://loinc.org|29463-7"));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, dhg.StatusCalls);
        Assert.Equal(0, dhg.RecordCalls);
    }

    [Theory]
    [InlineData(@"urn:test|a\,b,urn:test|other", "urn:test", "a,b")]
    [InlineData(@"urn:test|a\|b,urn:test|other", "urn:test", "a|b")]
    [InlineData(@"urn:test|a\\b,urn:test|other", "urn:test", @"a\b")]
    [InlineData(@"urn:test|a\$b,urn:test|other", "urn:test", "a$b")]
    [InlineData(@"urn:test\,one|value,urn:test|other", "urn:test,one", "value")]
    [InlineData(@"urn:test\|one|value,urn:test|other", "urn:test|one", "value")]
    [InlineData(@"urn:test|a\\,urn:test|other", "urn:test", @"a\")]
    [InlineData("urn:test|a%2Cb,urn:test|other", "urn:test", "a%2Cb")]
    public async Task Fhir_escapes_are_interpreted_after_form_decoding(string query, string system, string code)
    {
        await using var configured = WithService(new EscapedCodeService(new PopulationCode(system, code, "Synthetic")));
        using var client = configured.CreateClient();
        using var request = FhirApiTests.Search("Observation", ("code", query));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, json.RootElement.GetProperty("total").GetInt32());
        var coding = json.RootElement.GetProperty("entry")[0].GetProperty("resource").GetProperty("code").GetProperty("coding")[0];
        Assert.Equal(system, coding.GetProperty("system").GetString());
        Assert.Equal(code, coding.GetProperty("code").GetString());
    }

    private WebApplicationFactory<Program> WithDhg(CountingDhgClient dhg) =>
        WithService(new DhgPopulationDataService(dhg, new DhgPopulationSnapshotFactory()));

    private WebApplicationFactory<Program> WithService(IPopulationDataService service) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IPopulationDataService>();
            services.AddSingleton(service);
        }));

    private sealed class EscapedCodeService(PopulationCode code) : IPopulationDataService
    {
        public Task<PopulationSnapshot> GetSnapshotAsync(PatientRequestContext context, CancellationToken cancellationToken) =>
            Task.FromResult(new PopulationSnapshot(new PopulationPatient(context.LogicalId, null, null, null),
                [new PopulationObservation("escaped", code, new BooleanValue(false), "survey", null)], [], null, true));
    }

    private sealed class CountingDhgClient : IDhgClient
    {
        private const string RecordId = "0f0b2f66-34f2-490b-a089-aaa6aa4c9825";
        public int StatusCalls { get; private set; }
        public int RecordCalls { get; private set; }

        public Task<DhgStatusResponse> GetStatusAsync(PatientRequestContext context, CancellationToken cancellationToken)
        {
            StatusCalls++;
            return Task.FromResult(new DhgStatusResponse
            {
                HasGivenConsent = true, HasActiveMaternityRecord = true, LatestRecordId = RecordId
            });
        }

        public Task<DhgMaternityRecord> GetRecordAsync(string recordId, PatientRequestContext context, CancellationToken cancellationToken)
        {
            RecordCalls++;
            Assert.Equal(RecordId, recordId);
            return Task.FromResult(new DhgMaternityRecord
            {
                Metadata = new DhgRecordMetadata
                {
                    RecordId = RecordId, RecordStatus = new DhgRecordStatus { Status = "ACTIVE" }
                },
                AntenatalAppointments =
                [
                    new()
                    {
                        Metadata = new DhgResourceMetadata { Id = "appointment-1" },
                        AppointmentDate = new DateOnly(2026, 1, 16), PregnancyWeek = 20,
                        MotherWeight = 67, BloodPressure = "118/76", Edema = 0
                    },
                    new()
                    {
                        Metadata = new DhgResourceMetadata { Id = "appointment-2" },
                        AppointmentDate = new DateOnly(2026, 1, 20), PregnancyWeek = 21,
                        MotherWeight = 68, BloodPressure = "120/80"
                    }
                ]
            });
        }
    }
}
