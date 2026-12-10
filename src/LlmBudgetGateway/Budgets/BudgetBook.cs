using System.Text.Json;
using System.Text.Json.Serialization;

namespace LlmBudgetGateway.Budgets;

/// <summary>Validated, read-only view of budgets.json. Loading fails with every problem listed at once.</summary>
public sealed class BudgetBook
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    private readonly BudgetFile _file;
    private readonly Dictionary<string, KeyBudget> _byHash;

    private BudgetBook(BudgetFile file)
    {
        _file = file;
        _byHash = file.Keys.ToDictionary(k => k.Sha256, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<KeyBudget> Keys => _file.Keys;

    public int AlertAtPercent => _file.AlertAtPercent;

    public KeyBudget? FindByKey(string plainKey) => _byHash.GetValueOrDefault(KeyHasher.Sha256Hex(plainKey));

    public ModelPrice PriceOf(string model) => _file.Models[model];

    public static BudgetBook Load(string path)
    {
        if (!File.Exists(path))
            throw new BudgetConfigurationException(path, ["file not found."]);

        BudgetFile? file;
        try
        {
            file = JsonSerializer.Deserialize<BudgetFile>(File.ReadAllText(path), JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new BudgetConfigurationException(path, [ex.Message]);
        }

        if (file is null)
            throw new BudgetConfigurationException(path, ["file is empty."]);

        var errors = BudgetValidator.Validate(file);
        if (errors.Count > 0)
            throw new BudgetConfigurationException(path, errors);

        return new BudgetBook(file);
    }
}

public sealed class BudgetConfigurationException(string path, IReadOnlyList<string> errors)
    : Exception($"Invalid budget configuration in '{path}':{Environment.NewLine}"
        + string.Join(Environment.NewLine, errors.Select(e => $"  - {e}")))
{
    public IReadOnlyList<string> Errors { get; } = errors;
}
