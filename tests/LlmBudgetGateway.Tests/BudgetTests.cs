using System.Globalization;
using System.Net;
using LlmBudgetGateway.Api;

namespace LlmBudgetGateway.Tests;

public sealed class BudgetTests
{
    [Fact]
    public async Task Cost_comes_from_reported_tokens_and_the_price_table()
    {
        await using var gateway = new GatewayFactory();
        var http = gateway.CreateClient();

        using var response = await http.ChatAsync(DemoKeys.Alpha, model: "modelo-a");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var usage = (await response.JsonAsync())["usage"]!;
        var tokens = usage["prompt_tokens"]!.GetValue<long>() + usage["completion_tokens"]!.GetValue<long>();

        // In the test budget file modelo-a costs 1000 USD per million tokens: 0.001 USD per token.
        var expected = tokens * 0.001m;
        Assert.Equal(expected, decimal.Parse(response.Header(ChatCompletionsEndpoint.CostHeader)!, CultureInfo.InvariantCulture));

        var ledger = await http.KeyUsageAsync(TestBudgets.Alpha);
        Assert.Equal(expected, ledger["spentUsd"]!.GetValue<decimal>());
        Assert.Equal(1, ledger["requests"]!.GetValue<long>());
        Assert.Equal(1.00m - expected, ledger["remainingUsd"]!.GetValue<decimal>());
    }

    [Fact]
    public async Task Alert_at_90_percent_fires_once_per_key_and_month()
    {
        await using var gateway = new GatewayFactory();
        var http = gateway.CreateClient();
        await gateway.SeedSpendAsync(TestBudgets.Alpha, 0.899m); // budget is 1.00 USD
        Assert.Empty(gateway.Webhook.Calls);

        for (var i = 0; i < 3; i++)
        {
            using var response = await http.ChatAsync(DemoKeys.Alpha);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        var alert = Assert.Single(gateway.Webhook.Calls);
        Assert.Equal("alpha", alert["key"]!.GetValue<string>());
        Assert.Equal("2026-12", alert["month"]!.GetValue<string>());
        Assert.Equal(90, alert["thresholdPercent"]!.GetValue<int>());
        Assert.NotNull((await http.KeyUsageAsync(TestBudgets.Alpha))["alertSentAt"]);

        // A new month starts with a clean budget and the alert can fire again.
        gateway.Clock.Now = new DateTimeOffset(2027, 1, 10, 9, 0, 0, TimeSpan.Zero);
        await gateway.SeedSpendAsync(TestBudgets.Alpha, 0.899m);
        using var nextMonth = await http.ChatAsync(DemoKeys.Alpha);

        Assert.Equal(2, gateway.Webhook.Calls.Count);
        Assert.Equal("2027-01", gateway.Webhook.Calls[1]["month"]!.GetValue<string>());
    }

    [Fact]
    public async Task Spending_at_100_percent_blocks_with_429()
    {
        await using var gateway = new GatewayFactory();
        await gateway.SeedSpendAsync(TestBudgets.Alpha, 1.00m);

        using var response = await gateway.CreateClient().ChatAsync(DemoKeys.Alpha, model: "modelo-b", maxTokens: 1);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        var (code, message) = await response.ErrorAsync();
        Assert.Equal("insufficient_quota", code);
        Assert.Contains("exhausted", message);
        Assert.Equal(0, gateway.Upstream.Calls("fake-primary"));
    }

    [Fact]
    public async Task Pre_check_blocks_a_request_whose_worst_case_does_not_fit()
    {
        await using var gateway = new GatewayFactory();
        var http = gateway.CreateClient();
        await gateway.SeedSpendAsync(TestBudgets.Alpha, 0.99m); // 0.01 USD left: about 10 tokens of modelo-a

        using var large = await http.ChatAsync(DemoKeys.Alpha, model: "modelo-a", maxTokens: 500);
        using var small = await http.ChatAsync(DemoKeys.Alpha, model: "modelo-b", maxTokens: 10);

        Assert.Equal(HttpStatusCode.TooManyRequests, large.StatusCode);
        var (code, message) = await large.ErrorAsync();
        Assert.Equal("insufficient_quota", code);
        Assert.Contains("could cost up to", message);
        Assert.Equal(HttpStatusCode.OK, small.StatusCode);
        Assert.Equal(1, gateway.Upstream.Calls("fake-primary")); // only the small request reached a provider
    }
}
