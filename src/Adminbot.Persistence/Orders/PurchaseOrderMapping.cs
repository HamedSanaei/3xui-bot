using Adminbot.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace Adminbot.Persistence.Orders;

/// <summary>Maps owned order snapshots and item receipts inside the existing users database.</summary>
public static class PurchaseOrderMapping
{
    /// <summary>Adds the immutable order identity and its indexed one-based item positions to the host model.</summary>
    /// <param name="modelBuilder">Required model builder for users.db, never the credentials or operational database.</param>
    /// <remarks>No duplicate client data. The order ID links local and site receipts logically; those stores cannot share an FK.
    /// Existing XUI journal keys remain unchanged. Restrict parent deletion to protect evidence for support and accounting.</remarks>
    /// <example><code>PurchaseOrderMapping.Configure(modelBuilder);</code></example>
    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<OwnedPurchaseOrder>(order =>
        {
            order.ToTable("OwnedPurchaseOrders");
            order.HasKey(x => x.Id);
            order.Ignore(x => x.DebitKey);
            order.HasIndex(x => new { x.BotId, x.BuyerId, x.AcceptedAtUtc });
            order.HasMany(x => x.Items).WithOne().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<OwnedPurchaseItem>(item =>
        {
            item.ToTable("OwnedPurchaseItems");
            item.HasKey(x => new { x.OrderId, x.Position });
            item.Ignore(x => x.OperationKey);
        });
    }
}
