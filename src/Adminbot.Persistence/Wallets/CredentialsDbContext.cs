using Adminbot.Domain;
using Microsoft.EntityFrameworkCore;

/// <summary>Operation-local EF context for global Telegram profiles and wallet receipts.</summary>
/// <remarks>Never share a context between callers. The journal commits a receipt with the balance in one local transaction.</remarks>
public class CredentialsDbContext : DbContext
{
    /// <summary>Global profiles keyed by Telegram user id, including the shared wallet balance.</summary>
    public DbSet<CredUser> Users { get; set; }
    /// <summary>Append-only wallet receipts; only reconciliation timestamps may change after insertion.</summary>
    public DbSet<WalletOperation> WalletOperations { get; set; }

    /// <summary>Creates an exclusively owned credentials unit of work.</summary>
    /// <param name="options">Required factory options for the global credentials database.</param>
    public CredentialsDbContext(DbContextOptions<CredentialsDbContext> options) : base(options) { }

    /// <summary>Installs file writer arbitration only for SQLite global-wallet contexts.</summary>
    /// <param name="optionsBuilder">Factory-selected options; connection and financial isolation stay unchanged.</param>
    /// <remarks>PostgreSQL serializes an operation key and the affected wallet row in its journal instead.</remarks>
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        => SqliteWriterArbitration.Configure(optionsBuilder);

    /// <summary>Maps global profiles and immutable wallet receipts; receipts have no cross-database foreign key.</summary>
    /// <param name="modelBuilder">EF model builder for credentials.db.</param>
    /// <remarks>Schema configuration adds immutable receipt keys without a cross-database foreign key or financial backfill.
    /// On PostgreSQL the existing CLR types use the profile subset of the one app schema.</remarks>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<WalletOperation>(entity =>
        {
            entity.HasKey(x => x.OperationKey);
            entity.Property(x => x.OperationKey).HasMaxLength(240);
            entity.HasIndex(x => new { x.ReconciledAtUtc, x.CreatedAtUtc });
            entity.HasIndex(x => x.TelegramUserId);
            entity.HasIndex(x => x.InboxSequence);
        });
        modelBuilder.Entity<CredUser>()
            .HasKey(c => c.TelegramUserId);

        modelBuilder.Entity<CredUser>()
            .Property(c => c.TelegramUserId)
            .ValueGeneratedNever(); // This tells EF Core not to expect a database-generated value
        if (Database.IsNpgsql())
            Adminbot.Persistence.PostgreSql.PostgreSqlRuntimeModel.Bind(modelBuilder, wallet: true);

    }

}
