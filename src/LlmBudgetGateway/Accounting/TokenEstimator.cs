using System.Text.Json.Nodes;

namespace LlmBudgetGateway.Accounting;

/// <summary>
/// Rough token count (about four characters per token). Used for the pre-call budget check and
/// when a provider does not report usage. Real tokenizers differ by model.
/// </summary>
public static class TokenEstimator
{
    private const int PerMessageOverhead = 4;
    private const int ReplyPriming = 3;

    public static int EstimatePrompt(JsonArray messages) =>
        ReplyPriming + messages.Sum(m => PerMessageOverhead + EstimateText(ContentText(m?["content"])));

    public static int EstimateText(string text) => (text.Length + 3) / 4;

    private static string ContentText(JsonNode? content) => content switch
    {
        null => "",
        JsonValue value when value.TryGetValue(out string? text) => text,
        _ => content.ToJsonString(), // multi-part content: count the raw JSON, a safe overestimate
    };
}
