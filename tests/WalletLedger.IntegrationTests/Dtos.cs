namespace WalletLedger.IntegrationTests;

public sealed record WalletDto(Guid Id, string OwnerId, string Currency, decimal Balance, string Status);

public sealed record EntryDto(Guid WalletId, decimal Amount, decimal BalanceAfter);

public sealed record TransactionDto(Guid Id, string Type, decimal Amount, string Currency, string? Reference, Guid? ReversesTransactionId, Guid? ReversedByTransactionId, List<EntryDto> Entries);

public sealed record ProblemDto(int Status, string Title, string? Detail, string Code);

public sealed record StatementLineDto(long Sequence, Guid TransactionId, string Type, decimal Amount, decimal BalanceAfter, string? Reference);

public sealed record StatementDto(Guid WalletId, string Currency, List<StatementLineDto> Items, long? NextCursor);

public sealed record IntegrityDto(bool Balanced, int WalletsOutOfSync, int UnbalancedTransactions);