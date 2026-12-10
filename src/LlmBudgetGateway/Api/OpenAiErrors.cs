namespace LlmBudgetGateway.Api;

public sealed record ErrorEnvelope(ErrorBody Error);

public sealed record ErrorBody(string Message, string Type, string? Param, string Code);

/// <summary>Errors in the shape OpenAI-compatible clients already understand: {"error": {message, type, param, code}}.</summary>
public static class OpenAiErrors
{
    public static IResult Result(int status, string type, string code, string message) =>
        Results.Json(new ErrorEnvelope(new ErrorBody(message, type, null, code)), statusCode: status);

    public static Task WriteAsync(HttpContext http, int status, string type, string code, string message)
    {
        http.Response.StatusCode = status;
        return http.Response.WriteAsJsonAsync(new ErrorEnvelope(new ErrorBody(message, type, null, code)));
    }
}
