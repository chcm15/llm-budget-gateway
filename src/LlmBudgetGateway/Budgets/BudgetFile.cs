namespace LlmBudgetGateway.Budgets;

/// <summary>Shape of budgets.json: the budget rules live in version control, next to the code.</summary>
public sealed record BudgetFile(
    IReadOnlyDictionary<string, ModelPrice> Models,
    IReadOnlyList<KeyBudget> Keys,
    int AlertAtPercent = 90,
    string? Note = null);

/// <summary>Example price in USD per one million tokens. The values shipped in this repository are fictitious.</summary>
public sealed record ModelPrice(decimal InputPerMillion, decimal OutputPerMillion);

/// <summary>Limits for one virtual key. Only the SHA-256 of the key is stored, never the key itself.</summary>
public sealed record KeyBudget(
    string Name,
    string Sha256,
    decimal MonthlyBudgetUsd,
    IReadOnlyList<string> AllowedModels,
    int RequestsPerMinute,
    int MaxTokensPerRequest);
