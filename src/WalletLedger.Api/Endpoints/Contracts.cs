using WalletLedger.Domain;

namespace WalletLedger.Api.Endpoints;

public sealed record OpenWalletRequest(string? OwnerId, string? Currency);

public sealed record AmountRequest(decimal Amount, string? Reference);

public sealed record TransferRequest(Guid SourceWalletId, Guid DestinationWalletId, decimal Amount, string? Reference);

public sealed record ReversalRequest(string? Reason);

public sealed record WalletResponse(Guid Id, string OwnerId, string Currency, decimal Balance, string Status, DateTimeOffset CreatedAt)
{
    public static WalletResponse From(Wallet w) =>
        new(w.Id, w.OwnerId, w.CurrencyCode, w.BalanceMoney.ToDecimal(), w.Status.ToString(), w.CreatedAt);
}

public sealed record EntryResponse(Guid WalletId, decimal Amount, decimal BalanceAfter);

public sealed record TransactionResponse(
    Guid Id,
    string Type,
    decimal Amount,
    string Currency,
    string? Reference,
    Guid? ReversesTransactionId,
    Guid? ReversedByTransactionId,
    DateTimeOffset CreatedAt,
    IReadOnlyList<EntryResponse> Entries)
{
    public static TransactionResponse From(LedgerTransaction t)
    {
        var currency = WalletLedger.Domain.Currency.Get(t.CurrencyCode);
        decimal D(long minor) => new Money(minor, currency).ToDecimal();
        return new(
            t.Id, t.Type.ToString(), D(t.Amount), t.CurrencyCode, t.Reference, t.ReversesTransactionId, t.ReversedByTransactionId, t.CreatedAt,
            t.Entries.Select(e => new EntryResponse(e.WalletId, D(e.Amount), D(e.BalanceAfter))).ToList());
    }
}

public sealed record StatementLine(long Sequence, Guid TransactionId, string Type, decimal Amount, decimal BalanceAfter, string? Reference, DateTimeOffset CreatedAt);

public sealed record StatementResponse(Guid WalletId, string Currency, IReadOnlyList<StatementLine> Items, long? NextCursor);

public sealed record CurrencyTotal(string Currency, decimal Total);

public sealed record IntegrityReport(bool Balanced, IReadOnlyList<CurrencyTotal> Currencies, int WalletsOutOfSync, int UnbalancedTransactions);