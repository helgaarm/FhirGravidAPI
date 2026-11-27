using Duende.AccessTokenManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PopulationDataFacade.Core;
using PopulationDataFacade.Infrastructure.Configuration;
using PopulationDataFacade.Infrastructure.Dhg;
using PopulationDataFacade.Infrastructure.HelseId;

namespace PopulationDataFacade.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddPopulationDataFacadeInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var authentication = configuration.GetSection(FacadeAuthenticationOptions.SectionName)
            .Get<FacadeAuthenticationOptions>() ?? new FacadeAuthenticationOptions();
        if (!Enum.IsDefined(authentication.Mode))
            throw new InvalidOperationException("FacadeAuthentication:Mode is unsupported.");
        var stsLocal = authentication.Mode is FacadeAuthenticationMode.HelsenorgeStsLocal or FacadeAuthenticationMode.HelsenorgeSts;
        services.AddOptions<FacadeAuthenticationOptions>()
            .Bind(configuration.GetSection(FacadeAuthenticationOptions.SectionName))
            .Validate(options => Enum.IsDefined(options.Mode), "FacadeAuthentication:Mode is unsupported.")
            .ValidateOnStart();
        services.AddOptions<DhgOptions>()
            .Bind(configuration.GetSection(DhgOptions.SectionName))
            .ValidateOnStart();
        services.AddOptions<HelseIdOptions>()
            .Bind(configuration.GetSection(HelseIdOptions.SectionName));
        services.AddOptions<DevelopmentTestModeOptions>()
            .Bind(configuration.GetSection(DevelopmentTestModeOptions.SectionName))
            .ValidateOnStart();
        services.AddOptions<HelseIdTestTokenOptions>()
            .Bind(configuration.GetSection(HelseIdTestTokenOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<DhgOptions>, DhgOptionsValidator>();
        if (!stsLocal)
        {
            services.AddOptions<HelseIdOptions>().ValidateOnStart();
            services.AddSingleton<IValidateOptions<HelseIdOptions>>(
                new HelseIdOptionsValidator(() =>
                    configuration.GetValue<bool>($"{HelseIdTestTokenOptions.SectionName}:Enabled") &&
                    (configuration.GetValue<bool>($"{DevelopmentTestModeOptions.SectionName}:Enabled") ||
                     configuration.GetValue<bool>($"{HelseIdTestTokenOptions.SectionName}:AllowAuthenticatedHosting") ||
                     configuration.GetValue<bool>($"{HelseIdTestTokenOptions.SectionName}:AllowAnonymousHosting"))));
            services.AddSingleton<IValidateOptions<HelseIdTestTokenOptions>>(
                new HelseIdTestTokenOptionsValidator(
                    () => configuration.GetValue<bool>($"{DevelopmentTestModeOptions.SectionName}:Enabled"),
                    () => configuration[$"{DhgOptions.SectionName}:Environment"] ?? "Test"));

            // Token exchange forblir request-scoped og legges med hensikt ikke i en facade-level token cache.
            services.AddClientCredentialsTokenManagement();
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton<IHelseIdClientAssertionFactory, HelseIdClientAssertionFactory>();
            services.AddScoped<HelseIdAuthorizationProvider>();
            services.AddScoped<HelseIdTestTokenAuthorizationProvider>();
            services.AddScoped<IDhgAuthorizationProvider>(provider =>
            {
                var developmentTestMode = provider.GetRequiredService<IOptions<DevelopmentTestModeOptions>>().Value;
                var testTokenUtility = provider.GetRequiredService<IOptions<HelseIdTestTokenOptions>>().Value;
                return testTokenUtility.Enabled &&
                       (developmentTestMode.Enabled || testTokenUtility.AllowAuthenticatedHosting || testTokenUtility.AllowAnonymousHosting)
                    ? provider.GetRequiredService<HelseIdTestTokenAuthorizationProvider>()
                    : provider.GetRequiredService<HelseIdAuthorizationProvider>();
            });
        }
        else if (authentication.Mode == FacadeAuthenticationMode.HelsenorgeSts)
        {
            services.AddOptions<StsDhgOptions>()
                .Bind(configuration.GetSection(StsDhgOptions.SectionName));
            services.AddScoped<IDhgAuthorizationProvider, StsDhgAuthorizationProvider>();
        }
        else
        {
            services.AddScoped<IDhgAuthorizationProvider, PendingStsDhgAuthorizationProvider>();
        }

        services.AddHttpClient("HelseIdBackchannel", client => client.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                ConnectTimeout = TimeSpan.FromSeconds(5),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                AutomaticDecompression = System.Net.DecompressionMethods.All
            });

        services.AddHttpClient("HelseIdTestToken", client => client.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                ConnectTimeout = TimeSpan.FromSeconds(5),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                AutomaticDecompression = System.Net.DecompressionMethods.All
            });

        var dhgClient = services.AddHttpClient<IDhgClient, DhgHttpClient>((provider, client) =>
            {
                var options = provider.GetRequiredService<IOptions<DhgOptions>>().Value;
                client.BaseAddress = options.BaseUrl;
                client.Timeout = options.RequestTimeout;
            })
            .ConfigurePrimaryHttpMessageHandler(provider =>
            {
                var options = provider.GetRequiredService<IOptions<DhgOptions>>().Value;
                return new SocketsHttpHandler
                {
                    ConnectTimeout = options.ConnectTimeout,
                    PooledConnectionLifetime = options.PooledConnectionLifetime,
                    AllowAutoRedirect = !stsLocal,
                    UseCookies = !stsLocal,
                    AutomaticDecompression = System.Net.DecompressionMethods.All
                };
            });
        if (stsLocal) dhgClient.RemoveAllLoggers();

        services.AddSingleton<DhgPopulationSnapshotFactory>();
        services.AddScoped<IPopulationDataService, DhgPopulationDataService>();
        return services;
    }
}
