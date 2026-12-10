using LlmBudgetGateway.Accounting;
using LlmBudgetGateway.Budgets;

namespace LlmBudgetGateway.Tests;

public sealed class CostCalculatorTests
{
    [Fact]
    public void Cost_is_tokens_times_price_per_million()
    {
        var price = new ModelPrice(InputPerMillion: 4.20m, OutputPerMillion: 12.60m);

        // 1,000 x 4.2 + 500 x 12.6 = 10,500 micro-dollars
        var micros = CostCalculator.CostMicros(price, promptTokens: 1_000, completionTokens: 500);

        Assert.Equal(10_500, micros);
        Assert.Equal(0.0105m, CostCalculator.ToUsd(micros));
    }

    [Fact]
    public void Fractions_of_a_micro_dollar_are_rounded_up()
    {
        var price = new ModelPrice(InputPerMillion: 0.70m, OutputPerMillion: 2.30m);

        Assert.Equal(1, CostCalculator.CostMicros(price, promptTokens: 1, completionTokens: 0)); // 0.7
        Assert.Equal(4, CostCalculator.CostMicros(price, promptTokens: 2, completionTokens: 1)); // 1.4 + 2.3 = 3.7
    }

    [Fact]
    public void Token_estimate_uses_about_four_characters_per_token()
    {
        Assert.Equal(3, TokenEstimator.EstimateText("twelve chars"));
        Assert.Equal(1, TokenEstimator.EstimateText("abc"));
        Assert.Equal(0, TokenEstimator.EstimateText(""));
    }
}
