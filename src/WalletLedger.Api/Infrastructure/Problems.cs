using WalletLedger.Domain;

namespace WalletLedger.Api.Infrastructure;

/// <summary>Turns domain errors into RFC 9457 problem responses with a stable "code".</summary>
public static class Problems
{
    public static IResult From(DomainError error) => Results.Problem(
        statusCode: error.Kind switch
        {
            ErrorKind.Validation => StatusCodes.Status400BadRequest,
            ErrorKind.NotFound => StatusCodes.Status404NotFound,
            ErrorKind.Conflict => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status422UnprocessableEntity,
        },
        title: Title(error.Code),
        detail: error.Message,
        extensions: new Dictionary<string, object?> { ["code"] = error.Code });

    public static IResult Validation(string code, string message) =>
        From(new DomainError(code, message, ErrorKind.Validation));

    private static string Title(string code) =>
        char.ToUpperInvariant(code[0]) + code[1..].Replace('_', ' ');
}