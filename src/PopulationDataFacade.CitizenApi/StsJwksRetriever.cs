using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using PopulationDataFacade.Api.Security;

namespace PopulationDataFacade.CitizenApi;

// The URI is operator configuration, never a jku/x5u or issuer supplied by a token.
public sealed class StsJwksRetriever(string issuer) : IConfigurationRetriever<OpenIdConnectConfiguration>
{
    public async Task<OpenIdConnectConfiguration> GetConfigurationAsync(string address,
        IDocumentRetriever retriever, CancellationToken cancel)
    {
        var document = await retriever.GetDocumentAsync(address, cancel);
        var configuration = new OpenIdConnectConfiguration { Issuer = issuer };
        foreach (var key in StsLocalOptions.ReadPublicSigningKeys(document)) configuration.SigningKeys.Add(key);
        return configuration;
    }
}
