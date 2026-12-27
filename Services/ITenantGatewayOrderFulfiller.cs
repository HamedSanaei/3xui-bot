using Adminbot.Domain;

/// <summary>Application-facing host seam that fulfills verified paid direct tenant orders from HTTP callbacks.</summary>
/// <remarks>
/// Decouples <see cref="PaymentController"/> from <see cref="TenantBotService"/> so gateway HTTP endpoints do not
/// directly depend on Telegram menu handlers. Implementations retain exact-order idempotency, profit accounting,
/// and provisioning claims.
/// </remarks>
public interface ITenantGatewayOrderFulfiller
{
    /// <summary>Fulfills a verified paid Tetraminator direct tenant order exactly once.</summary>
    /// <param name="payment">Persisted Tetraminator payment row verified via authoritative provider inquiry.</param>
    /// <param name="source">Audit source label such as <c>tetraminator-callback</c>.</param>
    /// <param name="cancellationToken">Cancellation token for database, provisioning, and notification work.</param>
    /// <param name="retryAuthorization">Optional typed durable retry authorization; null for automatic callbacks.</param>
    /// <returns>Settlement outcome describing applied, already-added, or non-settled status.</returns>
    Task<NowPaymentsSettlementResult> ApplyPaidTenantOrderAsync(
        TetraminatorPaymentInfo payment,
        string source,
        CancellationToken cancellationToken = default,
        TenantProvisioningRetryAuthorization retryAuthorization = null);

    /// <summary>Fulfills a verified paid HooshPay direct tenant order exactly once.</summary>
    /// <param name="payment">Persisted HooshPay payment row verified via signed IPN or official inquiry.</param>
    /// <param name="source">Audit source label such as <c>ipn</c>.</param>
    /// <param name="cancellationToken">Cancellation token for database, provisioning, and notification work.</param>
    /// <param name="retryAuthorization">Optional typed durable retry authorization; null for automatic callbacks.</param>
    /// <returns>Settlement outcome describing applied, already-added, or non-settled status.</returns>
    Task<NowPaymentsSettlementResult> ApplyPaidTenantOrderAsync(
        HooshPayPaymentInfo payment,
        string source,
        CancellationToken cancellationToken = default,
        TenantProvisioningRetryAuthorization retryAuthorization = null);

    /// <summary>Fulfills a verified paid NOWPayments direct tenant order exactly once.</summary>
    /// <param name="payment">Persisted NOWPayments payment row verified via signed IPN or official status lookup.</param>
    /// <param name="source">Audit source label such as <c>ipn</c>.</param>
    /// <param name="cancellationToken">Cancellation token for database, provisioning, and notification work.</param>
    /// <param name="retryAuthorization">Optional typed durable retry authorization; null for automatic callbacks.</param>
    /// <returns>Settlement outcome describing applied, already-added, or non-settled status.</returns>
    Task<NowPaymentsSettlementResult> ApplyPaidTenantOrderAsync(
        SwapinoPaymentInfo payment,
        string source,
        CancellationToken cancellationToken = default,
        TenantProvisioningRetryAuthorization retryAuthorization = null);
}
