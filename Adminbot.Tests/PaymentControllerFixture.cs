using Adminbot.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;

/// <summary>Wires the production gateway adapters into isolated controller tests without building the polling host.</summary>
internal static class PaymentControllerFixture
{
    /// <summary>
    /// Creates the payment controller with all settlement services required by the IPN endpoints.
    /// </summary>
    /// <param name="userDbContextFactory">
    /// Factory used by every callback and lookup. Read helpers return detached snapshots; action writes reload their targets in the saving context.
    /// </param>
    /// <param name="config">Application configuration containing gateway secrets.</param>
    /// <param name="settlementService">NOWPayments wallet settlement service.</param>
    /// <param name="hooshPaySettlementService">HooshPay wallet settlement service.</param>
    /// <param name="tetraminator">Tetraminator API client used to verify unsigned callbacks.</param>
    /// <param name="tetraminatorSettlementService">Tetraminator owned-wallet settlement service.</param>
    /// <param name="uniquePayReconciliation">
    /// Shared polling coordinator that always performs authoritative UniquePay inquiry before settlement.
    /// </param>
    /// <param name="atlasPayReconciliation">
    /// Shared AtlasPay polling coordinator. Signed webhooks only enqueue a fast reconciliation hint here; the callback
    /// body never directly credits a wallet or fulfills a tenant order.
    /// </param>
    /// <param name="tenantOrderFulfiller">Narrow tenant fulfillment seam decoupled from Telegram menu handlers.</param>
    /// <param name="logger">Controller logger.</param>
    /// <returns>Controller using the supplied isolated stores. Attach the synthetic request before invoking any IPN action.</returns>
    /// <remarks>Tests may omit collaborators for handlers they do not invoke. Production validates the complete graph.</remarks>
    /// <example><code>var controller = PaymentControllerFixture.Create(users, config, now, hoosh, tetra, settlement, unique, atlas, fulfiller, logger);</code></example>
    public static PaymentController Create(
        UserDbContextFactory userDbContextFactory,
        IConfiguration config,
        NowPaymentsSettlementService settlementService,
        HooshPaySettlementService hooshPaySettlementService,
        Tetraminator tetraminator,
        TetraminatorSettlementService tetraminatorSettlementService,
        UniquePayReconciliationHostedService uniquePayReconciliation,
        AtlasPayReconciliationHostedService atlasPayReconciliation,
        ITenantGatewayOrderFulfiller tenantOrderFulfiller,
        ILogger<PaymentController> logger)
        => new(
            new TetraminatorCallback(userDbContextFactory, tetraminator, tetraminatorSettlementService, tenantOrderFulfiller, logger),
            new UniquePayCallback(userDbContextFactory, uniquePayReconciliation, logger),
            new AtlasPayCallback(userDbContextFactory, config, atlasPayReconciliation, logger),
            new NowPaymentsCallback(userDbContextFactory, config, settlementService, tenantOrderFulfiller, logger),
            new HooshPayCallback(userDbContextFactory, config, hooshPaySettlementService, tenantOrderFulfiller, logger));
}
