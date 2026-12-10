using System.Net;

namespace LlmBudgetGateway.Tests;

public sealed class AccessTests
{
    [Fact]
    public async Task Unknown_or_missing_key_is_rejected_with_401()
    {
        await using var gateway = new GatewayFactory();
        var http = gateway.CreateClient();

        using var unknown = await http.ChatAsync(DemoKeys.Unknown);
        using var missing = await http.ChatAsync(key: null);

        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal("invalid_api_key", (await unknown.ErrorAsync()).Code);
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        Assert.Equal(0, gateway.Upstream.Calls("fake-primary"));
    }

    [Fact]
    public async Task Model_outside_the_allowed_list_is_rejected_with_403()
    {
        await using var gateway = new GatewayFactory();

        // beta may only use modelo-b
        using var response = await gateway.CreateClient().ChatAsync(DemoKeys.Beta, model: "modelo-a");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("model_not_allowed", (await response.ErrorAsync()).Code);
        Assert.Equal(0, gateway.Upstream.Calls("fake-primary"));
    }

    [Fact]
    public async Task Request_above_the_token_limit_per_request_is_rejected_with_400()
    {
        await using var gateway = new GatewayFactory();

        // alpha allows 2000 tokens per request
        using var response = await gateway.CreateClient().ChatAsync(DemoKeys.Alpha, maxTokens: 5000);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("token_limit_exceeded", (await response.ErrorAsync()).Code);
    }

    [Fact]
    public async Task Streaming_is_rejected_with_a_clear_error()
    {
        await using var gateway = new GatewayFactory();

        using var response = await gateway.CreateClient().ChatAsync(DemoKeys.Alpha, stream: true);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("streaming_not_supported", (await response.ErrorAsync()).Code);
    }

    [Fact]
    public async Task Body_that_is_not_utf8_json_is_rejected_with_400()
    {
        await using var gateway = new GatewayFactory();

        // "orçamento" with "ç" as the single Latin-1 byte 0xE7, as some Windows consoles send it
        byte[] body = [.. """{"model":"modelo-a","messages":[{"role":"user","content":"or"""u8, 0xE7, .. "amento\"}]}"u8];
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions") { Content = new ByteArrayContent(body) };
        request.Headers.Authorization = new("Bearer", DemoKeys.Alpha);
        request.Content.Headers.ContentType = new("application/json");

        using var response = await gateway.CreateClient().SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_json", (await response.ErrorAsync()).Code);
    }

    [Fact]
    public async Task Rate_limit_is_applied_per_key()
    {
        await using var gateway = new GatewayFactory();
        var http = gateway.CreateClient();

        // beta allows 2 requests per minute
        using var first = await http.ChatAsync(DemoKeys.Beta, model: "modelo-b");
        using var second = await http.ChatAsync(DemoKeys.Beta, model: "modelo-b");
        using var third = await http.ChatAsync(DemoKeys.Beta, model: "modelo-b");
        using var otherKey = await http.ChatAsync(DemoKeys.Alpha);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Equal("rate_limit_exceeded", (await third.ErrorAsync()).Code);
        Assert.NotNull(third.Headers.RetryAfter);
        Assert.Equal(HttpStatusCode.OK, otherKey.StatusCode);
    }

    [Fact]
    public async Task Admin_usage_requires_the_admin_key()
    {
        await using var gateway = new GatewayFactory();
        var http = gateway.CreateClient();

        using var anonymous = await http.AdminUsageAsync(bearer: null);
        using var clientKey = await http.AdminUsageAsync(bearer: DemoKeys.Alpha);
        using var admin = await http.AdminUsageAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, clientKey.StatusCode);
        Assert.Equal(HttpStatusCode.OK, admin.StatusCode);
        var report = await admin.JsonAsync();
        Assert.Equal("2026-12", report["month"]!.GetValue<string>());
        Assert.Equal(2, report["keys"]!.AsArray().Count);
    }

    [Fact]
    public async Task Health_check_reports_healthy()
    {
        await using var gateway = new GatewayFactory();

        using var response = await gateway.CreateClient().GetAsync("/health", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }
}
