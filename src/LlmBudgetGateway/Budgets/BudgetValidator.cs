namespace LlmBudgetGateway.Budgets;

/// <summary>Semantic rules for budgets.json. Structural problems (missing or unknown fields) are caught while parsing.</summary>
public static class BudgetValidator
{
    public static IReadOnlyList<string> Validate(BudgetFile file)
    {
        var errors = new List<string>();

        if (file.AlertAtPercent is < 1 or > 99)
            errors.Add("alertAtPercent must be between 1 and 99.");

        if (file.Models.Count == 0)
            errors.Add("models must list at least one model with its prices.");

        foreach (var (model, price) in file.Models)
        {
            if (price.InputPerMillion < 0 || price.OutputPerMillion < 0)
                errors.Add($"models.{model}: prices cannot be negative.");
        }

        if (file.Keys.Count == 0)
            errors.Add("keys must list at least one virtual key.");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < file.Keys.Count; i++)
        {
            var key = file.Keys[i];
            var at = $"keys[{i}] ({key.Name})";

            if (string.IsNullOrWhiteSpace(key.Name))
                errors.Add($"keys[{i}]: name is required.");
            else if (!names.Add(key.Name))
                errors.Add($"{at}: name is duplicated.");

            if (!IsSha256Hex(key.Sha256))
                errors.Add($"{at}: sha256 must be the 64 hex characters of the SHA-256 of the key, never the key itself.");
            else if (!hashes.Add(key.Sha256))
                errors.Add($"{at}: sha256 is duplicated.");

            if (key.MonthlyBudgetUsd <= 0)
                errors.Add($"{at}: monthlyBudgetUsd must be greater than zero.");

            if (key.RequestsPerMinute <= 0)
                errors.Add($"{at}: requestsPerMinute must be greater than zero.");

            if (key.MaxTokensPerRequest <= 0)
                errors.Add($"{at}: maxTokensPerRequest must be greater than zero.");

            if (key.AllowedModels.Count == 0)
                errors.Add($"{at}: allowedModels must list at least one model.");

            foreach (var model in key.AllowedModels.Where(m => !file.Models.ContainsKey(m)))
                errors.Add($"{at}: allowed model '{model}' has no price in models.");
        }

        return errors;
    }

    private static bool IsSha256Hex(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigit);
}
