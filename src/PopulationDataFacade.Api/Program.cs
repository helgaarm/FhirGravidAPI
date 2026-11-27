using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.IdentityModel.Tokens;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using PopulationDataFacade.Api.Fhir;
using PopulationDataFacade.Api.Security;
using PopulationDataFacade.Core;
using PopulationDataFacade.Infrastructure;
using PopulationDataFacade.Infrastructure.Configuration;

var builder = WebApplication.CreateBuilder(args);

var developmentTestMode = builder.Configuration
    .GetSection(DevelopmentTestModeOptions.SectionName)
    .Get<DevelopmentTestModeOptions>() ?? new DevelopmentTestModeOptions();
var dhg = builder.Configuration.GetSection(DhgOptions.SectionName).Get<DhgOptions>() ?? new DhgOptions();
var testTokenOptions = builder.Configuration.GetSection(HelseIdTestTokenOptions.SectionName)
    .Get<HelseIdTestTokenOptions>() ?? new HelseIdTestTokenOptions();
var authenticatedTestHosting = testTokenOptions.AllowAuthenticatedHosting;
var anonymousTestHosting = testTokenOptions.AllowAnonymousHosting;
var facadeAuthentication = builder.Configuration.GetSection(FacadeAuthenticationOptions.SectionName)
    .Get<FacadeAuthenticationOptions>() ?? new FacadeAuthenticationOptions();
if (!Enum.IsDefined(facadeAuthentication.Mode))
    throw new InvalidOperationException("FacadeAuthentication:Mode is unsupported.");
if (facadeAuthentication.Mode == FacadeAuthenticationMode.HelsenorgeSts)
    throw new InvalidOperationException("Use the separate PopulationDataFacade.CitizenApi host for HelsenorgeSts.");
var stsLocal = facadeAuthentication.Mode == FacadeAuthenticationMode.HelsenorgeStsLocal;
var stsLocalOptions = builder.Configuration.GetSection(StsLocalOptions.SectionName)
    .Get<StsLocalOptions>() ?? new StsLocalOptions();
if (stsLocal && (!builder.Environment.IsDevelopment() ||
                 !dhg.Environment.Equals("Test", StringComparison.OrdinalIgnoreCase) ||
                 developmentTestMode.Enabled || testTokenOptions.Enabled ||
                 authenticatedTestHosting || anonymousTestHosting ||
                 builder.Configuration.GetValue<bool>("ReverseProxy:ForwardedHeadersEnabled")))
    throw new InvalidOperationException(
        "HelsenorgeStsLocal requires a Development host, DHG Test, disabled DevelopmentTestMode/HelseIdTestToken hosting flags, and no forwarded headers.");
if (anonymousTestHosting &&
    (!testTokenOptions.Enabled || !builder.Environment.IsStaging() || developmentTestMode.Enabled ||
     authenticatedTestHosting || !dhg.Environment.Equals("Test", StringComparison.OrdinalIgnoreCase)))
    throw new InvalidOperationException(
        "HelseIdTestToken:AllowAnonymousHosting requires Staging, Dhg:Environment=Test, " +
        "HelseIdTestToken:Enabled=true, AllowAuthenticatedHosting=false and DevelopmentTestMode:Enabled=false.");
if (authenticatedTestHosting &&
    (!testTokenOptions.Enabled || !builder.Environment.IsStaging() || developmentTestMode.Enabled ||
     !dhg.Environment.Equals("Test", StringComparison.OrdinalIgnoreCase)))
    throw new InvalidOperationException(
        "HelseIdTestToken:AllowAuthenticatedHosting requires Staging, Dhg:Environment=Test, " +
        "HelseIdTestToken:Enabled=true and DevelopmentTestMode:Enabled=false.");
var productionSecurityBoundary = builder.Environment.IsProduction() ||
                                 dhg.Environment.Equals("Production", StringComparison.OrdinalIgnoreCase);
var publicTestSwagger = builder.Configuration.GetValue<bool>("Swagger:PublicTestDocumentation");
if (publicTestSwagger && !authenticatedTestHosting && !anonymousTestHosting)
    throw new InvalidOperationException("Swagger:PublicTestDocumentation requires explicit Staging hosting against DHG Test.");
var localDevelopmentTestMode = developmentTestMode.Enabled && builder.Environment.IsDevelopment();
if (developmentTestMode.Enabled &&
    (!localDevelopmentTestMode || !dhg.Environment.Equals("Test", StringComparison.OrdinalIgnoreCase)))
    throw new InvalidOperationException(
        "DevelopmentTestMode requires Dhg:Environment=Test and a Development host.");
