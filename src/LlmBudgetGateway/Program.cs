using LlmBudgetGateway.Accounting;
using LlmBudgetGateway.Api;
using LlmBudgetGateway.Budgets;
using LlmBudgetGateway.Providers;
using Microsoft.Extensions.DependencyInjection.Extensions;

var builder = WebApplication.CreateBuilder(args);

builder.Services.TryAddSingleton(TimeProvider.System);

builder.Services.AddSingleton(sp => BudgetBook.Load(PathFromConfig(sp, "Gateway:BudgetsPath", "budgets.json")));
builder.Services.AddSingleton(sp => new UsageLedger(PathFromConfig(sp, "Gateway:LedgerPath", "data/usage.db")));
builder.Services.AddSingleton<BudgetGuard>();
builder.Services.AddSingleton<BudgetAlerter>();
builder.Services.AddHttpClient(BudgetAlerter.WebhookClient);
builder.Services.AddProviders(builder.Configuration);

builder.Services.AddRateLimiter(PerKeyRateLimit.Configure);
builder.Services.AddHealthChecks().AddCheck<LedgerHealthCheck>("ledger");

var app = builder.Build();

// Fail fast: an invalid budgets.json, upstream URL or ledger stops the gateway before it accepts traffic.
app.Services.GetRequiredService<BudgetBook>();
UpstreamSettings.From(app.Configuration);
app.Services.GetRequiredService<UsageLedger>().EnsureCreated();

app.UseWhen(http => http.Request.Path.StartsWithSegments("/v1"), v1 => v1.UseMiddleware<VirtualKeyMiddleware>());
app.UseRateLimiter();

app.MapPost("/v1/chat/completions", ChatCompletionsEndpoint.HandleAsync).RequireRateLimiting(PerKeyRateLimit.PolicyName);
app.MapGet("/admin/usage", AdminEndpoints.UsageAsync);
app.MapHealthChecks("/health");

app.Run();

static string PathFromConfig(IServiceProvider sp, string key, string fallback)
{
    var configured = sp.GetRequiredService<IConfiguration>()[key];
    var contentRoot = sp.GetRequiredService<IHostEnvironment>().ContentRootPath;
    return Path.GetFullPath(string.IsNullOrWhiteSpace(configured) ? fallback : configured, contentRoot);
}
