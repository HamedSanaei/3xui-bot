using Adminbot.Domain;
using Microsoft.EntityFrameworkCore;

namespace Adminbot.Persistence.Renewals;

/// <summary>Preserves the historical users.db renewal table, operation identities and unresolved-account locks.</summary>
/// <remarks>The globally exclusive account key crosses storefronts. Each row retains the originating payer and bot;
/// a tenant order has its own unique optional logical reference. Quarantined duplicates can have a null physical
/// lock but still block new admissions. These durable financial records are never retention-cleanup candidates.</remarks>
public static class RenewalOperationMapping
{
    /// <summary>Applies the existing mappings without changing the schema or backfilling historical evidence.</summary>
    /// <param name="modelBuilder">Required users context model builder shared by migration design time and runtime.</param>
    /// <remarks>No new database is opened. The inbox sequence links work to the original update, not to a later replay.</remarks>
    /// <example><code>RenewalOperationMapping.Configure(modelBuilder);</code></example>
    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<XuiV3RenewalOperation>().HasIndex(x => x.InboxSequence);
        modelBuilder.Entity<XuiV3RenewalOperation>(entity =>
        {
            entity.ToTable("XuiV3RenewalOperations");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedOnAdd();
            entity.Property(x => x.OperationKey).IsRequired().HasMaxLength(180);
            entity.Property(x => x.OperationId).IsRequired().HasMaxLength(64);
            entity.Property(x => x.BotId).HasMaxLength(64);
            entity.Property(x => x.TenantBotId).HasMaxLength(64);
            entity.Property(x => x.TenantBotOrderId).HasMaxLength(140);
            entity.Property(x => x.TargetEmail).HasMaxLength(160);
            entity.Property(x => x.TargetUuid).HasMaxLength(64);
            entity.Property(x => x.NormalizedTargetEmail).HasMaxLength(160);
            entity.Property(x => x.NormalizedTargetUuid).HasMaxLength(64);
            entity.Property(x => x.AccountLockKey).HasMaxLength(240);
            entity.Property(x => x.ExpectedInboundIdsJson).HasMaxLength(2000);
            entity.Property(x => x.PreMutationSnapshotJson).HasMaxLength(8000);
            entity.Property(x => x.ServiceKey).HasMaxLength(64);
            entity.Property(x => x.PaymentMethod).HasMaxLength(64);
            entity.Property(x => x.Status).IsRequired().HasMaxLength(32);
            entity.Property(x => x.SettlementStatus).IsRequired().HasMaxLength(32);
            entity.Property(x => x.ClaimToken).HasMaxLength(40);
            entity.Property(x => x.RecoveryClaimToken).HasMaxLength(40);
            entity.Property(x => x.LastError).HasMaxLength(2000);
            entity.Property(x => x.LastComparisonOutcome).HasMaxLength(40);
            entity.Property(x => x.LastMismatchSummary).HasMaxLength(1000);
            // Closed-vocabulary administrator resolution, never free text or account identity.
            entity.Property(x => x.ManualReviewResolution).HasMaxLength(64);
            // Serves both the administrator pending list and the one-shot notification sweep without a table scan.
            entity.HasIndex(x => new { x.Status, x.ManualReviewNotifiedAtUtc });
            // The unique key is the database-level duplicate guard for repeated confirmations.
            entity.HasIndex(x => x.OperationKey).IsUnique();
            entity.HasIndex(x => x.TenantBotOrderId)
                .IsUnique()
                .HasFilter("\"TenantBotOrderId\" IS NOT NULL");
            entity.HasIndex(x => x.BotId);
            entity.HasIndex(x => x.TelegramUserId);
            entity.HasIndex(x => new { x.Status, x.LeaseUntilUtc });
            entity.HasIndex(x => new { x.SettlementStatus, x.SettlementStartedAtUtc });
            // A nullable partial unique key is held for the entire mutation-plus-settlement lifecycle. Clearing it is
            // the only operation that permits another renewal for the same exact panel account.
            entity.HasIndex(x => x.AccountLockKey)
                .IsUnique()
                .HasFilter("\"AccountLockKey\" IS NOT NULL");
            entity.HasIndex(x => new { x.NormalizedTargetUuid, x.Status, x.SettlementStatus });
            entity.HasIndex(x => new { x.NormalizedTargetEmail, x.Status, x.SettlementStatus });
            entity.HasIndex(x => new { x.Status, x.NextReconcileAtUtc, x.RecoveryLeaseUntilUtc });
        });
    }
}
