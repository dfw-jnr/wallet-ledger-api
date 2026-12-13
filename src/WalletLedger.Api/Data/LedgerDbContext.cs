using Microsoft.EntityFrameworkCore;

using WalletLedger.Domain;

namespace WalletLedger.Api.Data;

public sealed class LedgerDbContext(DbContextOptions<LedgerDbContext> options) : DbContext(options)
{
    public DbSet<Wallet> Wallets => Set<Wallet>();

    public DbSet<LedgerTransaction> Transactions => Set<LedgerTransaction>();

    public DbSet<LedgerEntry> Entries => Set<LedgerEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Wallet>(w =>
        {
            w.ToTable("wallets", t =>
                // Safety net under the domain rule: customer wallets can never go negative.
                t.HasCheckConstraint("ck_wallets_no_overdraft", "is_system OR balance >= 0"));
            w.HasKey(x => x.Id);
            w.Property(x => x.OwnerId).HasMaxLength(64).IsRequired();
            w.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength().IsRequired();
            w.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            w.Ignore(x => x.Currency);
            w.Ignore(x => x.BalanceMoney);
            w.HasIndex(x => x.OwnerId);
            w.HasData(SettlementWallets.All.Select(s => new
            {
                s.Id,
                OwnerId = "system:settlement",
                CurrencyCode = s.Currency,
                Balance = 0L,
                Status = WalletStatus.Active,
                IsSystem = true,
                CreatedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            }));
        });

        modelBuilder.Entity<LedgerTransaction>(t =>
        {
            t.ToTable("ledger_transactions", tb => tb.HasCheckConstraint("ck_ledger_transactions_amount_positive", "amount > 0"));
            t.HasKey(x => x.Id);
            t.Property(x => x.Type).HasConversion<string>().HasMaxLength(16);
            t.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength().IsRequired();
            t.Property(x => x.Reference).HasMaxLength(140);
            t.Property(x => x.IdempotencyKey).HasMaxLength(100);
            t.Property(x => x.RequestHash).HasMaxLength(64);
            t.HasIndex(x => x.IdempotencyKey).IsUnique();
            // A transaction can only be reversed once, even under concurrent requests.
            t.HasIndex(x => x.ReversesTransactionId).IsUnique();
            t.HasMany(x => x.Entries).WithOne().HasForeignKey(e => e.TransactionId);
            t.Navigation(x => x.Entries).HasField("_entries").UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<LedgerEntry>(e =>
        {
            e.ToTable("ledger_entries", tb => tb.HasCheckConstraint("ck_ledger_entries_amount_nonzero", "amount <> 0"));
            e.HasKey(x => x.Sequence);
            e.Property(x => x.Sequence).UseIdentityAlwaysColumn();
            e.HasIndex(x => x.Id).IsUnique();
            e.HasIndex(x => new { x.WalletId, x.Sequence });
            e.HasOne<Wallet>().WithMany().HasForeignKey(x => x.WalletId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}