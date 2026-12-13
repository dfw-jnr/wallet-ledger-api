namespace WalletLedger.Domain;

/// <summary>Request details that are stored with a transaction.</summary>
public sealed record PostingContext(string? Reference, string? IdempotencyKey, string? RequestHash, DateTimeOffset Now);

/// <summary>
/// The double-entry rules. Every operation becomes a set of (wallet, amount) legs that
/// must sum to zero; balances change only through here. Callers must have the wallets
/// locked (see LedgerService) so the checks and the writes cannot interleave.
/// </summary>
public static class Ledger
{
    public static Result<LedgerTransaction> Deposit(Wallet settlement, Wallet wallet, decimal amount, PostingContext ctx) =>
        Money.Positive(amount, wallet.Currency).Then(money =>
            Post(TransactionType.Deposit, money, ctx, [(settlement, -money.Minor), (wallet, money.Minor)]));

    public static Result<LedgerTransaction> Withdraw(Wallet wallet, Wallet settlement, decimal amount, PostingContext ctx) =>
        Money.Positive(amount, wallet.Currency).Then(money =>
            Post(TransactionType.Withdrawal, money, ctx, [(wallet, -money.Minor), (settlement, money.Minor)]));

    public static Result<LedgerTransaction> Transfer(Wallet source, Wallet destination, decimal amount, PostingContext ctx)
    {
        if (source.Id == destination.Id)
        {
            return DomainErrors.SameWallet();
        }

        if (source.CurrencyCode != destination.CurrencyCode)
        {
            return DomainErrors.CurrencyMismatch(source.CurrencyCode, destination.CurrencyCode);
        }

        return Money.Positive(amount, source.Currency).Then(money =>
            Post(TransactionType.Transfer, money, ctx, [(source, -money.Minor), (destination, money.Minor)]));
    }

    /// <summary>
    /// Undo a transaction by posting the opposite entries. The original stays in the ledger.
    /// Fails if a customer wallet no longer holds the money (it would go negative).
    /// </summary>
    public static Result<LedgerTransaction> Reverse(LedgerTransaction original, IReadOnlyDictionary<Guid, Wallet> wallets, PostingContext ctx)
    {
        if (original.Type == TransactionType.Reversal)
        {
            return DomainErrors.CannotReverseReversal(original.Id);
        }

        if (original.ReversedByTransactionId is not null)
        {
            return DomainErrors.AlreadyReversed(original.Id);
        }

        var legs = original.Entries.Select(e => (wallets[e.WalletId], -e.Amount)).ToList();
        var money = new Money(original.Amount, Currency.Get(original.CurrencyCode));
        var result = Post(TransactionType.Reversal, money, ctx, legs, allowFrozen: true);
        if (result.IsSuccess)
        {
            result.Value.MarkReversal(original.Id);
            original.MarkReversedBy(result.Value.Id);
        }

        return result;
    }

    private static Result<LedgerTransaction> Post(
        TransactionType type, Money money, PostingContext ctx, IReadOnlyList<(Wallet Wallet, long Amount)> legs, bool allowFrozen = false)
    {
        if (legs.Sum(l => l.Amount) != 0)
        {
            return DomainErrors.Unbalanced();
        }

        foreach (var (wallet, amount) in legs)
        {
            if (wallet.CurrencyCode != money.Currency.Code)
            {
                return DomainErrors.CurrencyMismatch(money.Currency.Code, wallet.CurrencyCode);
            }

            // Frozen wallets can still receive a reversal so a mistaken payment can be pulled back.
            if (allowFrozen && wallet.Status == WalletStatus.Frozen)
            {
                if (!wallet.IsSystem && wallet.Balance + amount < 0)
                {
                    return DomainErrors.InsufficientFunds(wallet.Id);
                }

                continue;
            }

            var check = wallet.CanApply(amount);
            if (!check.IsSuccess)
            {
                return check.Error!;
            }
        }

        var tx = LedgerTransaction.Create(type, money, ctx.Reference, ctx.IdempotencyKey, ctx.RequestHash, ctx.Now);
        foreach (var (wallet, amount) in legs)
        {
            wallet.Apply(amount);
            tx.AddEntry(LedgerEntry.Create(tx.Id, wallet.Id, amount, wallet.Balance, ctx.Now));
        }

        return tx;
    }
}