using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using LlmBudgetGateway.Budgets;

namespace LlmBudgetGateway.Tests;

/// <summary>Plain-text demo keys. The gateway only ever sees their SHA-256 in the budget file.</summary>
public static class DemoKeys
{
    public const string Alpha = "demo-alpha";
    public const string Beta = "demo-beta";
    public const string Unknown = "demo-unknown";
    public const string Admin = "demo-admin";
}

/// <summary>Budget file used by the tests. Prices make the math easy: on modelo-a one token costs 0.001 USD.</summary>
public static class TestBudgets
{
    public const string Alpha = "alpha";
    public const string Beta = "beta";

    public static string Json() => JsonSerializer.Serialize(new
    {
        alertAtPercent = 90,
        models = new Dictionary<string, object>
        {
            ["modelo-a"] = new { inputPerMillion = 1000m, outputPerMillion = 1000m },
            ["modelo-b"] = new { inputPerMillion = 100m, outputPerMillion = 100m },
        },
        keys = new object[]
        {
            new
            {
                name = Alpha,
                sha256 = KeyHasher.Sha256Hex(DemoKeys.Alpha),
                monthlyBudgetUsd = 1.00m,
                allowedModels = new[] { "modelo-a", "modelo-b" },
                requestsPerMinute = 100,
                maxTokensPerRequest = 2000,
            },
            new
            {
                name = Beta,
                sha256 = KeyHasher.Sha256Hex(DemoKeys.Beta),
                monthlyBudgetUsd = 1.00m,
                allowedModels = new[] { "modelo-b" },
                requestsPerMinute = 2,
                maxTokensPerRequest = 2000,
            },
        },
    });
}

/// <summary>Clock the tests can move, so "this month" is always 2026-12 unless a test changes it.</summary>
public sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Stands in for the alert webhook receiver. Nothing leaves the process.</summary>
public sealed class WebhookRecorder
{
    public const string Url = "https://hooks.example.com/budget-alerts";

    private readonly ConcurrentQueue<JsonObject> _calls = new();

    public IReadOnlyList<JsonObject> Calls => [.. _calls];

    public HttpMessageHandler CreateHandler() => new RecordingHandler(this);

    private sealed class RecordingHandler(WebhookRecorder recorder) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(Url, request.RequestUri?.ToString());
            recorder._calls.Enqueue((await request.Content!.ReadFromJsonAsync<JsonObject>(ct))!);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
    }
}

public static class GatewayCalls
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<HttpResponseMessage> ChatAsync(
        this HttpClient http, string? key, string model = "modelo-a", int? maxTokens = 20, bool stream = false)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "Hello" }),
        };
        if (maxTokens is not null)
            body["max_tokens"] = maxTokens;
        if (stream)
            body["stream"] = true;

        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions") { Content = JsonContent.Create(body) };
        if (key is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return await http.SendAsync(request, Ct);
    }

    public static async Task<HttpResponseMessage> AdminUsageAsync(this HttpClient http, string? bearer = DemoKeys.Admin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/admin/usage");
        if (bearer is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return await http.SendAsync(request, Ct);
    }

    public static async Task<JsonObject> KeyUsageAsync(this HttpClient http, string keyName)
    {
        using var response = await http.AdminUsageAsync();
        response.EnsureSuccessStatusCode();
        var report = await response.JsonAsync();
        return report["keys"]!.AsArray().Select(k => k!.AsObject()).Single(k => k["name"]!.GetValue<string>() == keyName);
    }

    public static async Task<JsonObject> JsonAsync(this HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!;

    public static async Task<(string? Code, string? Message)> ErrorAsync(this HttpResponseMessage response)
    {
        var error = (await response.JsonAsync())["error"];
        return (error?["code"]?.GetValue<string>(), error?["message"]?.GetValue<string>());
    }

    public static string? Header(this HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.Single() : null;
}
