namespace Adminbot.Persistence.PostgreSql.Rows;

/// <summary>Wallet ledger projection. Idempotency keys identify effects; never add these amounts to receipt totals.</summary>
/// <remarks>Storage only: users.db/WalletLedgerEntries to app.wallet_ledger_entries. Keep this row inside Persistence.</remarks>
internal sealed class WalletLedgerEntryRow
{
    /// <summary>Local identity in wallet_ledger_entries; preserve assigned values and the original sequence high-water mark.</summary>
    public int Id { get; set; }
    /// <summary>Amount in whole Iranian toman; preserve the recorded sign.</summary>
    public long AmountToman { get; set; }
    /// <summary>Balance after in whole Iranian toman; preserve the recorded sign.</summary>
    public long BalanceAfter { get; set; }
    /// <summary>Balance before in whole Iranian toman; preserve the recorded sign.</summary>
    public long BalanceBefore { get; set; }
    /// <summary>Internal routing key of the originating bot, not the Telegram bot number.</summary>
    public string? BotId { get; set; }
    /// <summary>Bot type from WalletLedgerEntries.BotType.</summary>
    public string? BotType { get; set; }
    /// <summary>Bot username from WalletLedgerEntries.BotUsername.</summary>
    public string? BotUsername { get; set; }
    /// <summary>Counterparty telegram user id from WalletLedgerEntries.CounterpartyTelegramUserId.</summary>
    public long? CounterpartyTelegramUserId { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Description from WalletLedgerEntries.Description.</summary>
    public string? Description { get; set; }
    /// <summary>Direction from WalletLedgerEntries.Direction.</summary>
    public string? Direction { get; set; }
    /// <summary>Order id from WalletLedgerEntries.OrderId.</summary>
    public string? OrderId { get; set; }
    /// <summary>Telegram identity of the store owner at the recorded operation.</summary>
    public long? OwnerTelegramUserId { get; set; }
    /// <summary>Provider from WalletLedgerEntries.Provider.</summary>
    public string? Provider { get; set; }
    /// <summary>Reason from WalletLedgerEntries.Reason.</summary>
    public string? Reason { get; set; }
    /// <summary>Reference id from WalletLedgerEntries.ReferenceId.</summary>
    public string? ReferenceId { get; set; }
    /// <summary>Reference type from WalletLedgerEntries.ReferenceType.</summary>
    public string? ReferenceType { get; set; }
    /// <summary>Numeric Telegram user identity; bot and store permissions require separate checks.</summary>
    public long TelegramUserId { get; set; }
    /// <summary>Optional globally unique financial mutation key used to make ledger persistence retry-safe.</summary>
    public string? IdempotencyKey { get; set; }
}

/// <summary>Site wallet debit evidence keyed by the original request. An uncertain result cannot authorize local fallback.</summary>
/// <remarks>Storage only: users.db/SiteWalletDebitOperation to app.site_wallet_debit_operations. Keep this row inside Persistence.</remarks>
internal sealed class SiteWalletDebitOperationRow
{
    /// <summary>Business event key containing owner, reference type and reference id; primary key, never a Telegram update id.</summary>
    public required string Id { get; set; }
    /// <summary>Shared website account owner's Telegram user id; never tenant/customer identity.</summary>
    public long OwnerTelegramUserId { get; set; }
    /// <summary>Positive debit in Iranian toman.</summary>
    public long AmountToman { get; set; }
    /// <summary>Sending or applied. Sending prohibits another debit and requires operator reconciliation.</summary>
    public string? Status { get; set; }
    /// <summary>Website receipt balance before debit in toman; valid only when applied.</summary>
    public long BeforeBalance { get; set; }
    /// <summary>Website receipt balance after debit in toman; valid only when applied.</summary>
    public long AfterBalance { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>Owner debt transfer. Pending uniqueness does not remove completed transfer history.</summary>
/// <remarks>Storage only: users.db/TenantDebtTransfer to app.tenant_debt_transfers. Keep this row inside Persistence.</remarks>
internal sealed class TenantDebtTransferRow
{
    /// <summary>Independent business id shared by both wallet receipts.</summary>
    public required string Id { get; set; }
    /// <summary>Global owner's Telegram id, shared by all their stores.</summary>
    public long OwnerTelegramUserId { get; set; }
    /// <summary>Positive immutable transfer amount in toman.</summary>
    public long AmountToman { get; set; }
    /// <summary>Pending, completed or cancelled before remote attempt. Pending uncertainty prevents another transfer.</summary>
    public string? Status { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
}
