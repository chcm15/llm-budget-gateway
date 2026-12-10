using System.ComponentModel.DataAnnotations;

namespace LlmBudgetGateway.Providers;

/// <summary>Behaviour of an in-process fake provider ("FakeProviders:Primary" or "FakeProviders:Secondary").</summary>
public sealed class FakeProviderOptions
{
    public int DelayMs { get; set; }

    /// <summary>Share of requests that fail, from 0 (never) to 1 (always).</summary>
    public double FailureRate { get; set; }

    public int FailureStatusCode { get; set; } = 503;
}

/// <summary>Per-provider HTTP resilience: timeout per attempt, retries with exponential backoff, circuit breaker.</summary>
public sealed class ResilienceSettings
{
    [Range(10, 600_000)]
    public int AttemptTimeoutMs { get; set; } = 10_000;

    [Range(1, 10)]
    public int MaxRetries { get; set; } = 2;

    [Range(1, 60_000)]
    public int RetryBaseDelayMs { get; set; } = 500;
}

/// <summary>Optional real OpenAI-compatible provider, read from UPSTREAM_BASE_URL, UPSTREAM_API_KEY and UPSTREAM_MODEL.</summary>
public sealed record UpstreamSettings(Uri? BaseUrl, string? ApiKey, string? Model)
{
    public bool Enabled => BaseUrl is not null;

    public static UpstreamSettings From(IConfiguration configuration)
    {
        var url = configuration["UPSTREAM_BASE_URL"];
        Uri? baseUrl = null;
        if (!string.IsNullOrWhiteSpace(url))
        {
            if (!Uri.TryCreate(url.EndsWith('/') ? url : url + "/", UriKind.Absolute, out baseUrl)
                || baseUrl.Scheme is not ("http" or "https"))
            {
                throw new InvalidOperationException("UPSTREAM_BASE_URL must be an absolute http or https URL.");
            }
        }

        return new UpstreamSettings(baseUrl, Blank(configuration["UPSTREAM_API_KEY"]), Blank(configuration["UPSTREAM_MODEL"]));
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
