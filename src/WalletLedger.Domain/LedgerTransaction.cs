namespace WalletLedger.Domain;

public enum TransactionType
{
    Deposit,
    Withdrawal,
    Transfer,
    Reversal,
}

/// <summary>One business event. It owns two or more entries that always sum to zero.</summary>
public sealed class LedgerTransaction
{
    private readonly List<LedgerEntry> _entries = [];

    private LedgerTransaction()
    {
    }

    public Guid Id { get; private set; }

    public TransactionType Type { get; private set; }

    public string CurrencyCode { get; private set; } = "";

    /// <summary>The amount moved, always positive.</summary>
    public long Amount { get; private set; }

    public string? Reference { get; private set; }

    public string? IdempotencyKey { get; private set; }

    /// <summary>Hash of the original request, so a reused key with a different body is rejected.</summary>
    public string? RequestHash { get; private set; }

    public Guid? ReversesTransactionId { get; private set; }

    public Guid? ReversedByTransactionId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public IReadOnlyList<LedgerEntry> Entries => _entries;

    internal static LedgerTransaction Create(TransactionType type, Money amount, string? reference, string? idempotencyKey, string? requestHash, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        Type = type,
        CurrencyCode = amount.Currency.Code,
        Amount = amount.Minor,
        Reference = reference,
        IdempotencyKey = idempotencyKey,
        RequestHash = requestHash,
        CreatedAt = now,
    };

    internal void AddEntry(LedgerEntry entry) => _entries.Add(entry);

    internal void MarkReversal(Guid originalId) => ReversesTransactionId = originalId;

    internal void MarkReversedBy(Guid reversalId) => ReversedByTransactionId = reversalId;
}

/// <summary>
/// One line of the ledger: money into (positive) or out of (negative) one wallet.
/// Entries are append-only; mistakes are fixed with a reversal, never an update.
/// </summary>
public sealed class LedgerEntry
{
    private LedgerEntry()
    {
    }

    /// <summary>Database-assigned, strictly increasing. Used for statement paging.</summary>
    public long Sequence { get; private set; }

    public Guid Id { get; private set; }

    public Guid TransactionId { get; private set; }

    public Guid WalletId { get; private set; }

    public long Amount { get; private set; }

    /// <summary>The wallet balance straight after this entry, for cheap statements.</summary>
    public long BalanceAfter { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    internal static LedgerEntry Create(Guid transactionId, Guid walletId, long amount, long balanceAfter, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        TransactionId = transactionId,
        WalletId = walletId,
        Amount = amount,
        BalanceAfter = balanceAfter,
        CreatedAt = now,
    };
}