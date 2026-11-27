namespace PopulationDataFacade.Infrastructure.Configuration;

public sealed class StsDhgOptions
{
    public const string SectionName = "HelsenorgeSts:Dhg";
    // CitizenApi forwards the already-issued external citizen token from Helsenorge.
    public bool ForwardIncomingToken { get; set; }
    // CitizenApi sets this from its validated HelsenorgeSts:Audience. A legacy
    // explicit value is accepted only if it matches that single shared audience.
    public string Audience { get; set; } = string.Empty;
}