if (localDevelopmentTestMode || stsLocal)
{
    var configuredListenerUrls = (builder.Configuration["urls"] ?? string.Empty)
        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Concat(builder.Configuration.GetSection("Kestrel:Endpoints").GetChildren()
            .Select(endpoint => endpoint["Url"])
            .Where(url => !string.IsNullOrWhiteSpace(url))!).ToArray();
    if (!string.IsNullOrWhiteSpace(builder.Configuration["HTTP_PORTS"]) ||
        !string.IsNullOrWhiteSpace(builder.Configuration["HTTPS_PORTS"]) ||
        configuredListenerUrls.Any(url => !Program.IsLoopbackListener(url!)) ||
        (stsLocal && configuredListenerUrls.Length == 0))
        throw new InvalidOperationException(
            "Local authentication experiments and DevelopmentTestMode require explicit loopback-only listener URLs and do not allow HTTP_PORTS/HTTPS_PORTS wildcard bindings.");
}

builder.Services.AddPopulationDataFacadeInfrastructure(builder.Configuration);
builder.Services.AddSingleton<IFhirPopulationMapper, FhirPopulationMapper>();
var forwardedHeadersEnabled = builder.Configuration.GetValue<bool>("ReverseProxy:ForwardedHeadersEnabled");
if (forwardedHeadersEnabled)
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = 1;
        options.KnownNetworks.Clear();
        options.KnownProxies.Clear();
    });
}
builder.Services.AddOptions<PatientContextOptions>()
    .Bind(builder.Configuration.GetSection(PatientContextOptions.SectionName))
    .Validate(options => options.TestAliases.All(alias =>
            !string.IsNullOrWhiteSpace(alias.Key) &&
            PatientContextOptions.IsLogicalIdFormat(alias.Value.LogicalId) &&
            !string.IsNullOrWhiteSpace(alias.Value.NationalIdentityNumber) &&
            PatientContextOptions.IsNationalIdentityNumberFormat(alias.Value.NationalIdentityNumber)),
        "Every PatientContext:TestAliases entry must define an alias, a valid FHIR LogicalId, and an 11-digit NationalIdentityNumber.")
    .Validate(options => options.TestAliases.Values
            .Select(patient => patient.NationalIdentityNumber)
            .Distinct(StringComparer.Ordinal)
            .Count() == options.TestAliases.Count,
        "Every PatientContext:TestAliases entry must use a unique NationalIdentityNumber.")
    .Validate(options => PatientContextOptions.HaveUniqueLogicalIds(options.TestAliases),
        "Every PatientContext:TestAliases entry must use a unique, case-sensitive LogicalId.")
    .Validate(options => PatientContextOptions.LogicalIdsDoNotContainNins(options.TestAliases),
        "PatientContext:TestAliases LogicalId values must not equal any configured NationalIdentityNumber.")
    .Validate(options => developmentTestMode.Enabled ||
                         PatientContextOptions.IsPatientIdHmacKeyValid(options.PatientIdHmacKey),
        "PatientContext:PatientIdHmacKey must be a Base64-encoded secret of at least 32 bytes outside DevelopmentTestMode.")
    .Validate(options => !productionSecurityBoundary || options.TestAliases.Count == 0,
        "PatientContext:TestAliases must be empty when the host or DHG environment is Production.")
    .ValidateOnStart();
builder.Services.AddSingleton<IPatientIdPseudonymizer, PatientIdPseudonymizer>();
builder.Services.AddScoped<PatientRequestContextFactory>();
builder.Services.AddSingleton(stsLocalOptions);

var helseId = builder.Configuration.GetSection(HelseIdOptions.SectionName).Get<HelseIdOptions>() ?? new HelseIdOptions();
const string authenticationScheme = "HelseId";
const string authGatewaySecretHeader = "X-Auth-Gateway-Secret";
var authGatewaySharedSecret = builder.Configuration["AuthGateway:SharedSecret"] ?? string.Empty;
var authGatewaySharedSecretBytes = Encoding.UTF8.GetBytes(authGatewaySharedSecret);
if (!developmentTestMode.Enabled && !stsLocal && authGatewaySharedSecretBytes.Length < 32)
    throw new InvalidOperationException("AuthGateway:SharedSecret must contain at least 32 bytes outside DevelopmentTestMode.");
