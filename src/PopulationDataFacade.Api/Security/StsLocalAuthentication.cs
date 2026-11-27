using System.Globalization;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using PopulationDataFacade.Api.Fhir;

namespace PopulationDataFacade.Api.Security;

public static class StsLocalAuthentication
{
    public const string Scheme = "HelsenorgeStsLocal";

    public static void AddStsLocalAuthentication(this IServiceCollection services, StsLocalOptions settings)
    {
        var keys = settings.ValidateAndReadSigningKeys();
        services.AddStsCitizenAuthentication(settings, Scheme, options => options.TokenValidationParameters.IssuerSigningKeys = keys);
    }

    public static void AddStsCitizenAuthentication(this IServiceCollection services, StsLocalOptions settings,
        string scheme, Action<JwtBearerOptions>? configure = null)
    {
        settings.ValidateClaimsConfiguration();
        services.AddAuthentication(scheme).AddJwtBearer(scheme, options =>
        {
            options.MapInboundClaims = false;
            options.SaveToken = false;
            options.IncludeErrorDetails = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                RequireSignedTokens = true,
                TryAllIssuerSigningKeys = false,
                ValidateIssuer = true,
                ValidIssuer = settings.Issuer,
                ValidateAudience = true,
                ValidAudience = settings.Audience,
                AudienceValidator = (audiences, _, _) => audiences is not null &&
                    audiences.SequenceEqual([settings.Audience], StringComparer.Ordinal),
                ValidateLifetime = true,
                RequireExpirationTime = true,
                ClockSkew = TimeSpan.FromSeconds(3),
                ValidTypes = ["JWT"],
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256]
            };
            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    var values = context.Request.Headers.Authorization;
                    if (values.Count == 0) return Task.CompletedTask;
                    if (values.Count != 1 || !AuthenticationHeaderValue.TryParse(values[0], out var header) ||
                        !header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) ||
                        string.IsNullOrWhiteSpace(header.Parameter))
                        context.Fail("Exactly one Bearer access token is required.");
                    else
                        context.Token = header.Parameter;
                    return Task.CompletedTask;
                },
                OnTokenValidated = context =>
                {
                    var principal = context.Principal!;
                    if (!StsCitizenAuthorization.TryReadIdentity(principal, out _, out _) ||
                        StsCitizenAuthorization.SingleClaim(principal, "nbf") is null ||
                        !long.TryParse(StsCitizenAuthorization.SingleClaim(principal, "iat"),
                            NumberStyles.None, CultureInfo.InvariantCulture, out var issuedAt) ||
                        !long.TryParse(StsCitizenAuthorization.SingleClaim(principal, "exp"),
                            NumberStyles.None, CultureInfo.InvariantCulture, out var expiresAt) ||
                        issuedAt >= expiresAt || issuedAt > DateTimeOffset.UtcNow.AddSeconds(3).ToUnixTimeSeconds())
                        context.Fail("The token does not contain a valid citizen identity and lifetime.");
                    return Task.CompletedTask;
                },
                OnChallenge = async context =>
                {
                    context.HandleResponse();
                    context.Response.Headers.WWWAuthenticate = "Bearer";
                    await FhirHttp.Result(FhirHttp.Outcome("security", "A valid STS citizen access token is required."),
                        StatusCodes.Status401Unauthorized).ExecuteAsync(context.HttpContext);
                }
            };
            configure?.Invoke(options);
        });
    }
}
