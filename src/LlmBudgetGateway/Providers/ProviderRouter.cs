using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace LlmBudgetGateway.Providers;

public sealed record ProviderReply(string Provider, JsonObject Body);

public sealed class AllProvidersFailedException(IReadOnlyList<string> failures)
    : Exception("All providers failed: " + string.Join("; ", failures));

/// <summary>
/// Tries the primary provider, then the secondary. Each HTTP client already applies timeout, retry and
/// circuit breaker; the router only decides who is next when a provider gives up.
/// </summary>
public sealed class ProviderRouter(IHttpClientFactory httpClients, IConfiguration configuration, ILogger<ProviderRouter> logger)
{
    public const string PrimarySlot = "primary";
    public const string SecondarySlot = "secondary";
    public const string UpstreamName = "upstream";

    public static string FakeName(string slot) => $"fake-{slot}";

    private sealed record Target(string Slot, string Name, string? ApiKey = null, string? Model = null);

    public async Task<ProviderReply> CompleteAsync(JsonObject request, CancellationToken ct)
    {
        var upstream = UpstreamSettings.From(configuration);
        var chain = new[]
        {
            upstream.Enabled
                ? new Target(PrimarySlot, UpstreamName, upstream.ApiKey, upstream.Model)
                : new Target(PrimarySlot, FakeName(PrimarySlot)),
            new Target(SecondarySlot, FakeName(SecondarySlot)),
        };

        var failures = new List<string>();
        foreach (var provider in chain)
        {
            try
            {
                var payload = request.DeepClone().AsObject();
                if (provider.Model is not null)
                    payload["model"] = provider.Model;

                var body = await SendAsync(httpClients.CreateClient(provider.Slot), payload, provider.ApiKey, ct);
                return new ProviderReply(provider.Name, body);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Provider {Provider} failed ({Reason}); trying the next one", provider.Name, ex.Message);
                failures.Add($"{provider.Name}: {ex.Message}");
            }
        }

        throw new AllProvidersFailedException(failures);
    }

    private static async Task<JsonObject> SendAsync(HttpClient http, JsonObject payload, string? apiKey, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "chat/completions") { Content = JsonContent.Create(payload) };
        if (apiKey is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)response.StatusCode}", null, response.StatusCode);

        return await response.Content.ReadFromJsonAsync<JsonObject>(ct)
            ?? throw new HttpRequestException("empty response body");
    }
}
