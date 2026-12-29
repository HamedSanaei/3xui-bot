namespace Adminbot.Persistence.PostgreSql.Rows;

/// <summary>Storefront order. Public reference and integer key are distinct; payment, fulfillment and owner credit are separate evidence.</summary>
/// <remarks>Storage only: users.db/TenantBotOrders to app.tenant_orders. Keep this row inside Persistence.</remarks>
internal sealed class TenantBotOrderRow
{
    /// <summary>Local identity in tenant_orders; preserve assigned values and the original sequence high-water mark.</summary>
    public int Id { get; set; }
    /// <summary>Account count from TenantBotOrders.AccountCount.</summary>
    public int AccountCount { get; set; }
    /// <summary>Base cost in whole Iranian toman; preserve the recorded sign.</summary>
    public long BaseCostToman { get; set; }
    /// <summary>Created account email preserved verbatim; keep out of diagnostics.</summary>
    public string? CreatedAccountEmail { get; set; }
    /// <summary>Created account json preserved verbatim; keep out of diagnostics.</summary>
    public string? CreatedAccountJson { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Created sub link preserved verbatim; keep out of diagnostics.</summary>
    public string? CreatedSubLink { get; set; }
    /// <summary>Customer chat id from TenantBotOrders.CustomerChatId.</summary>
    public long CustomerChatId { get; set; }
    /// <summary>Customer first name from TenantBotOrders.CustomerFirstName.</summary>
    public string? CustomerFirstName { get; set; }
    /// <summary>Customer last name from TenantBotOrders.CustomerLastName.</summary>
    public string? CustomerLastName { get; set; }
    /// <summary>Telegram customer identifier within the associated store.</summary>
    public long CustomerTelegramUserId { get; set; }
    /// <summary>Customer username from TenantBotOrders.CustomerUsername.</summary>
    public string? CustomerUsername { get; set; }
    /// <summary>Duration key from TenantBotOrders.DurationKey.</summary>
    public string? DurationKey { get; set; }
    /// <summary>Error message preserved verbatim; keep out of diagnostics.</summary>
    public string? ErrorMessage { get; set; }
    /// <summary>Fulfilled at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? FulfilledAtUtc { get; set; }
    /// <summary>Fulfillment source from TenantBotOrders.FulfillmentSource.</summary>
    public string? FulfillmentSource { get; set; }
    /// <summary>Hoosh pay invoice uid from TenantBotOrders.HooshPayInvoiceUid.</summary>
    public string? HooshPayInvoiceUid { get; set; }
    /// <summary>Hoosh pay payment info id from TenantBotOrders.HooshPayPaymentInfoId.</summary>
    public int? HooshPayPaymentInfoId { get; set; }
    /// <summary>Delivery completion evidence, independent of notification status.</summary>
    public bool IsFulfilled { get; set; }
    /// <summary>Is owner credited from TenantBotOrders.IsOwnerCredited.</summary>
    public bool IsOwnerCredited { get; set; }
    /// <summary>Manual receipt id from TenantBotOrders.ManualReceiptId.</summary>
    public int? ManualReceiptId { get; set; }
    /// <summary>Now payments payment info id from TenantBotOrders.NowPaymentsPaymentInfoId.</summary>
    public int? NowPaymentsPaymentInfoId { get; set; }
    /// <summary>Opaque public order reference. Never cast to a local payment ID.</summary>
    public required string OrderId { get; set; }
    /// <summary>Owner balance after in whole Iranian toman; preserve the recorded sign.</summary>
    public long? OwnerBalanceAfter { get; set; }
    /// <summary>Owner balance before in whole Iranian toman; preserve the recorded sign.</summary>
    public long? OwnerBalanceBefore { get; set; }
    /// <summary>Telegram identity of the store owner at the recorded operation.</summary>
    public long OwnerTelegramUserId { get; set; }
    /// <summary>Owner wallet delta in whole Iranian toman; preserve the recorded sign.</summary>
    public long OwnerWalletDelta { get; set; }
    /// <summary>Paid at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? PaidAtUtc { get; set; }
    /// <summary>Payment provider from TenantBotOrders.PaymentProvider.</summary>
    public string? PaymentProvider { get; set; }
    /// <summary>Payment status from TenantBotOrders.PaymentStatus.</summary>
    public string? PaymentStatus { get; set; }
    /// <summary>Payment url preserved verbatim; keep out of diagnostics.</summary>
    public string? PaymentUrl { get; set; }
    /// <summary>Profit in whole Iranian toman; preserve the recorded sign.</summary>
    public long ProfitToman { get; set; }
    /// <summary>Sale price in whole Iranian toman; preserve the recorded sign.</summary>
    public long SalePriceToman { get; set; }
    /// <summary>Service key from TenantBotOrders.ServiceKey.</summary>
    public string? ServiceKey { get; set; }
    /// <summary>Internal store key. Check the customer and the owner in this scope before use.</summary>
    public string? TenantBotId { get; set; }
    /// <summary>Tenant bot username from TenantBotOrders.TenantBotUsername.</summary>
    public string? TenantBotUsername { get; set; }
    /// <summary>Traffic gb from TenantBotOrders.TrafficGb.</summary>
    public int? TrafficGb { get; set; }
    /// <summary>Unlimited plan key from TenantBotOrders.UnlimitedPlanKey.</summary>
    public string? UnlimitedPlanKey { get; set; }
    /// <summary>Updated at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? UpdatedAtUtc { get; set; }
    /// <summary>User comment preserved verbatim; keep out of diagnostics.</summary>
    public string? UserComment { get; set; }
    /// <summary>Business kind of this order, for example a new purchase or a renewal. Fulfillment uses this value to decide whether to create a new XUI client or update an existing one.</summary>
    public string? OrderKind { get; set; }
    /// <summary>Target account email preserved verbatim; keep out of diagnostics.</summary>
    public string? TargetAccountEmail { get; set; }
    /// <summary>Tetraminator payment info id from TenantBotOrders.TetraminatorPaymentInfoId.</summary>
    public int? TetraminatorPaymentInfoId { get; set; }
    /// <summary>Unique pay payment info id from TenantBotOrders.UniquePayPaymentInfoId.</summary>
    public int? UniquePayPaymentInfoId { get; set; }
    /// <summary>Original private panel identity; compare again before renewal.</summary>
    public string? TargetAccountUuid { get; set; }
    /// <summary>Renewal service resolution mode from TenantBotOrders.RenewalServiceResolutionMode.</summary>
    public string? RenewalServiceResolutionMode { get; set; }
    /// <summary>Atlas pay payment info id from TenantBotOrders.AtlasPayPaymentInfoId.</summary>
    public int? AtlasPayPaymentInfoId { get; set; }
    /// <summary>Provisional account email preserved verbatim; keep out of diagnostics.</summary>
    public string? ProvisionalAccountEmail { get; set; }
    /// <summary>Provisional account uuid preserved verbatim; keep out of diagnostics.</summary>
    public string? ProvisionalAccountUuid { get; set; }
    /// <summary>Provisional created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ProvisionalCreatedAtUtc { get; set; }
    /// <summary>Provisional delivered at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ProvisionalDeliveredAtUtc { get; set; }
    /// <summary>Provisional delivery state from TenantBotOrders.ProvisionalDeliveryState.</summary>
    public required string ProvisionalDeliveryState { get; set; }
    /// <summary>Provisional error code from TenantBotOrders.ProvisionalErrorCode.</summary>
    public string? ProvisionalErrorCode { get; set; }
    /// <summary>Provisional finalized at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ProvisionalFinalizedAtUtc { get; set; }
    /// <summary>Provisional revoked at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ProvisionalRevokedAtUtc { get; set; }
    /// <summary>Gets or sets the optional XUI subscription identity recorded as supporting evidence during finalization.</summary>
    public string? ProvisionalSubId { get; set; }
    /// <summary>Unique storefront/customer/confirmation identity for wallet admission; null on historical and gateway orders.</summary>
    public string? CustomerWalletAdmissionKey { get; set; }
    /// <summary>Customer wallet state from TenantBotOrders.CustomerWalletState.</summary>
    public string? CustomerWalletState { get; set; }
    /// <summary>Owner site wallet snapshot recorded from TenantBotOrders.OwnerSiteWalletSnapshotRecorded.</summary>
    public bool OwnerSiteWalletSnapshotRecorded { get; set; }
    /// <summary>Owner site balance before in whole Iranian toman; preserve the recorded sign.</summary>
    public long? OwnerSiteBalanceBefore { get; set; }
    /// <summary>Owner site balance after in whole Iranian toman; preserve the recorded sign.</summary>
    public long? OwnerSiteBalanceAfter { get; set; }
    /// <summary>Undiscounted storefront price, null for historical orders without a discount snapshot.</summary>
    public long? OriginalSalePriceToman { get; set; }
    /// <summary>Actual profit-floored whole-toman reduction; null on historical orders.</summary>
    public long? DiscountAmountToman { get; set; }
    /// <summary>Original selected code identity, retained even after owner deletion.</summary>
    public int? TenantDiscountCodeId { get; set; }
    /// <summary>Canonical code snapshot shown on receipts; null for historical or undiscounted orders.</summary>
    public string? AppliedDiscountCode { get; set; }
    /// <summary>First-method invoice attempt state for quoted purchase and discounted renewal; null on historical orders.</summary>
    public string? DiscountInvoiceAttemptState { get; set; }
    /// <summary>Discount invoice attempted at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? DiscountInvoiceAttemptedAtUtc { get; set; }
}

/// <summary>One accounting projection per tenant order. Preserve original owner and signed balance snapshots.</summary>
/// <remarks>Storage only: users.db/TenantBotLedgerEntries to app.tenant_ledger_entries. Keep this row inside Persistence.</remarks>
internal sealed class TenantBotLedgerEntryRow
{
    /// <summary>Local identity in tenant_ledger_entries; preserve assigned values and the original sequence high-water mark.</summary>
    public int Id { get; set; }
    /// <summary>Internal store key. Check the customer and the owner in this scope before use.</summary>
    public string? TenantBotId { get; set; }
    /// <summary>Tenant bot username from TenantBotLedgerEntries.TenantBotUsername.</summary>
    public string? TenantBotUsername { get; set; }
    /// <summary>Local integer key of the tenant order, not the public reference.</summary>
    public int TenantBotOrderId { get; set; }
    /// <summary>Opaque public order reference. Never cast to a local payment ID.</summary>
    public string? OrderId { get; set; }
    /// <summary>Telegram identity of the store owner at the recorded operation.</summary>
    public long OwnerTelegramUserId { get; set; }
    /// <summary>Telegram customer identifier within the associated store.</summary>
    public long CustomerTelegramUserId { get; set; }
    /// <summary>Sale price in whole Iranian toman; preserve the recorded sign.</summary>
    public long SalePriceToman { get; set; }
    /// <summary>Base cost in whole Iranian toman; preserve the recorded sign.</summary>
    public long BaseCostToman { get; set; }
    /// <summary>Profit in whole Iranian toman; preserve the recorded sign.</summary>
    public long ProfitToman { get; set; }
    /// <summary>Owner balance before in whole Iranian toman; preserve the recorded sign.</summary>
    public long? OwnerBalanceBefore { get; set; }
    /// <summary>Owner balance after in whole Iranian toman; preserve the recorded sign.</summary>
    public long? OwnerBalanceAfter { get; set; }
    /// <summary>Description from TenantBotLedgerEntries.Description.</summary>
    public string? Description { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>Funding choice frozen against the internal order ID before any owner wallet effect.</summary>
/// <remarks>Storage only: users.db/TenantWalletRoute to app.tenant_wallet_routes. Keep this row inside Persistence.</remarks>
internal sealed class TenantWalletRouteRow
{
    /// <summary>Internal TenantBotOrder primary key, globally unique across storefronts.</summary>
    public int Id { get; set; }
    /// <summary>Shared wallet owner's Telegram user id, immutable.</summary>
    public long OwnerTelegramUserId { get; set; }
    /// <summary>Immutable base cost in positive Iranian toman.</summary>
    public long AmountToman { get; set; }
    /// <summary>bot, site or negative; review marks historical uncertain funding. Site changes to negative only before a remote attempt.</summary>
    public string? Source { get; set; }
}

/// <summary>Store discount definition. Retain deleted codes for historical evidence.</summary>
/// <remarks>Storage only: users.db/TenantDiscountCodes to app.tenant_discount_codes. Keep this row inside Persistence.</remarks>
internal sealed class TenantDiscountCodeRow
{
    /// <summary>Database identity, never exposed as an authorization token.</summary>
    public int Id { get; set; }
    /// <summary>Storefront bot owning the code and its capacity.</summary>
    public required string TenantBotId { get; set; }
    /// <summary>Canonical uppercase ASCII customer input, unique among live codes in this storefront.</summary>
    public required string Code { get; set; }
    /// <summary>Either fixed or percent.</summary>
    public required string Kind { get; set; }
    /// <summary>Purchase, renew or both.</summary>
    public required string Scope { get; set; }
    /// <summary>Positive whole-toman reduction for fixed codes; null for percentage codes.</summary>
    public long? FixedAmountToman { get; set; }
    /// <summary>Integer percentage from 1 to 100 for percentage codes; null for fixed codes.</summary>
    public int? Percent { get; set; }
    /// <summary>Optional positive whole-toman ceiling on fixed or percentage reductions.</summary>
    public long? MaxDiscountToman { get; set; }
    /// <summary>Minimum undiscounted checkout amount in whole toman.</summary>
    public long MinimumOrderToman { get; set; }
    /// <summary>Maximum simultaneous reserved plus consumed uses across the storefront.</summary>
    public int MaxUses { get; set; }
    /// <summary>Whether new checkouts may select this live code.</summary>
    public bool IsActive { get; set; }
    /// <summary>Soft-delete marker; old claims remain linked even after deletion.</summary>
    public bool IsDeleted { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Updated at as a UTC instant with exact .NET ticks.</summary>
    public DateTime UpdatedAtUtc { get; set; }
}

/// <summary>Quote bound to a store, customer and message. Code revision must still match at admission.</summary>
/// <remarks>Storage only: users.db/TenantDiscountQuotes to app.tenant_discount_quotes. Keep this row inside Persistence.</remarks>
internal sealed class TenantDiscountQuoteRow
{
    /// <summary>Database identity used by compact callbacks, not by itself proof of ownership.</summary>
    public int Id { get; set; }
    /// <summary>Storefront bot scope.</summary>
    public required string TenantBotId { get; set; }
    /// <summary>Telegram sender bound to the displayed quote.</summary>
    public long CustomerTelegramUserId { get; set; }
    /// <summary>Telegram chat containing the displayed quote.</summary>
    public long ChatId { get; set; }
    /// <summary>Real Telegram message id, null until successfully displayed.</summary>
    public int? MessageId { get; set; }
    /// <summary>Server-side checkout selection, never replaced by callback-supplied prices.</summary>
    public required string SelectionKey { get; set; }
    /// <summary>Selected code identity, or null for an undiscounted quote.</summary>
    public int? CodeId { get; set; }
    /// <summary>Code updated at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? CodeUpdatedAtUtc { get; set; }
    /// <summary>Undiscounted storefront price in whole toman.</summary>
    public long GrossToman { get; set; }
    /// <summary>Colleague cost used only to enforce the profit floor.</summary>
    public long BaseCostToman { get; set; }
    /// <summary>Actual capped reduction displayed to the customer.</summary>
    public long DiscountAmountToman { get; set; }
    /// <summary>Displayed and admitted payable amount in whole toman.</summary>
    public long NetToman { get; set; }
    /// <summary>Admitted order identity, null before admission.</summary>
    public int? OrderId { get; set; }
    /// <summary>First admitted payment method, frozen for replay safety.</summary>
    public string? SelectedProvider { get; set; }
    /// <summary>Open, admitted or expired.</summary>
    public required string State { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Updated at as a UTC instant with exact .NET ticks.</summary>
    public DateTime UpdatedAtUtc { get; set; }
    /// <summary>Expires at as a UTC instant with exact .NET ticks.</summary>
    public DateTime ExpiresAtUtc { get; set; }
    /// <summary>Admitted at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? AdmittedAtUtc { get; set; }
}

/// <summary>One discount reservation per order. Preserve separate consumption and release milestones.</summary>
/// <remarks>Storage only: users.db/TenantDiscountRedemptions to app.tenant_discount_redemptions. Keep this row inside Persistence.</remarks>
internal sealed class TenantDiscountRedemptionRow
{
    /// <summary>Database identity of the audit record.</summary>
    public int Id { get; set; }
    /// <summary>Original tenant code identity, retained through soft deletion.</summary>
    public int CodeId { get; set; }
    /// <summary>Unique order that owns this claim.</summary>
    public int TenantBotOrderId { get; set; }
    /// <summary>Reserved, consumed or released.</summary>
    public required string State { get; set; }
    /// <summary>Reserved at as a UTC instant with exact .NET ticks.</summary>
    public DateTime ReservedAtUtc { get; set; }
    /// <summary>Consumed at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ConsumedAtUtc { get; set; }
    /// <summary>Released at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ReleasedAtUtc { get; set; }
}
