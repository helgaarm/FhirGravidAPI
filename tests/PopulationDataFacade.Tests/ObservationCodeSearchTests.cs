using PopulationDataFacade.Core;
using Xunit;

namespace PopulationDataFacade.Tests;

public sealed class ObservationCodeSearchTests
{
    [Fact]
    public void Code_union_matches_supplemental_codings_once_and_preserves_repeated_measurements()
    {
        var results = new FhirPopulationMapper().MapObservations(Snapshot(), new PopulationObservationSearch(
            Codes: [Loinc("18185-9"), Loinc("85354-9"), Loinc("29463-7"),
                PopulationCodes.MotherWeight, Loinc("29463-7")]));

        Assert.Equal(["age", "pressure", "weight-1", "weight-2"], results.Select(result => result.Id));
    }

    [Fact]
    public void Category_and_date_restrict_the_entire_code_union()
    {
        var results = new FhirPopulationMapper().MapObservations(Snapshot(), new PopulationObservationSearch(
            Codes: [Loinc("18185-9"), Loinc("85354-9"), Loinc("29463-7")],
            CategoryCode: "vital-signs",
            Date: new PopulationDateSearch(PopulationDateComparison.GreaterThanOrEqual, new DateOnly(2026, 1, 18))));

        Assert.Equal(["pressure", "weight-2"], results.Select(result => result.Id));
    }

    [Fact]
    public void Unknown_tokens_do_not_broaden_the_search_and_system_must_match()
    {
        var mapper = new FhirPopulationMapper();
        var wrongSystem = new PopulationCode("urn:wrong-system", "29463-7", string.Empty);
        var unknown = Loinc("unknown");

        Assert.Empty(mapper.MapObservations(Snapshot(), new PopulationObservationSearch(Codes: [wrongSystem, unknown])));
        Assert.Equal(["age"], mapper.MapObservations(Snapshot(),
            new PopulationObservationSearch(Codes: [wrongSystem, unknown, Loinc("18185-9")])).Select(result => result.Id));
    }

    [Fact]
    public void Single_code_overload_still_matches_supplemental_codings()
    {
        var results = new FhirPopulationMapper().MapObservations(Snapshot(), Loinc("29463-7"));

        Assert.Equal(["weight-1", "weight-2"], results.Select(result => result.Id));
    }

    private static PopulationCode Loinc(string code) => new(PopulationCodes.Loinc, code, string.Empty);

    private static PopulationSnapshot Snapshot() => new(
        new PopulationPatient("patient-1", null, null, null),
        [
            new("age", PopulationCodes.GestationalAge, new QuantityValue(140, "days", PopulationCodes.Ucum, "d"),
                "survey", null, new EffectiveDate(new DateOnly(2026, 1, 20))),
            new("pressure", PopulationCodes.BloodPressure, null,
                "vital-signs", null, new EffectiveDate(new DateOnly(2026, 1, 20))),
            new("weight-1", PopulationCodes.MotherWeight, new QuantityValue(67, "kg", PopulationCodes.Ucum, "kg"),
                "vital-signs", null, new EffectiveDate(new DateOnly(2026, 1, 16))),
            new("weight-2", PopulationCodes.MotherWeight, new QuantityValue(68, "kg", PopulationCodes.Ucum, "kg"),
                "vital-signs", null, new EffectiveDate(new DateOnly(2026, 1, 20))),
            new("unrelated", PopulationCodes.AntenatalMedicationReported, new BooleanValue(false), "survey", null)
        ],
        [], null, true);
}
