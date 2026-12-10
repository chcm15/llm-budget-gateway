using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using LlmBudgetGateway.Accounting;
using LlmBudgetGateway.Budgets;
using LlmBudgetGateway.Providers;

namespace LlmBudgetGateway.Api;

/// <summary>POST /v1/chat/completions, OpenAI-compatible, without streaming.</summary>
public static class ChatCompletionsEndpoint
{
    public const string ProviderHeader = "X-Gateway-Provider";
    public const string CostHeader = "X-Gateway-Cost-Usd";
    public const string RemainingHeader = "X-Gateway-Budget-Remaining-Usd";

    public static async Task<IResult> HandleAsync(
        HttpContext http,
        BudgetBook budgets,
        BudgetGuard guard,
        ProviderRouter router,
        BudgetAlerter alerter,
        TimeProvider clock,
        CancellationToken ct)
    {
        var client = VirtualKeyMiddleware.ClientOf(http)!; // set by VirtualKeyMiddleware

        var body = await ReadBodyAsync(http.Request, ct);
        if (body is null)
            return InvalidRequest("invalid_json", "The request body must be a JSON object encoded in UTF-8.");

        if (body["stream"] is JsonValue stream && stream.TryGetValue(out bool streaming) && streaming)
            return InvalidRequest("streaming_not_supported", "Streaming is not supported by this gateway. Send \"stream\": false.");

        if (body["messages"] is not JsonArray { Count: > 0 } messages)
            return InvalidRequest("invalid_messages", "'messages' must be a non-empty array.");

        var model = body["model"] is JsonValue value && value.TryGetValue(out string? text) ? text : null;
        if (model is null || !client.AllowedModels.Contains(model))
        {
            return OpenAiErrors.Result(StatusCodes.Status403Forbidden, "permission_error", "model_not_allowed",
                $"Model '{model}' is not allowed for key '{client.Name}'. Allowed: {string.Join(", ", client.AllowedModels)}.");
        }

        // Token limit per request: estimated input plus max output must fit. Without max_tokens, the gateway caps the output.
        var promptEstimate = TokenEstimator.EstimatePrompt(messages);
        var requested = ReadMaxTokens(body);
        if (requested is <= 0)
            return InvalidRequest("invalid_max_tokens", "max_tokens must be greater than zero.");

        var maxOutput = requested ?? client.MaxTokensPerRequest - promptEstimate;
        if (maxOutput <= 0 || promptEstimate + maxOutput > client.MaxTokensPerRequest)
        {
            return InvalidRequest("token_limit_exceeded",
                $"This request may use about {promptEstimate} input tokens plus max_tokens {Math.Max(maxOutput, 0)}, "
                + $"above the limit of {client.MaxTokensPerRequest} tokens per request for key '{client.Name}'.");
        }

        body.Remove("max_completion_tokens");
        body["max_tokens"] = maxOutput;
        body["stream"] = false;

        // Pre-call check with the worst case, so one large request cannot jump over the monthly ceiling.
        var price = budgets.PriceOf(model);
        var maxCost = CostCalculator.CostMicros(price, promptEstimate, maxOutput);
        var month = UsageLedger.MonthOf(clock.GetUtcNow());
        var check = await guard.TryReserveAsync(client, month, maxCost, ct);

        if (check.Verdict == BudgetVerdict.Exhausted)
        {
            return InsufficientQuota(
                $"Monthly budget for key '{client.Name}' is exhausted: {Usd(check.SpentMicros)} of {Usd(check.BudgetMicros)} USD used in {month}. "
                + "Requests are blocked until next month.");
        }

        if (check.Verdict == BudgetVerdict.InsufficientForRequest)
        {
            return InsufficientQuota(
                $"This request could cost up to {Usd(maxCost)} USD (about {promptEstimate} input tokens plus max_tokens {maxOutput}), "
                + $"but only {Usd(check.AvailableMicros)} USD are left in {month} for key '{client.Name}'. Lower max_tokens or wait for next month.");
        }

        ProviderReply reply;
        try
        {
            reply = await router.CompleteAsync(body, ct);
        }
        catch (Exception ex)
        {
            await guard.CancelAsync(client, maxCost);
            if (ex is AllProvidersFailedException)
                return OpenAiErrors.Result(StatusCodes.Status502BadGateway, "upstream_error", "providers_unavailable", ex.Message);
            throw;
        }

        var (promptTokens, completionTokens, estimated) = ReadUsage(reply.Body, promptEstimate);
        var cost = CostCalculator.CostMicros(price, promptTokens, completionTokens);
        var spent = await guard.CommitAsync(client, maxCost, new UsageEntry(
            client.Name, month, model, reply.Provider, promptTokens, completionTokens, cost, estimated, clock.GetUtcNow()));
        await alerter.CheckAsync(client, month, spent);

        http.Response.Headers[ProviderHeader] = reply.Provider;
        http.Response.Headers[CostHeader] = Usd(cost);
        http.Response.Headers[RemainingHeader] = Usd(Math.Max(0, check.BudgetMicros - spent));
        return Results.Json(reply.Body);
    }

    /// <summary>Returns null for anything that is not a UTF-8 JSON object. Strings are decoded lazily, so UTF-8 is checked up front.</summary>
    private static async Task<JsonObject?> ReadBodyAsync(HttpRequest request, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await request.Body.CopyToAsync(buffer, ct);
        var bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        if (!Utf8.IsValid(bytes))
            return null;

        try
        {
            return JsonNode.Parse(bytes) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static int? ReadMaxTokens(JsonObject body)
    {
        foreach (var field in (string[])["max_completion_tokens", "max_tokens"])
        {
            if (body[field] is JsonValue value && value.TryGetValue(out int tokens))
                return tokens;
        }

        return null;
    }

    /// <summary>Uses the provider's usage numbers; if they are missing, falls back to the estimate.</summary>
    private static (long Prompt, long Completion, bool Estimated) ReadUsage(JsonObject reply, int promptEstimate)
    {
        if (reply["usage"] is JsonObject usage
            && usage["prompt_tokens"] is JsonValue prompt && prompt.TryGetValue(out long promptTokens)
            && usage["completion_tokens"] is JsonValue completion && completion.TryGetValue(out long completionTokens))
        {
            return (promptTokens, completionTokens, false);
        }

        var answer = reply["choices"] is JsonArray { Count: > 0 } choices
            && choices[0] is JsonObject first
            && first["message"] is JsonObject message
            && message["content"] is JsonValue content
            && content.TryGetValue(out string? text)
                ? text
                : "";
        return (promptEstimate, TokenEstimator.EstimateText(answer), true);
    }

    private static string Usd(long micros) => CostCalculator.FormatUsd(micros);

    private static IResult InvalidRequest(string code, string message) =>
        OpenAiErrors.Result(StatusCodes.Status400BadRequest, "invalid_request_error", code, message);

    private static IResult InsufficientQuota(string message) =>
        OpenAiErrors.Result(StatusCodes.Status429TooManyRequests, "insufficient_quota", "insufficient_quota", message);
}
