namespace PopulationDataFacade.Core;

/// <summary>Supported, non-recursive FHIR search inclusions.</summary>
public static class FhirSearchIncludes
{
    public static IReadOnlyList<string> For(string resourceType) => resourceType switch
    {
        "Observation" => ["Observation:subject", "Observation:focus", "Observation:encounter"],
        "Encounter" => ["Encounter:patient"],
        "CareTeam" => ["CareTeam:patient"],
        _ => []
    };
}
