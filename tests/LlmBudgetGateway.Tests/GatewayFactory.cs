using LlmBudgetGateway.Accounting;
using LlmBudgetGateway.Providers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LlmBudgetGateway.Tests;

/// <summary>
/// Runs the real gateway in memory with its own budget file, SQLite ledger, clock and webhook receiver.
/// Providers are always the in-process fakes: tests never touch the network.
/// </summary>
public sealed class GatewayFactory : WebApplicationFactory<Program>
{
    private readonly string _directory = Directory.CreateTempSubdirectory("llm-budget-gateway-tests-").FullName;
    private readonly Dictionary<string, string?> _settings;

    public GatewayFactory(IReadOnlyDictionary<string, string?>? settings = null, string? budgetsJson = null)
    {
        var budgetsPath = Path.Combine(_directory, "budgets.json");
        File.WriteAllText(budgetsPath, budgetsJson ?? TestBudgets.Json());

        _settings = new Dictionary<string, string?>
        {
            ["Gateway:BudgetsPath"] = budgetsPath,
            ["Gateway:LedgerPath"] = Path.Combine(_directory, "usage.db"),

            // Blank out any real upstream that may exist in the machine environment.
            ["UPSTREAM_BASE_URL"] = "",
            ["UPSTREAM_API_KEY"] = "",
            ["UPSTREAM_MODEL"] = "",

            ["GATEWAY_ADMIN_KEY"] = DemoKeys.Admin,
            ["ALERT_WEBHOOK_URL"] = WebhookRecorder.Url,

            // Short timeouts keep the resilience tests fast.
            ["Resilience:AttemptTimeoutMs"] = "200",
            ["Resilience:MaxRetries"] = "1",
            ["Resilience:RetryBaseDelayMs"] = "10",
            ["FakeProviders:Primary:DelayMs"] = "0",
            ["FakeProviders:Primary:FailureRate"] = "0",
            ["FakeProviders:Secondary:DelayMs"] = "0",
            ["FakeProviders:Secondary:FailureRate"] = "0",
        };

        if (settings is not null)
        {
            foreach (var (key, value) in settings)
                _settings[key] = value;
        }
    }

    public ManualTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));

    public WebhookRecorder Webhook { get; } = new();

    public FakeUpstreamStats Upstream => Services.GetRequiredService<FakeUpstreamStats>();

    /// <summary>Writes spending straight into the ledger for the current month of the test clock.</summary>
    public Task SeedSpendAsync(string keyName, decimal usd)
    {
        var now = Clock.GetUtcNow();
        var entry = new UsageEntry(keyName, UsageLedger.MonthOf(now), "modelo-a", "seed", 0, 0, CostCalculator.ToMicros(usd), false, now);
        return Services.GetRequiredService<UsageLedger>().RecordAsync(entry, TestContext.Current.CancellationToken);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(_settings));
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(Clock);
            services.AddHttpClient(BudgetAlerter.WebhookClient).ConfigurePrimaryHttpMessageHandler(Webhook.CreateHandler);
        });
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: a leftover temp folder does not affect other tests.
        }
    }
}
