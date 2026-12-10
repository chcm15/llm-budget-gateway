using System.Globalization;
using LlmBudgetGateway.Accounting;
using LlmBudgetGateway.Budgets;

namespace LlmBudgetGateway.Api;

public sealed record KeyUsageReport(
    string Name,
    decimal BudgetUsd,
    decimal SpentUsd,
    decimal RemainingUsd,
    decimal PercentUsed,
    long Requests,
    long PromptTokens,
    long CompletionTokens,
    DateTimeOffset? AlertSentAt);

public sealed record UsageReport(string Month, IReadOnlyList<KeyUsageReport> Keys);

public static class AdminEndpoints
{
    /// <summary>GET /admin/usage?month=yyyy-MM: spending and balance per key. Requires GATEWAY_ADMIN_KEY as bearer token.</summary>
    public static async Task<IResult> UsageAsync(
        HttpContext http,
        string? month,
        BudgetBook budgets,
        UsageLedger ledger,
        IConfiguration configuration,
        TimeProvider clock,
        CancellationToken ct)
    {
        var adminKey = configuration["GATEWAY_ADMIN_KEY"];
        if (string.IsNullOrWhiteSpace(adminKey))
        {
            return OpenAiErrors.Result(StatusCodes.Status403Forbidden, "permission_error", "admin_disabled",
                "Admin routes are disabled. Set GATEWAY_ADMIN_KEY to enable them.");
        }

        var presented = VirtualKeyMiddleware.BearerToken(http.Request);
        if (presented is null || !KeyHasher.SecretEquals(presented, adminKey))
        {
            http.Response.Headers.WWWAuthenticate = "Bearer";
            return OpenAiErrors.Result(StatusCodes.Status401Unauthorized, "invalid_request_error", "invalid_admin_key",
                "Missing or wrong admin key.");
        }

        month ??= UsageLedger.MonthOf(clock.GetUtcNow());
        if (!DateTime.TryParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            return OpenAiErrors.Result(StatusCodes.Status400BadRequest, "invalid_request_error", "invalid_month", "month must use the format yyyy-MM.");

        var report = new List<KeyUsageReport>();
        foreach (var key in budgets.Keys)
        {
            var usage = await ledger.GetMonthAsync(key.Name, month, ct);
            var budget = CostCalculator.ToMicros(key.MonthlyBudgetUsd);
            report.Add(new KeyUsageReport(
                key.Name,
                key.MonthlyBudgetUsd,
                CostCalculator.ToUsd(usage.CostMicros),
                CostCalculator.ToUsd(Math.Max(0, budget - usage.CostMicros)),
                Math.Round(usage.CostMicros * 100m / budget, 2),
                usage.Requests,
                usage.PromptTokens,
                usage.CompletionTokens,
                await ledger.GetFirstAlertAsync(key.Name, month, ct)));
        }

        return Results.Ok(new UsageReport(month, report));
    }
}
