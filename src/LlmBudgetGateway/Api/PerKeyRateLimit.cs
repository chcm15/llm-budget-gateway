using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace LlmBudgetGateway.Api;

/// <summary>Native ASP.NET Core rate limiter, one fixed one-minute window per virtual key (requestsPerMinute).</summary>
public static class PerKeyRateLimit
{
    public const string PolicyName = "per-key";

    public static void Configure(RateLimiterOptions options)
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

        options.AddPolicy(PolicyName, http =>
        {
            var client = VirtualKeyMiddleware.ClientOf(http);
            if (client is null)
                return RateLimitPartition.GetNoLimiter("anonymous");

            return RateLimitPartition.GetFixedWindowLimiter(client.Name, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = client.RequestsPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            });
        });

        options.OnRejected = async (context, _) =>
        {
            var http = context.HttpContext;
            var client = VirtualKeyMiddleware.ClientOf(http);
            if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                http.Response.Headers.RetryAfter = Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);

            await OpenAiErrors.WriteAsync(http, StatusCodes.Status429TooManyRequests, "requests", "rate_limit_exceeded",
                $"Rate limit reached for key '{client?.Name}': {client?.RequestsPerMinute} requests per minute.");
        };
    }
}
