using System.Security.Cryptography;
using System.Text;

namespace WalletLedger.Api.Infrastructure;

/// <summary>
/// Requires an X-Api-Key header on every /v1 route. Keys come from configuration
/// (Auth:ApiKeys) and are compared in constant time.
/// </summary>
public sealed class ApiKeyMiddleware(RequestDelegate next, IConfiguration config)
{
    public const string Header = "X-Api-Key";

    private readonly byte[][] _keys = (config.GetSection("Auth:ApiKeys").Get<string[]>() ?? [])
        .Where(k => !string.IsNullOrWhiteSpace(k))
        .Select(k => Encoding.UTF8.GetBytes(k))
        .ToArray();

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Path.StartsWithSegments("/v1") && !IsValid(context.Request.Headers[Header].ToString()))
        {
            await Results.Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Missing or invalid API key",
                detail: $"Send a valid key in the {Header} header.",
                extensions: new Dictionary<string, object?> { ["code"] = "unauthorized" }).ExecuteAsync(context);
            return;
        }

        await next(context);
    }

    private bool IsValid(string supplied)
    {
        if (supplied.Length == 0)
        {
            return false;
        }

        var bytes = Encoding.UTF8.GetBytes(supplied);
        var match = false;
        foreach (var key in _keys)
        {
            match |= CryptographicOperations.FixedTimeEquals(bytes, key);
        }

        return match;
    }
}