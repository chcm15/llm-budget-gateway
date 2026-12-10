using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using LlmBudgetGateway.Accounting;
using Microsoft.Extensions.Options;

namespace LlmBudgetGateway.Providers;

/// <summary>
/// In-process stand-in for an OpenAI-compatible server. It sits where the socket handler would be,
/// so the real HTTP client code and the resilience pipeline run on top of it. No network is used.
/// </summary>
public sealed class FakeUpstreamHandler(string name, string slot, IOptionsMonitor<FakeProviderOptions> options, FakeUpstreamStats stats)
    : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        stats.Hit(name);
        var settings = options.Get(slot);

        if (settings.DelayMs > 0)
            await Task.Delay(settings.DelayMs, ct);

        if (settings.FailureRate > 0 && Random.Shared.NextDouble() < settings.FailureRate)
        {
            return new HttpResponseMessage((HttpStatusCode)settings.FailureStatusCode)
            {
                Content = JsonContent.Create(new { error = new { message = $"{name}: simulated failure", type = "server_error" } }),
            };
        }

        var body = await request.Content!.ReadFromJsonAsync<JsonObject>(ct) ?? [];
        var reply = $"Synthetic reply from {name}.";
        var promptTokens = TokenEstimator.EstimatePrompt(body["messages"] as JsonArray ?? []);
        var maxTokens = body["max_tokens"]?.GetValue<int>() ?? int.MaxValue;
        var completionTokens = Math.Min(TokenEstimator.EstimateText(reply), maxTokens);

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new
            {
                id = $"chatcmpl-{Guid.NewGuid():N}",
                @object = "chat.completion",
                created = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                model = body["model"]?.GetValue<string>(),
                choices = new[]
                {
                    new { index = 0, message = new { role = "assistant", content = reply }, finish_reason = "stop" },
                },
                usage = new
                {
                    prompt_tokens = promptTokens,
                    completion_tokens = completionTokens,
                    total_tokens = promptTokens + completionTokens,
                },
            }),
        };
    }
}

/// <summary>Counts calls that reached each fake provider, retries included. Used by tests and handy when debugging.</summary>
public sealed class FakeUpstreamStats
{
    private readonly ConcurrentDictionary<string, int> _calls = new();

    public void Hit(string provider) => _calls.AddOrUpdate(provider, 1, (_, n) => n + 1);

    public int Calls(string provider) => _calls.GetValueOrDefault(provider);
}
