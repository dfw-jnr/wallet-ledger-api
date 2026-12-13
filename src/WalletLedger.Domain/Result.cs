namespace WalletLedger.Domain;

/// <summary>A business rule failure. <see cref="Code"/> is stable and safe to show to API clients.</summary>
public sealed record DomainError(string Code, string Message, ErrorKind Kind);

public enum ErrorKind
{
    Validation,
    NotFound,
    Conflict,
    BusinessRule,
}

public static class DomainErrors
{
    public static DomainError InvalidAmount(string message) => new("invalid_amount", message, ErrorKind.Validation);

    public static DomainError UnsupportedCurrency(string? code) =>
        new("unsupported_currency", $"Currency '{code}' is not supported. Use one of: {string.Join(", ", Currency.Codes)}.", ErrorKind.Validation);

    public static DomainError WalletNotFound(Guid id) => new("wallet_not_found", $"Wallet {id} was not found.", ErrorKind.NotFound);

    public static DomainError TransactionNotFound(Guid id) => new("transaction_not_found", $"Transaction {id} was not found.", ErrorKind.NotFound);

    public static DomainError InsufficientFunds(Guid walletId) =>
        new("insufficient_funds", $"Wallet {walletId} does not have enough available balance.", ErrorKind.BusinessRule);

    public static DomainError WalletFrozen(Guid walletId) => new("wallet_frozen", $"Wallet {walletId} is frozen.", ErrorKind.BusinessRule);

    public static DomainError CurrencyMismatch(string expected, string actual) =>
        new("currency_mismatch", $"Expected {expected} but got {actual}.", ErrorKind.BusinessRule);

    public static DomainError SameWallet() => new("same_wallet", "Source and destination wallets must be different.", ErrorKind.Validation);

    public static DomainError Unbalanced() => new("unbalanced_posting", "Ledger postings must sum to zero.", ErrorKind.BusinessRule);

    public static DomainError AlreadyReversed(Guid id) => new("already_reversed", $"Transaction {id} has already been reversed.", ErrorKind.Conflict);

    public static DomainError CannotReverseReversal(Guid id) =>
        new("cannot_reverse_reversal", $"Transaction {id} is itself a reversal and cannot be reversed.", ErrorKind.BusinessRule);

    public static DomainError IdempotencyKeyReused() =>
        new("idempotency_key_reused", "This Idempotency-Key was already used with a different request.", ErrorKind.Conflict);
}

/// <summary>Either a value or a <see cref="DomainError"/>. Business failures are values, not exceptions.</summary>
public readonly struct Result<T>
{
    private readonly T? _value;

    private Result(T? value, DomainError? error)
    {
        _value = value;
        Error = error;
    }

    public DomainError? Error { get; }

    public bool IsSuccess => Error is null;

    public T Value => IsSuccess ? _value! : throw new InvalidOperationException($"Result failed: {Error!.Code}");

    public static implicit operator Result<T>(T value) => new(value, null);

    public static implicit operator Result<T>(DomainError error) => new(default, error);

    public static Result<T> From(T value) => new(value, null);

    public Result<TOut> Then<TOut>(Func<T, Result<TOut>> next) => IsSuccess ? next(_value!) : Error!;
}