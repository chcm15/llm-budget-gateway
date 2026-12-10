using LlmBudgetGateway.Budgets;

namespace LlmBudgetGateway.Tests;

public sealed class ConfigurationTests
{
    [Fact]
    public async Task Invalid_budget_file_stops_the_gateway_at_startup()
    {
        const string invalid = """
            {
              "models": { "modelo-a": { "inputPerMillion": 1, "outputPerMillion": 1 } },
              "keys": [
                {
                  "name": "broken",
                  "sha256": "plain-text-instead-of-a-hash",
                  "monthlyBudgetUsd": -5,
                  "allowedModels": ["modelo-x"],
                  "requestsPerMinute": 0,
                  "maxTokensPerRequest": 100
                }
              ]
            }
            """;
        await using var gateway = new GatewayFactory(budgetsJson: invalid);

        var error = Assert.ThrowsAny<Exception>(() => gateway.CreateClient());

        var details = error.ToString();
        Assert.Contains("Invalid budget configuration", details);
        Assert.Contains("sha256 must be the 64 hex characters", details);
        Assert.Contains("monthlyBudgetUsd must be greater than zero", details);
        Assert.Contains("requestsPerMinute must be greater than zero", details);
        Assert.Contains("allowed model 'modelo-x' has no price", details);
    }

    [Fact]
    public void Misspelled_field_is_reported_by_name()
    {
        var hash = new string('a', 64);
        var directory = Directory.CreateTempSubdirectory("llm-budget-gateway-tests-");
        var path = Path.Combine(directory.FullName, "budgets.json");
        File.WriteAllText(path, $$"""
            {
              "models": { "modelo-a": { "inputPerMillion": 1, "outputPerMillion": 1 } },
              "keys": [
                {
                  "name": "typo",
                  "sha256": "{{hash}}",
                  "monthlyBudget": 5,
                  "allowedModels": ["modelo-a"],
                  "requestsPerMinute": 10,
                  "maxTokensPerRequest": 100
                }
              ]
            }
            """);

        var error = Assert.Throws<BudgetConfigurationException>(() => BudgetBook.Load(path));
        directory.Delete(recursive: true);

        Assert.Contains("'monthlyBudget'", error.Message);
    }

    [Fact]
    public void Sample_budget_file_is_valid_and_matches_the_demo_keys_in_the_readme()
    {
        var book = BudgetBook.Load(Path.Combine(AppContext.BaseDirectory, "sample-budgets.json"));

        Assert.Equal("team-alpha", book.FindByKey("demo-team-alpha")?.Name);
        Assert.Equal("team-beta", book.FindByKey("demo-team-beta")?.Name);
        Assert.Equal("team-trial", book.FindByKey("demo-team-trial")?.Name);
    }
}
