using Hl7.Fhir.Model;
using PopulationDataFacade.Core;
using Xunit;

namespace PopulationDataFacade.Tests;

public sealed class SearchBundleTests
{
    private readonly FhirPopulationMapper mapper = new();
    private static readonly Uri ServiceBase = new("https://facade.example/");

    [Fact]
    public void Twins_and_repeated_findings_resolve_inside_one_bundle_without_counting_includes()
    {
        var snapshot = Snapshot();
        var observations = mapper.MapObservations(snapshot);
        var includes = mapper.IncludedSearchResources(snapshot, observations,
            new HashSet<string> { "Observation:subject", "Observation:focus", "Observation:encounter" });
        var bundle = mapper.SearchBundle(observations, ServiceBase, includes.Concat(includes));

        Assert.Equal(3, bundle.Total);
        Assert.Equal(7, bundle.Entry.Count); // Three findings, mother, two fetuses, one encounter.
        Assert.Equal(bundle.Entry.Count, bundle.Entry.Select(entry => entry.FullUrl).Distinct().Count());
        Assert.Equal(4, bundle.Entry.Count(entry => entry.Search?.Mode == Bundle.SearchEntryMode.Include));
        foreach (var entry in bundle.Entry.Where(entry => entry.Resource is Observation))
        {
            var observation = Assert.IsType<Observation>(entry.Resource);
            foreach (var reference in observation.Focus.Append(observation.Subject).Append(observation.Encounter))
            {
                Assert.NotNull(reference);
                Assert.NotNull(entry.FullUrl);
                var fullUrl = new Uri(new Uri(entry.FullUrl), "../" + reference.Reference).AbsoluteUri;
                Assert.Single(bundle.Entry, target => target.FullUrl == fullUrl);
            }
        }
        Assert.Equal("Patient/mother-1", observations[0].Subject?.Reference);
        Assert.Equal("Patient/fetus-1", Assert.Single(observations[0].Focus).Reference);
        Assert.Equal("Patient/fetus-2", Assert.Single(observations[1].Focus).Reference);
    }

    [Fact]
    public void Includes_follow_filtered_matches_and_do_not_list_unreferenced_fetuses()
    {
        var snapshot = Snapshot();
        var matches = mapper.MapObservations(snapshot,
            new PopulationObservationSearch(Date: new PopulationDateSearch(
                PopulationDateComparison.GreaterThanOrEqual, new DateOnly(2026, 2, 1))));
        var included = mapper.IncludedSearchResources(snapshot, matches,
            new HashSet<string> { "Observation:subject", "Observation:focus" });

        Assert.Single(matches);
        Assert.Equal(new[] { "mother-1", "fetus-1" }, included.Select(resource => resource.Id));
        Assert.DoesNotContain(included, resource => resource.Id == "fetus-2");
        Assert.Empty(mapper.IncludedSearchResources(snapshot, [],
            new HashSet<string> { "Observation:subject", "Observation:focus" }));
    }

    [Fact]
    public void Missing_fetal_identity_does_not_create_a_focus_or_included_fetus()
    {
        var snapshot = Snapshot();
        snapshot = snapshot with
        {
            Observations = [snapshot.Observations[0] with { FocusPatientId = null }],
            Fetuses = []
        };
        var matches = mapper.MapObservations(snapshot);
        var included = mapper.IncludedSearchResources(snapshot, matches,
            new HashSet<string> { "Observation:focus", "Observation:subject" });

        Assert.Empty(Assert.Single(matches).Focus);
        Assert.Equal("mother-1", Assert.Single(included).Id);
    }

    [Fact]
    public void A_requested_reference_outside_the_snapshot_is_rejected()
    {
        var snapshot = Snapshot();
        var matches = mapper.MapObservations(snapshot);
        snapshot = snapshot with { Fetuses = [] };

        var exception = Assert.Throws<PopulationDataException>(() =>
            mapper.IncludedSearchResources(snapshot, matches, new HashSet<string> { "Observation:focus" }));
        Assert.Contains("current pregnancy snapshot", exception.Message);
    }

    [Fact]
    public void Capability_statement_declares_searches_and_supported_inclusions_only()
    {
        var rest = Assert.Single(mapper.CapabilityStatement(ServiceBase).Rest);
        Assert.Contains("POST-only", rest.Documentation);
        foreach (var resource in rest.Resource)
        {
            Assert.Equal(CapabilityStatement.TypeRestfulInteraction.SearchType,
                Assert.Single(resource.Interaction).Code);
            Assert.DoesNotContain(resource.SearchParam, parameter => parameter.Name == "patient");
            Assert.NotNull(resource.Type);
            Assert.Equal(FhirSearchIncludes.For(resource.Type), resource.SearchInclude);
        }
    }

    private static PopulationSnapshot Snapshot()
    {
        var date = new EffectiveDate(new DateOnly(2026, 1, 1));
        var first = new PopulationObservation("finding-1", PopulationCodes.FetalHeartRate,
            new QuantityValue(140, "beats/min", PopulationCodes.Ucum, "/min"), "vital-signs", null,
            date, EncounterId: "visit-1", FocusPatientId: "fetus-1");
        return new PopulationSnapshot(
            new PopulationPatient("mother-1", null, null, null),
            [first, first with { Id = "finding-2", FocusPatientId = "fetus-2" },
                first with { Id = "finding-3", Effective = new EffectiveDate(new DateOnly(2026, 2, 1)) }],
            [new PopulationEncounter("visit-1", date.Value, null)], null, true,
            Fetuses: [new PopulationFetusPatient("fetus-1", null), new PopulationFetusPatient("fetus-2", null)]);
    }
}
