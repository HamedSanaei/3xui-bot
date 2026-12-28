using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Adminbot.Persistence.PostgreSql;

/// <summary>Short-lived PostgreSQL unit of work for the single application schema.</summary>
/// <remarks>
/// Not registered by the SQLite host. A context is neither a cross-bot authorization boundary nor a
/// reason to merge wallet, ledger, settlement or delivery transactions. Use one per operation and never
/// overlap commands. Credentials belong to the caller; the model reads no files or environment variables.
/// </remarks>
public sealed class AdminbotDbContext : DbContext
{
    /// <summary>Application-owned namespace for all tables and the independent PostgreSQL migration history.</summary>
    public const string Schema = "app";

    /// <summary>Creates an unconnected unit of work without running migrations or enabling write retries.</summary>
    /// <param name="options">Required Npgsql options supplied by the adapter. Never log the connection string.</param>
    /// <remarks>Dispose after a single unit of work. A session does not imply tenant membership.</remarks>
    /// <example><code>await using var db = new AdminbotDbContext(options);</code></example>
    public AdminbotDbContext(DbContextOptions<AdminbotDbContext> options) : base(options) { }

    /// <summary>Uses a single explicit migration history, including when a caller supplies its own open connection.</summary>
    /// <param name="optionsBuilder">EF's per-context options; keep the caller's connection, never fall back to SQLite.</param>
    /// <remarks>Model generation must not read connection details or attach to a running host.</remarks>
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.UseNpgsql(pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", Schema));

    /// <summary>Keeps opaque keys, provider JSON and state text case-sensitive in all modules.</summary>
    /// <param name="configurationBuilder">EF's PostgreSQL-only convention builder, before any table mappings run.</param>
    /// <remarks>Converted non-string properties with text storage specify their collation explicitly.</remarks>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.Properties<string>().HaveColumnType("text").UseCollation("C");

    /// <summary>Installs only the modular PostgreSQL mappings, excluding all existing SQLite mappings.</summary>
    /// <param name="modelBuilder">The required empty provider model supplied by EF Core.</param>
    /// <remarks>No data seeding, financial repair, notification or account mutation occurs during model creation.</remarks>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AdminbotDbContext).Assembly,
            type => type.Namespace == typeof(AdminbotDbContext).Namespace + ".Mappings");
    }
}

/// <summary>Creates the PostgreSQL model offline, without a connection string or application startup.</summary>
/// <remarks>Use this factory for migration scaffolding and drift checks only. No default database exists.</remarks>
public sealed class PostgreSqlDesignFactory : IDesignTimeDbContextFactory<AdminbotDbContext>
{
    /// <summary>Builds a design context without reading production configuration.</summary>
    /// <param name="args">EF tooling arguments, deliberately ignored even if a connection string is passed.</param>
    /// <returns>A new unconnected context, owned and disposed by EF tooling.</returns>
    /// <example><code>using var design = new PostgreSqlDesignFactory().CreateDbContext([]);</code></example>
    public AdminbotDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<AdminbotDbContext>().Options);
}
