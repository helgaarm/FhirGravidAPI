using PopulationDataFacade.Api.Security;
using PopulationDataFacade.Infrastructure.Configuration;

namespace PopulationDataFacade.CitizenApi;

public sealed class HelsenorgeStsOptions : StsLocalOptions
{
    public new const string SectionName = "HelsenorgeSts";
    public const string Scheme = "HelsenorgeSts";
    public Uri? JwksUri { get; set; }
    public TimeSpan AutomaticRefreshInterval { get; set; } = TimeSpan.FromMinutes(15);
    public TimeSpan RefreshInterval { get; set; } = TimeSpan.FromMinutes(1);

    public void Validate(IHostEnvironment environment, DhgOptions dhg, StsDhgOptions outgoing)
    {
        if (string.IsNullOrWhiteSpace(Issuer) || string.IsNullOrWhiteSpace(Audience))
            throw new InvalidOperationException("HelsenorgeSts:Issuer and HelsenorgeSts:Audience must be configured for the external citizen token.");
        ValidateClaimsConfiguration();
        if (!environment.IsDevelopment() && !environment.IsStaging())
            throw new InvalidOperationException("CitizenApi currently supports only Development and Staging against DHG Test.");
        if (!dhg.Environment.Equals("Test", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("CitizenApi requires DHG Test.");
        if (!dhg.BaseUrl.IsAbsoluteUri || dhg.BaseUrl.AbsoluteUri is not
            ("https://maternity-record.hit.test.nhn.no/api/maternity-record/v1/" or
             "https://hn.maternity-record.hit.test.nhn.no/api/maternity-record/v1/"))
            throw new InvalidOperationException("CitizenApi requires the documented DHG Test Internet or Helsenett base URL.");
        if (JwksUri is null)
        {
            if (!environment.IsDevelopment())
                throw new InvalidOperationException("HelsenorgeSts:JwksUri is required outside Development.");
            ValidateAndReadSigningKeys();
        }
        else if (!JwksUri.IsAbsoluteUri || JwksUri.Scheme != Uri.UriSchemeHttps ||
                 !JwksUri.IsDefaultPort || !string.IsNullOrEmpty(JwksUri.UserInfo) ||
                 !string.IsNullOrEmpty(JwksUri.Query) || !string.IsNullOrEmpty(JwksUri.Fragment) ||
                 !JwksUri.Host.EndsWith(".test.nhn.no", StringComparison.OrdinalIgnoreCase) ||
                 !string.IsNullOrEmpty(PublicJwks))
            throw new InvalidOperationException("HelsenorgeSts:JwksUri must be a fixed HTTPS NHN Test endpoint, without PublicJwks, credentials, query or fragment.");
        if (AutomaticRefreshInterval < TimeSpan.FromMinutes(5) || AutomaticRefreshInterval > TimeSpan.FromHours(1) ||
            RefreshInterval < TimeSpan.FromSeconds(30) || RefreshInterval > AutomaticRefreshInterval)
            throw new InvalidOperationException("STS refresh intervals must be between 30 seconds and one hour, with automatic refresh at least five minutes.");
        if (!string.IsNullOrEmpty(outgoing.Audience) && !string.Equals(Audience, outgoing.Audience, StringComparison.Ordinal))
            throw new InvalidOperationException("Configure the shared audience in HelsenorgeSts:Audience. A legacy HelsenorgeSts:Dhg:Audience must match it.");
        if (outgoing.ForwardIncomingToken && RequiredScope != "digitalthelsekortgravide")
            throw new InvalidOperationException("DHG citizen access requires the digitalthelsekortgravide scope.");
    }
}
