using PopulationDataFacade.Core;

namespace PopulationDataFacade.Infrastructure.Dhg;

// Step 1 validates incoming citizen authorization only. Do not forward the token,
// exchange it with HelseID, or substitute a test practitioner while STS is unconfigured.
public sealed class PendingStsDhgAuthorizationProvider : IDhgAuthorizationProvider
{
    public Task<DhgAuthorization> AuthorizeAsync(
        string subjectToken,
        HttpMethod method,
        Uri destination,
        string? dPoPNonce,
        CancellationToken cancellationToken) =>
        throw new PopulationDataException(
            PopulationErrorKind.SourceUnavailable,
            "Outgoing DHG authorization is not configured for the local STS experiment.");
}
