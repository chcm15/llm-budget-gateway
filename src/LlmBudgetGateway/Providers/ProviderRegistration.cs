using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;

namespace LlmBudgetGateway.Providers;

public static class ProviderRegistration
{
    public static IServiceCollection AddProviders(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ResilienceSettings>()
            .Bind(configuration.GetSection("Resilience"))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.Configure<FakeProviderOptions>(ProviderRouter.PrimarySlot, configuration.GetSection("FakeProviders:Primary"));
        services.Configure<FakeProviderOptions>(ProviderRouter.SecondarySlot, configuration.GetSection("FakeProviders:Secondary"));

        services.AddSingleton<FakeUpstreamStats>();
        services.AddSingleton<ProviderRouter>();

        // Only the primary slot may point to a real upstream; the secondary is always the in-process fake.
        AddProviderClient(services, ProviderRouter.PrimarySlot, mayUseUpstream: true);
        AddProviderClient(services, ProviderRouter.SecondarySlot, mayUseUpstream: false);
        return services;
    }

    private static void AddProviderClient(IServiceCollection services, string slot, bool mayUseUpstream)
    {
        services.AddHttpClient(slot, (sp, client) =>
            {
                var upstream = UpstreamSettings.From(sp.GetRequiredService<IConfiguration>());
                client.BaseAddress = mayUseUpstream && upstream.Enabled
                    ? upstream.BaseUrl
                    : new Uri($"https://{ProviderRouter.FakeName(slot)}.example.com/v1/"); // never resolved: the fake handler answers
            })
            .ConfigurePrimaryHttpMessageHandler(sp =>
            {
                var upstream = UpstreamSettings.From(sp.GetRequiredService<IConfiguration>());
                return mayUseUpstream && upstream.Enabled
                    ? new SocketsHttpHandler()
                    : new FakeUpstreamHandler(
                        ProviderRouter.FakeName(slot),
                        slot,
                        sp.GetRequiredService<IOptionsMonitor<FakeProviderOptions>>(),
                        sp.GetRequiredService<FakeUpstreamStats>());
            })
            .AddStandardResilienceHandler()
            .Configure((options, sp) => Apply(options, sp.GetRequiredService<IOptions<ResilienceSettings>>().Value));
    }

    /// <summary>
    /// Standard pipeline: total timeout, retry, circuit breaker, attempt timeout. The default retry predicate
    /// only handles transient failures (network errors, timeouts, HTTP 408, 429 and 5xx), never other 4xx.
    /// </summary>
    private static void Apply(HttpStandardResilienceOptions options, ResilienceSettings settings)
    {
        var attempt = TimeSpan.FromMilliseconds(settings.AttemptTimeoutMs);

        options.AttemptTimeout.Timeout = attempt;
        options.Retry.MaxRetryAttempts = settings.MaxRetries;
        options.Retry.Delay = TimeSpan.FromMilliseconds(settings.RetryBaseDelayMs);
        options.Retry.BackoffType = Polly.DelayBackoffType.Exponential;
        options.Retry.UseJitter = true;
        options.TotalRequestTimeout.Timeout = attempt * (settings.MaxRetries + 1) + TimeSpan.FromSeconds(5);
        options.CircuitBreaker.SamplingDuration = attempt * 2 > TimeSpan.FromSeconds(30) ? attempt * 2 : TimeSpan.FromSeconds(30);
    }
}