if (developmentTestMode.Enabled || anonymousTestHosting)
{
    builder.Services.AddAuthentication();
}
else if (stsLocal)
{
    builder.Services.AddStsLocalAuthentication(stsLocalOptions);
}
else
{
    builder.Services.AddAuthentication(authenticationScheme)
        .AddJwtBearer(authenticationScheme, options =>
        {
            options.Authority = helseId.Authority.ToString().TrimEnd('/');
            options.Audience = helseId.FacadeAudience;
            options.MapInboundClaims = false;
            options.RequireHttpsMetadata = true;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                RequireExpirationTime = true,
                AudienceValidator = (audiences, _, _) =>
                {
                    var audienceValues = audiences?.ToArray() ?? [];
                    return audienceValues.Length == 1 &&
                           audienceValues[0].Equals(helseId.FacadeAudience, StringComparison.Ordinal);
                },
                ValidTypes = ["at+jwt"],
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256, SecurityAlgorithms.RsaSsaPssSha256],
                ClockSkew = TimeSpan.FromSeconds(3)
            };
            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    var gatewaySecrets = context.Request.Headers[authGatewaySecretHeader];
                    if (gatewaySecrets.Count != 1)
                    {
                        context.Fail("The request did not arrive through the authentication gateway.");
                        return Task.CompletedTask;
                    }
                    var suppliedSecretBytes = Encoding.UTF8.GetBytes(gatewaySecrets[0]!);
                    if (suppliedSecretBytes.Length != authGatewaySharedSecretBytes.Length ||
                        !CryptographicOperations.FixedTimeEquals(suppliedSecretBytes, authGatewaySharedSecretBytes))
                    {
                        context.Fail("The request did not arrive through the authentication gateway.");
                        return Task.CompletedTask;
                    }

                    var values = context.Request.Headers.Authorization;
                    if (values.Count == 0) return Task.CompletedTask;
                    if (values.Count != 1 ||
                        !AuthenticationHeaderValue.TryParse(values[0], out var authorization) ||
                        !authorization.Scheme.Equals("DPoP", StringComparison.OrdinalIgnoreCase) ||
                        string.IsNullOrWhiteSpace(authorization.Parameter))
                    {
                        context.Fail("The Authorization header must contain exactly one DPoP access token.");
                        return Task.CompletedTask;
                    }

                    context.Token = authorization.Parameter;
                    return Task.CompletedTask;
                },
                OnTokenValidated = context =>
                {
                    context.Request.Headers.Remove(authGatewaySecretHeader);
                    return Task.CompletedTask;
                },
                OnChallenge = async context =>
                {
                    if (context.Response.HasStarted) return;
                    context.HandleResponse();
                    context.Response.Headers.WWWAuthenticate = "DPoP";
                    await FhirHttp.Result(
                        FhirHttp.Outcome("security", "A valid HelseID DPoP access token is required."),
                        StatusCodes.Status401Unauthorized).ExecuteAsync(context.HttpContext);
                },
                OnForbidden = context => FhirHttp.Result(
                        FhirHttp.Outcome("forbidden", "The token does not grant access to this operation."),
                        StatusCodes.Status403Forbidden)
                    .ExecuteAsync(context.HttpContext)
            };
        });
}
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("population.read", policy => policy
        .RequireAuthenticatedUser()
        .RequireAssertion(context => stsLocal
            ? StsCitizenAuthorization.IsAllowed(context.User, stsLocalOptions)
            : context.User.FindAll("scope")
            .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Contains(helseId.FacadeScope, StringComparer.Ordinal)));
});
builder.Services.AddSingleton<
    Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler,
    FhirAuthorizationMiddlewareResultHandler>();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddOpenApi(options => options.AddOperationTransformer((operation, context, _) =>
{
    FhirSearchOperationFilter.Apply(operation, context.Description.RelativePath, context.Description.HttpMethod);
    return Task.CompletedTask;
}));
builder.Services.AddSwaggerGen(options =>
{
    options.OperationFilter<FhirSearchOperationFilter>();
    if (stsLocal)
    {
        options.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
        {
            Title = "FHIR API - local STS authorization experiment",
            Version = "v1",
            Description = "Local citizen-token validation only. Outgoing STS authorization to DHG is not configured; authorized searches return 503."
        });
        options.AddSecurityDefinition(StsLocalAuthentication.Scheme, new Microsoft.OpenApi.Models.OpenApiSecurityScheme
        {
            Type = Microsoft.OpenApi.Models.SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT"
        });
        options.OperationFilter<StsLocalSwaggerOperationFilter>();
    }
    if (anonymousTestHosting)
        options.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
        {
            Title = "DHG Test FHIR API",
            Version = "v1",
            Description = "No sign-in or credentials are required for this test environment. " +
                "Start with GET /fhir/metadata and Try it out. " +
                "Use POST _search with an approved synthetic DHG Test patient identifier for patient data. " +
                "Use Observation _include to return the mother, referenced fetuses and encounters in the search bundle."
        });
});
builder.Services.AddHealthChecks();

var exportTelemetry = !string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);
builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource.AddService("PopulationDataFacade"))
    .WithTracing(tracing =>
    {
        tracing.AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation(options =>
                options.FilterHttpRequestMessage = request =>
                    request.RequestUri is null ||
                    !string.Equals(request.RequestUri.Host, dhg.BaseUrl.Host, StringComparison.OrdinalIgnoreCase))
            .AddSource("PopulationDataFacade.Dhg", "PopulationDataFacade.HelseId");
        if (exportTelemetry) tracing.AddOtlpExporter();
    })
    .WithMetrics(metrics =>
    {
        metrics.AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            .AddMeter("PopulationDataFacade.Dhg");
        if (exportTelemetry) metrics.AddOtlpExporter();
    });

