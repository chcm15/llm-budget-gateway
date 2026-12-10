using System.Diagnostics;
using System.Net;
using LlmBudgetGateway.Api;

namespace LlmBudgetGateway.Tests;

/// <summary>The test factory sets a 200 ms timeout per attempt and one retry.</summary>
public sealed class ResilienceTests
{
    [Fact]
    public async Task Primary_5xx_is_retried_then_the_secondary_answers()
    {
        await using var gateway = new GatewayFactory(new Dictionary<string, string?>
        {
            ["FakeProviders:Primary:FailureRate"] = "1",
            ["FakeProviders:Primary:FailureStatusCode"] = "503",
        });

        using var response = await gateway.CreateClient().ChatAsync(DemoKeys.Alpha);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("fake-secondary", response.Header(ChatCompletionsEndpoint.ProviderHeader));
        Assert.Equal(2, gateway.Upstream.Calls("fake-primary")); // first attempt + one retry
        Assert.Equal(1, gateway.Upstream.Calls("fake-secondary"));
    }

    [Fact]
    public async Task Primary_4xx_is_not_retried_but_still_falls_back()
    {
        await using var gateway = new GatewayFactory(new Dictionary<string, string?>
        {
            ["FakeProviders:Primary:FailureRate"] = "1",
            ["FakeProviders:Primary:FailureStatusCode"] = "400",
        });

        using var response = await gateway.CreateClient().ChatAsync(DemoKeys.Alpha);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("fake-secondary", response.Header(ChatCompletionsEndpoint.ProviderHeader));
        Assert.Equal(1, gateway.Upstream.Calls("fake-primary"));
    }

    [Fact]
    public async Task Primary_timeout_falls_back_to_the_secondary()
    {
        await using var gateway = new GatewayFactory(new Dictionary<string, string?>
        {
            ["FakeProviders:Primary:DelayMs"] = "5000",
        });
        var watch = Stopwatch.StartNew();

        using var response = await gateway.CreateClient().ChatAsync(DemoKeys.Alpha);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("fake-secondary", response.Header(ChatCompletionsEndpoint.ProviderHeader));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(4), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task When_every_provider_fails_the_client_gets_502_and_nothing_is_charged()
    {
        await using var gateway = new GatewayFactory(new Dictionary<string, string?>
        {
            ["FakeProviders:Primary:FailureRate"] = "1",
            ["FakeProviders:Secondary:FailureRate"] = "1",
        });
        var http = gateway.CreateClient();

        using var response = await http.ChatAsync(DemoKeys.Alpha);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal("providers_unavailable", (await response.ErrorAsync()).Code);
        var usage = await http.KeyUsageAsync(TestBudgets.Alpha);
        Assert.Equal(0m, usage["spentUsd"]!.GetValue<decimal>());
        Assert.Equal(0, usage["requests"]!.GetValue<long>());
    }
}
