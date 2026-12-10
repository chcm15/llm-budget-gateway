using System.Globalization;
using LlmBudgetGateway.Budgets;

namespace LlmBudgetGateway.Accounting;

/// <summary>
/// Money is kept as whole micro-dollars (1 USD = 1,000,000) so sums never drift.
/// Prices are USD per million tokens, so tokens x price is already in micro-dollars.
/// </summary>
public static class CostCalculator
{
    /// <summary>Rounded up: the ledger may over-charge by less than one micro-dollar, never under-charge.</summary>
    public static long CostMicros(ModelPrice price, long promptTokens, long completionTokens) =>
        (long)Math.Ceiling(promptTokens * price.InputPerMillion + completionTokens * price.OutputPerMillion);

    public static long ToMicros(decimal usd) => (long)Math.Ceiling(usd * 1_000_000m);

    public static decimal ToUsd(long micros) => micros / 1_000_000m;

    public static string FormatUsd(long micros) => ToUsd(micros).ToString("0.######", CultureInfo.InvariantCulture);
}