var app = builder.Build();

if (forwardedHeadersEnabled) app.UseForwardedHeaders();

app.Use(async (context, next) =>
{
    var supplied = context.Request.Headers["X-Correlation-ID"].ToString();
    context.TraceIdentifier = Guid.TryParse(supplied, out var parsed)
        ? parsed.ToString("D")
        : Guid.NewGuid().ToString("D");
    context.Response.Headers["X-Correlation-ID"] = context.TraceIdentifier;
    await next();
});
app.UseMiddleware<FhirExceptionMiddleware>();
if (localDevelopmentTestMode || stsLocal)
{
    app.Use(async (context, next) =>
    {
        var remoteAddress = context.Connection.RemoteIpAddress;
        if (remoteAddress is null || !IPAddress.IsLoopback(remoteAddress))
        {
            await FhirHttp.Result(
                    FhirHttp.Outcome(
                        "forbidden",
                        "Local development authentication accepts requests only from the local machine."),
                    StatusCodes.Status403Forbidden)
                .ExecuteAsync(context);
            return;
        }

        await next();
    });
}
app.UseAuthentication();
app.UseAuthorization();

var swaggerEnabled = !productionSecurityBoundary ||
                     builder.Configuration.GetValue<bool>("Swagger:EnabledInProduction");
if (swaggerEnabled)
{
    if (productionSecurityBoundary || (authenticatedTestHosting && !publicTestSwagger))
    {
        app.UseWhen(
            context => context.Request.Path.StartsWithSegments("/swagger"),
            branch => branch.Use(async (context, next) =>
            {
                var authorization = context.RequestServices
                    .GetRequiredService<Microsoft.AspNetCore.Authorization.IAuthorizationService>();
                var result = await authorization.AuthorizeAsync(context.User, null, "population.read");
                if (result.Succeeded)
                {
                    await next();
                    return;
                }

                var authenticated = context.User.Identity?.IsAuthenticated == true;
                if (!authenticated)
                    context.Response.Headers.WWWAuthenticate = "DPoP";
                await FhirHttp.Result(
                        FhirHttp.Outcome(
                            authenticated ? "forbidden" : "security",
                            authenticated
                                ? "The HelseID token does not grant access to Swagger."
                                : "A valid HelseID DPoP access token is required to use Swagger."),
                        authenticated
                            ? StatusCodes.Status403Forbidden
                            : StatusCodes.Status401Unauthorized)
                    .ExecuteAsync(context);
            }));
    }

    if (publicTestSwagger)
    {
        app.UseWhen(context => context.Request.Path.StartsWithSegments("/swagger") ||
                               context.Request.Path.StartsWithSegments("/openapi"),
            branch => branch.Use(async (context, next) =>
            {
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers.CacheControl = "no-store";
                    context.Response.Headers["Referrer-Policy"] = "no-referrer";
                    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                    context.Response.Headers["X-Frame-Options"] = "DENY";
                    return Task.CompletedTask;
                });
                await next();
            }));
        if (!anonymousTestHosting)
            app.MapGet("/swagger/test-auth.js", () => Results.Stream(
                typeof(Program).Assembly.GetManifestResourceStream("PopulationDataFacade.Api.Swagger.test-auth.js")!,
                "text/javascript"))
            .AllowAnonymous().ExcludeFromDescription();
    }
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        if (stsLocal)
        {
            options.ConfigObject.AdditionalItems["persistAuthorization"] = false;
            options.ConfigObject.AdditionalItems["validatorUrl"] = null;
        }
        if (!publicTestSwagger) return;
        options.DocumentTitle = "DHG Test API — Swagger";
        options.ConfigObject.AdditionalItems["validatorUrl"] = null;
        if (anonymousTestHosting) return;
        options.InjectJavascript("/swagger/test-auth.js");
        options.UseRequestInterceptor("async function(request) { return await window.fhirSwagger.authorize(request); }");
        options.ConfigObject.AdditionalItems["showMutatedRequest"] = false;
        options.ConfigObject.AdditionalItems["persistAuthorization"] = false;
    });
    var openApi = app.MapOpenApi();
    if (productionSecurityBoundary || (authenticatedTestHosting && !publicTestSwagger))
        openApi.RequireAuthorization("population.read");
}

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready");
app.MapPopulationFhirApi(requireAuthorization: !developmentTestMode.Enabled && !anonymousTestHosting);

app.Run();

public partial class Program
{
    internal static bool IsLoopbackListener(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)) return false;
        if (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        return IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address);
    }
}
