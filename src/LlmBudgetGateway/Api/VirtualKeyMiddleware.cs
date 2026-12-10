using LlmBudgetGateway.Budgets;

namespace LlmBudgetGateway.Api;

/// <summary>
/// Resolves "Authorization: Bearer &lt;virtual key&gt;" to its budget by SHA-256. Runs before the rate limiter,
/// so limits are partitioned by key and unknown keys never consume anyone's quota.
/// </summary>
public sealed class VirtualKeyMiddleware(RequestDelegate next)
{
    private const string ClientItem = "gateway.client";

    public async Task InvokeAsync(HttpContext http, BudgetBook budgets)
    {
        var presented = BearerToken(http.Request);
        var client = presented is null ? null : budgets.FindByKey(presented);
        if (client is null)
        {
            http.Response.Headers.WWWAuthenticate = "Bearer";
            await OpenAiErrors.WriteAsync(http, StatusCodes.Status401Unauthorized, "invalid_request_error", "invalid_api_key",
                "Missing or unknown virtual key. Send it as 'Authorization: Bearer <key>'.");
            return;
        }

        http.Items[ClientItem] = client;
        await next(http);
    }

    public static KeyBudget? ClientOf(HttpContext http) => http.Items.TryGetValue(ClientItem, out var value) ? value as KeyBudget : null;

    public static string? BearerToken(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        const string scheme = "Bearer ";
        return header.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) && header.Length > scheme.Length
            ? header[scheme.Length..].Trim()
            : null;
    }
}
