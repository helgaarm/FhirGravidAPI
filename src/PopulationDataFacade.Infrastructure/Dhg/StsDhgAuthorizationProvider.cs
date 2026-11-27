using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using PopulationDataFacade.Core;
using PopulationDataFacade.Infrastructure.Configuration;

namespace PopulationDataFacade.Infrastructure.Dhg;

// Used only after citizen authentication and patient authorization by CitizenApi.
// There is deliberately no token exchange, token cache or practitioner fallback.
public sealed class StsDhgAuthorizationProvider(
    IOptions<StsDhgOptions> options,
    IOptions<DhgOptions> dhgOptions) : IDhgAuthorizationProvider
{
    public Task<DhgAuthorization> AuthorizeAsync(string subjectToken, HttpMethod method,
        Uri destination, string? dPoPNonce, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var settings = options.Value;
        if (!settings.ForwardIncomingToken || string.IsNullOrWhiteSpace(settings.Audience))
            throw new PopulationDataException(PopulationErrorKind.SourceUnavailable,
                "DHG citizen forwarding is disabled or its shared audience is not configured.");

        var root = dhgOptions.Value.BaseUrl;
        var relative = root.IsBaseOf(destination) ? root.MakeRelativeUri(destination).ToString() : string.Empty;
        if (method != HttpMethod.Get || !string.IsNullOrEmpty(destination.Query) ||
            !string.IsNullOrEmpty(destination.Fragment) ||
            (relative != dhgOptions.Value.StatusPath && !(relative.StartsWith("record/", StringComparison.Ordinal) &&
                Guid.TryParseExact(relative[7..], "D", out _))))
            throw new PopulationDataException(PopulationErrorKind.Forbidden,
                "The citizen token cannot be sent to this destination.");

        // The signature is checked at ingress. Recheck audience and expiry for every outgoing
        // request, including retries, so a short-lived token is never refreshed or repurposed.
        JsonWebToken token;
        try { token = new JsonWebToken(subjectToken); }
        catch (Exception exception) when (exception is ArgumentException or SecurityTokenException)
        { throw InvalidToken(); }
        if (!token.Audiences.SequenceEqual([settings.Audience], StringComparer.Ordinal) ||
            token.ValidTo <= DateTime.UtcNow || token.ValidFrom > DateTime.UtcNow.AddSeconds(3))
            throw InvalidToken();

        return Task.FromResult(new DhgAuthorization(subjectToken, string.Empty, Scheme: DhgAuthorizationScheme.Bearer));
    }

    private static PopulationDataException InvalidToken() => new(PopulationErrorKind.Unauthorized,
        "A current citizen access token for the agreed DHG audience is required.");
}
