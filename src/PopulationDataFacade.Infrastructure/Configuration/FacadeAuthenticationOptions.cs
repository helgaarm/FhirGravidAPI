namespace PopulationDataFacade.Infrastructure.Configuration;

public enum FacadeAuthenticationMode
{
    HelseId,
    HelsenorgeStsLocal,
    HelsenorgeSts
}

public sealed class FacadeAuthenticationOptions
{
    public const string SectionName = "FacadeAuthentication";
    public FacadeAuthenticationMode Mode { get; set; } = FacadeAuthenticationMode.HelseId;
}
