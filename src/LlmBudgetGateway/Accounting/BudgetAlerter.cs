using LlmBudgetGateway.Budgets;

namespace LlmBudgetGateway.Accounting;

/// <summary>
/// Raises one alert per key and month when spending crosses the threshold in budgets.json (90% by default):
/// a structured log entry and, if ALERT_WEBHOOK_URL is set, a JSON POST to that address.
/// </summary>
public sealed class BudgetAlerter(
    UsageLedger ledger,
    BudgetBook budgets,
    IHttpClientFactory httpClients,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<BudgetAlerter> logger)
{
    public const string WebhookClient = "alert-webhook";
    private static readonly TimeSpan WebhookTimeout = TimeSpan.FromSeconds(3);

    public async Task CheckAsync(KeyBudget key, string month, long spentMicros)
    {
        var budgetMicros = CostCalculator.ToMicros(key.MonthlyBudgetUsd);
        var threshold = budgets.AlertAtPercent;
        if (spentMicros * 100 < budgetMicros * threshold)
            return;

        if (!await ledger.TryMarkAlertAsync(key.Name, month, threshold, clock.GetUtcNow()))
            return; // already alerted for this key and month

        var percentUsed = Math.Round(spentMicros * 100m / budgetMicros, 1);
        logger.LogWarning(
            "Budget alert: key {KeyName} used {PercentUsed}% of {BudgetUsd} USD in {Month} (threshold {ThresholdPercent}%)",
            key.Name, percentUsed, key.MonthlyBudgetUsd, month, threshold);

        var url = configuration["ALERT_WEBHOOK_URL"];
        if (string.IsNullOrWhiteSpace(url))
            return;

        var payload = new
        {
            @event = "budget.threshold_crossed",
            key = key.Name,
            month,
            thresholdPercent = threshold,
            percentUsed,
            spentUsd = CostCalculator.ToUsd(spentMicros),
            budgetUsd = key.MonthlyBudgetUsd,
        };

        try
        {
            using var timeout = new CancellationTokenSource(WebhookTimeout);
            using var response = await httpClients.CreateClient(WebhookClient).PostAsJsonAsync(url, payload, timeout.Token);
            response.EnsureSuccessStatusCode();
        }
        catch (Exception ex)
        {
            // The alert is already in the log and in the ledger; a failing or misconfigured webhook must not fail the request.
            logger.LogError(ex, "Budget alert webhook failed for key {KeyName}", key.Name);
        }
    }
}
