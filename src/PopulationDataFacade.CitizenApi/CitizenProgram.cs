using System.Net;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.OpenApi.Models;
using PopulationDataFacade.Api.Fhir;
using PopulationDataFacade.Api.Security;
using PopulationDataFacade.Core;
using PopulationDataFacade.Infrastructure;
using PopulationDataFacade.Infrastructure.Configuration;

namespace PopulationDataFacade.CitizenApi;

public partial class CitizenProgram
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        var configuration = builder.Configuration;
        var sts = configuration.GetSection(HelsenorgeStsOptions.SectionName).Get<HelsenorgeStsOptions>() ?? new();
        var dhg = configuration.GetSection(DhgOptions.SectionName).Get<DhgOptions>() ?? new();
        var outgoing = configuration.GetSection(StsDhgOptions.SectionName).Get<StsDhgOptions>() ?? new();
        sts.Validate(builder.Environment, dhg, outgoing);
        if (configuration.GetValue<FacadeAuthenticationMode>("FacadeAuthentication:Mode") != FacadeAuthenticationMode.HelsenorgeSts ||
            new[] { "DevelopmentTestMode:Enabled", "HelseIdTestToken:Enabled", "HelseIdTestToken:AllowAnonymousHosting",
                "HelseIdTestToken:AllowAuthenticatedHosting", "ReverseProxy:ForwardedHeadersEnabled" }
                .Any(configuration.GetValue<bool>))
            throw new InvalidOperationException("CitizenApi requires HelsenorgeSts and rejects HelseID test hosting and forwarded headers.");

        var listeners = (configuration["urls"] ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Concat(configuration.GetSection("Kestrel:Endpoints").GetChildren().Select(endpoint => endpoint["Url"] ?? string.Empty)).ToArray();
        if (listeners.Length == 0 || !string.IsNullOrEmpty(configuration["HTTP_PORTS"]) ||
            !string.IsNullOrEmpty(configuration["HTTPS_PORTS"]) || listeners.Any(url => !IsLoopbackListener(url)))
            throw new InvalidOperationException("CitizenApi requires explicit loopback listeners. Use a dedicated TLS reverse proxy for Staging.");

        builder.Services.AddPopulationDataFacadeInfrastructure(configuration);
        // Ingress and DHG use the same external citizen token and the same audience.
        // Helsenorge obtains that external token before calling this facade.
        builder.Services.PostConfigure<StsDhgOptions>(options => options.Audience = sts.Audience);
        builder.Services.AddSingleton<IFhirPopulationMapper, FhirPopulationMapper>();
        builder.Services.AddOptions<PatientContextOptions>().Bind(configuration.GetSection(PatientContextOptions.SectionName))
            .Validate(options => PatientContextOptions.IsPatientIdHmacKeyValid(options.PatientIdHmacKey),
                "CitizenApi requires its own PatientContext:PatientIdHmacKey of at least 32 bytes (Base64).")
            .Validate(options => options.TestAliases.Count == 0, "CitizenApi does not use test aliases.")
            .ValidateOnStart();
        builder.Services.AddSingleton<IPatientIdPseudonymizer, PatientIdPseudonymizer>();
        builder.Services.AddScoped<PatientRequestContextFactory>();
        builder.Services.AddSingleton<StsLocalOptions>(sts);
        builder.Services.AddStsCitizenAuthentication(sts, HelsenorgeStsOptions.Scheme,
            options => { if (sts.JwksUri is null) options.TokenValidationParameters.IssuerSigningKeys = sts.ValidateAndReadSigningKeys(); });
        if (sts.JwksUri is not null)
        {
            builder.Services.AddHttpClient("HelsenorgeStsJwks", client =>
                {
                    client.Timeout = TimeSpan.FromSeconds(10);
                    client.MaxResponseContentBufferSize = 65536;
                })
                .RemoveAllLoggers()
                .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    UseCookies = false,
                    ConnectTimeout = TimeSpan.FromSeconds(5),
                    PooledConnectionLifetime = TimeSpan.FromMinutes(5)
                });
            builder.Services.AddSingleton<IConfigurationManager<OpenIdConnectConfiguration>>(services =>
                new ConfigurationManager<OpenIdConnectConfiguration>(sts.JwksUri.AbsoluteUri,
                    new StsJwksRetriever(sts.Issuer),
                    new HttpDocumentRetriever(services.GetRequiredService<IHttpClientFactory>().CreateClient("HelsenorgeStsJwks"))
                    { RequireHttps = true })
                {
                    AutomaticRefreshInterval = sts.AutomaticRefreshInterval,
                    RefreshInterval = sts.RefreshInterval,
                    UseLastKnownGoodConfiguration = false
                });
            builder.Services.AddOptions<JwtBearerOptions>(HelsenorgeStsOptions.Scheme)
                .Configure<IConfigurationManager<OpenIdConnectConfiguration>>((options, manager) => options.ConfigurationManager = manager);
        }
        builder.Services.AddAuthorization(options => options.AddPolicy("population.read", policy =>
            policy.RequireAuthenticatedUser().RequireAssertion(context => StsCitizenAuthorization.IsAllowed(context.User, sts))));
        builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, FhirAuthorizationMiddlewareResultHandler>();
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "DHG FHIR – innbygger (Helsenorge STS Test)", Version = "v1",
                Description = "Velg Authorize og lim inn det eksterne innbyggertokenet fra Helsenorge Test uten Bearer-prefiks. " +
                    "Prøv POST /fhir/Patient/_search med testinnbyggerens fødselsnummer fra sub i feltet identifier. " +
                    "De andre søkene bruker patient.identifier. Fasaden sender samme token til DHG Test."
            });
            options.OperationFilter<FhirSearchOperationFilter>();
            options.OperationFilter<StsLocalSwaggerOperationFilter>(HelsenorgeStsOptions.Scheme);
            options.AddSecurityDefinition(HelsenorgeStsOptions.Scheme, new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT",
                Description = $"Eksternt innbyggertoken med audience {sts.Audience} og scope {sts.RequiredScope}."
            });
        });
        builder.Services.AddHealthChecks();
        // No automatic HTTP tracing: DHG URLs include record identifiers.
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.TraceIdentifier = Guid.NewGuid().ToString("D");
            context.Response.Headers["X-Correlation-ID"] = context.TraceIdentifier;
            context.Response.OnStarting(() =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return Task.CompletedTask;
            });
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["X-Frame-Options"] = "DENY";
            if (context.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote))
            {
                await FhirHttp.Result(FhirHttp.Outcome("forbidden", "The citizen host accepts only local connections."), 403).ExecuteAsync(context);
                return;
            }
            // Staging's public origin is HTTPS. Do not trust caller-supplied forwarding headers.
            if (app.Environment.IsStaging()) context.Request.Scheme = Uri.UriSchemeHttps;
            await next();
        });
        app.UseMiddleware<FhirExceptionMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        if (app.Environment.IsDevelopment() ||
            (app.Environment.IsStaging() && configuration.GetValue<bool>("Swagger:PublicTestDocumentation")))
        {
            app.UseWhen(context => context.Request.Path.StartsWithSegments("/swagger"), branch =>
                branch.Use(async (context, next) =>
                {
                    context.Response.Headers.ContentSecurityPolicy =
                        "default-src 'self'; connect-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; " +
                        "frame-ancestors 'none'; form-action 'self'; base-uri 'none'; object-src 'none'";
                    await next();
                }));
            app.UseSwagger();
            app.UseSwaggerUI(options =>
            {
                options.DocumentTitle = "DHG Test – Swagger for innbygger (STS)";
                options.SwaggerEndpoint("v1/swagger.json", "Helsenorge STS · DHG Test");
                options.ConfigObject.AdditionalItems["persistAuthorization"] = false;
                options.ConfigObject.AdditionalItems["validatorUrl"] = null;
            });
        }
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
        app.MapGet("/health/ready", () => outgoing.ForwardIncomingToken
            ? Results.Ok(new { status = "configured" })
            : Results.Json(new { status = "citizen-dhg-not-configured" }, statusCode: 503)).ExcludeFromDescription();
        app.MapPopulationFhirApi();
        app.Run();
    }

    private static bool IsLoopbackListener(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
         (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address)));
}
