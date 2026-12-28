using Adminbot.Persistence.PostgreSql;
using Microsoft.EntityFrameworkCore;
using Xunit;

/// <summary>Checks the existing host readers against the canonical app schema without SQLite.</summary>
/// <remarks>These model contracts are offline. No application connection string is required.</remarks>
public sealed partial class PostgreSqlHostTests
{
    /// <summary>Every workflow and wallet member must bind to the approved PostgreSQL names and types.</summary>
    /// <remarks>The two Users sets must point to different tables. Missing runtime properties fail during binding.</remarks>
    [Fact]
    public void Both_runtime_views_match_the_migrated_schema()
    {
        using var canonical = new PostgreSqlDesignFactory().CreateDbContext([]);
        using var users = new UserDbContext(new DbContextOptionsBuilder<UserDbContext>().UseNpgsql().Options);
        using var wallet = new CredentialsDbContext(new DbContextOptionsBuilder<CredentialsDbContext>().UseNpgsql().Options);
        var bindings = users.Model.GetEntityTypes().Concat(wallet.Model.GetEntityTypes()).ToArray();
        Assert.Equal(53, bindings.Length);
        Assert.Equal(53, bindings.Select(t => t.GetTableName()).Distinct().Count());
        foreach (var entity in bindings)
        {
            var table = canonical.Model.GetEntityTypes().Single(x => x.GetTableName() == entity.GetTableName());
            Assert.Equal("app", entity.GetSchema());
            Assert.Equal(table.FindPrimaryKey()!.Properties.Select(x => x.GetColumnName()),
                entity.FindPrimaryKey()!.Properties.Select(x => x.GetColumnName()));
            foreach (var p in entity.GetProperties())
            {
                var column = table.GetProperties().Single(x => x.GetColumnName() == p.GetColumnName());
                Assert.Equal(column.GetColumnName(), p.GetColumnName());
                Assert.Equal(column.GetColumnType(), p.GetColumnType());
                Assert.Equal(column.ValueGenerated, p.ValueGenerated);
            }
        }
    }
}
