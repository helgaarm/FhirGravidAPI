using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.Extensions.Options;
using PopulationDataFacade.Api.Fhir;
using PopulationDataFacade.Infrastructure.Configuration;

namespace PopulationDataFacade.Api.Security;

public sealed class FhirAuthorizationMiddlewareResultHandler(IOptions<FacadeAuthenticationOptions> authenticationOptions)
    : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _defaultHandler = new();

    public async Task HandleAsync(
        RequestDelegate next,
        HttpContext context,
        AuthorizationPolicy policy,
        PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Challenged)
        {
            var stsLocal = authenticationOptions.Value.Mode is FacadeAuthenticationMode.HelsenorgeStsLocal or FacadeAuthenticationMode.HelsenorgeSts;
            context.Response.Headers.WWWAuthenticate = stsLocal ? "Bearer" : "DPoP";
            await FhirHttp.Result(
                    FhirHttp.Outcome("security", stsLocal
                        ? "A valid STS citizen access token is required."
                        : "A valid HelseID DPoP access token is required."),
                    StatusCodes.Status401Unauthorized)
                .ExecuteAsync(context);
            return;
        }

        if (authorizeResult.Forbidden)
        {
            await FhirHttp.Result(
                    FhirHttp.Outcome("forbidden", "The token does not grant access to this operation."),
                    StatusCodes.Status403Forbidden)
                .ExecuteAsync(context);
            return;
        }

        await _defaultHandler.HandleAsync(next, context, policy, authorizeResult);
    }
}
