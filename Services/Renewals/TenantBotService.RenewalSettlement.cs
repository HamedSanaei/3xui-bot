using System.Globalization;
using Adminbot.Application.Renewals;
using Adminbot.Domain;
using Adminbot.Domain.Renewals;
using Adminbot.Services;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;

/// <summary>Receipt-only tenant recovery on the storefront's scoped unit of work and existing order gate.</summary>
public partial class TenantBotService : ITenantRenewalSettlement
{
    /// <summary>Completes a proven tenant renewal without re-entering account, pricing, provider or panel logic.</summary>
    /// <param name="operation">Applied renewal pinned to the originating bot, payer and public order ID.</param>
    /// <param name="cancellationToken">Cancellation for the gate, receipt reads and idempotent financial projection.</param>
    /// <returns>True only after the tenant order and its settlement marker are durable. False keeps the lock.</returns>
    /// <remarks>A paid order can outlive its catalog plan. Reload under the same gate as callbacks and check
    /// authoritative financial evidence. Completion reuses the immutable owner credit or debit and order outbox.
    /// No panel traffic reset, activation or new invoice is permitted. Delivery failure never repeats settlement.</remarks>
    /// <example><code>await tenantService.SettleRecoveredTenantRenewalAsync(operation, stoppingToken);</code></example>
    public async Task<bool> SettleRecoveredTenantRenewalAsync(XuiV3RenewalOperation operation,
        CancellationToken cancellationToken)
    {
        if (operation == null || string.IsNullOrWhiteSpace(operation.TenantBotOrderId) ||
            !RenewalIdentity.CanSettle(operation))
            return false;

        var id = await _workflow.ReadAsync(db => db.TenantBotOrders.AsNoTracking()
            .Where(x => x.OrderId == operation.TenantBotOrderId && x.TenantBotId == operation.TenantBotId)
            .Select(x => x.Id).SingleOrDefaultAsync(cancellationToken));
        if (id <= 0)
            return false;

        using var gate = await TenantFulfillmentGate.EnterAsync(id.ToString(CultureInfo.InvariantCulture), cancellationToken);
        var order = await _workflow.ReadAsync(db => db.TenantBotOrders.SingleOrDefaultAsync(x => x.Id == id, cancellationToken));
        if (order == null)
            return false;
        await _workflow.ReloadAsync(order, cancellationToken);
        var current = await _renewalOperationStore.GetByKeyAsync(operation.OperationKey, cancellationToken);
        if (current == null || !RenewalIdentity.CanSettle(current) || current.OperationId != operation.OperationId ||
            !MatchesRenewalOrder(current, order))
            return false;

        if (order.IsFulfilled)
        {
            // Order, ledger and notifications share one commit. A crash before the separate marker needs no debit.
            if (!await _workflow.ReadAsync(db => db.TenantBotLedgerEntries.AsNoTracking().AnyAsync(x =>
                x.TenantBotOrderId == order.Id && x.OrderId == order.OrderId && x.TenantBotId == order.TenantBotId &&
                x.OwnerTelegramUserId == order.OwnerTelegramUserId && x.CustomerTelegramUserId == order.CustomerTelegramUserId &&
                x.SalePriceToman == order.SalePriceToman && x.BaseCostToman == order.BaseCostToman, cancellationToken)))
                return false;
            await _renewalOperationStore.MarkSettledAsync(current, cancellationToken);
            return true;
        }

        var result = await ResumePaidRenewalUnderGateAsync(current, order, cancellationToken);
        if (result.Status != NowPaymentsSettlementStatus.Applied)
            return false;
        var persisted = await _renewalOperationStore.GetByKeyAsync(current.OperationKey, cancellationToken);
        return persisted?.SettlementStatus == XuiV3RenewalSettlementStatuses.Settled;
    }

    /// <summary>Matches an applied renewal to the precise financial obligation, including the original payer and storefront.</summary>
    /// <param name="row">Journal row keyed by public order ID, not by the workflow's numeric order gate.</param>
    /// <param name="order">Reloaded tenant renewal with original price in toman and optional legacy UUID.</param>
    /// <returns>True only if terms match. An unrelated buyer cannot settle or unlock this account.</returns>
    /// <remarks>Older authorized orders may omit a UUID. A supplied UUID must always be valid and equal.</remarks>
    private static bool MatchesRenewalOrder(XuiV3RenewalOperation row, TenantBotOrder order) =>
        row.OperationKey == "tenant-renew-" + order.OrderId && row.TenantBotOrderId == order.OrderId &&
        row.BotId == order.TenantBotId && row.TenantBotId == order.TenantBotId &&
        row.PaymentMethod == "tenant_order" && order.OrderKind == TenantBotOrderKinds.Renew &&
        row.TelegramUserId == order.CustomerTelegramUserId && row.ServiceKey == order.ServiceKey &&
        row.PriceToman == order.SalePriceToman && !string.IsNullOrWhiteSpace(order.TargetAccountEmail) &&
        RenewalIdentity.NormalizeEmail(row.TargetEmail) == RenewalIdentity.NormalizeEmail(order.TargetAccountEmail) &&
        (string.IsNullOrWhiteSpace(order.TargetAccountUuid) ||
         (!string.IsNullOrWhiteSpace(row.TargetUuid) && RenewalIdentity.Matches(row, order.TargetAccountUuid, order.TargetAccountEmail)));

    /// <summary>Consumes existing paid evidence and a frozen applied payload while holding the original tenant order gate.</summary>
    /// <param name="row">Existing durable operation; pending or held states never authorize wallet movement.</param>
    /// <param name="order">Reloaded, unfulfilled tenant renewal, isolated by public order ID and tenant id.</param>
    /// <param name="token">Cancellation of evidence reads and idempotent settlement.</param>
    /// <returns>Applied for a durable fulfillment, otherwise a safe non-payment status. No automatic refund.</returns>
    /// <remarks>Customer wallet routes use the existing reserved base receipt only. Card payments debit the owner,
    /// official routes credit the original profit in toman. A provider invoice is never created or rechecked remotely.
    /// The caller holds the same order gate used by all financial callbacks.</remarks>
    /// <example><code>return await ResumePaidRenewalUnderGateAsync(existing, order, token);</code></example>
    private async Task<NowPaymentsSettlementResult> ResumePaidRenewalUnderGateAsync(XuiV3RenewalOperation row,
        TenantBotOrder order, CancellationToken token)
    {
        if (!MatchesRenewalOrder(row, order) || !RenewalIdentity.CanSettle(row) ||
            row.SettlementStatus == XuiV3RenewalSettlementStatuses.Settled || order.IsFulfilled ||
            !await HasDurablePaidTenantOrderEvidenceAsync(order, token))
            return NowPaymentsSettlementResult.ProviderNotPaid();

        if (order.PaymentProvider == "wallet" &&
            await _credentialsDbContext.GetWalletOperationAsync(TenantCustomerWalletOwnerBaseCostRefundKey(order.Id), token) != null)
            return NowPaymentsSettlementResult.ProviderNotPaid();

        var tenant = await _workflow.ReadAsync(db => db.BotInstances.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == order.TenantBotId && x.Type == BotInstanceTypes.Tenant && x.OwnerTelegramUserId == order.OwnerTelegramUserId, token));
        var owner = await _credentialsDbContext.GetUserStatusWithId(order.OwnerTelegramUserId);
        var buyer = await _credentialsDbContext.GetUserStatusWithId(order.CustomerTelegramUserId);
        if (tenant == null || owner == null || buyer == null)
            return NowPaymentsSettlementResult.UserNotFound();

        var renewal = RebuildTenantRenewalForOperation(row);
        var payload = renewal.Payload;
        if (payload == null || payload.TotalGB != row.TargetTotalBytes || payload.ExpiryTime != row.TargetExpiryTime ||
            payload.Email != row.TargetEmail || !RenewalIdentity.Matches(row, payload.Uuid, payload.Email))
            return NowPaymentsSettlementResult.ProviderNotPaid();

        var selection = new XuiV3PurchaseSelection
        {
            ServiceKey = order.ServiceKey, TrafficGb = order.TrafficGb, DurationKey = order.DurationKey,
            UnlimitedPlanKey = order.UnlimitedPlanKey, AccountCount = 1
        };
        using var timing = XuiOperationTiming.Start();
        return await CompleteTenantRenewalFulfillmentAsync(order, owner, buyer, tenant, selection,
            "renewal-background-reconciliation", order.PaymentProvider is "tenant_card" or "wallet",
            BuildTenantMirroredClientForPayload(payload), renewal, row, timing, token);
    }

    /// <summary>
    /// Rebuilds a display-only tenant renewal calculation from a stored operation after a crash take-over.
    /// </summary>
    /// <param name="operation">Operation whose stored target values feed the reconstruction.</param>
    /// <returns>A detached projection, never used to call the panel again.</returns>
    /// <remarks>Only stored terms are read. The caller must validate the payload before projecting any receipt.</remarks>
    private static XuiV3RenewalCalculation RebuildTenantRenewalForOperation(XuiV3RenewalOperation operation)
    {
        return new XuiV3RenewalCalculation
        {
            Payload = RebuildTenantPayloadForOperation(operation),
            IsUnlimited = operation.IsUnlimited,
            ShouldResetTraffic = operation.ShouldResetTraffic,
            CurrentTotalBytes = operation.ExpectedTotalBytesBefore,
            CurrentExpiryTime = operation.ExpectedExpiryTimeBefore,
            RenewedTrafficGb = operation.AddedTrafficGb,
            RenewedTrafficBytes = operation.AddedTrafficBytes,
            TotalBytesAfterRenew = operation.TargetTotalBytes,
            UpdatedExpiryTime = operation.TargetExpiryTime,
            AddedDurationDays = operation.AddedDurationDays,
            FinalDurationDays = operation.AddedDurationDays,
            TargetAvailableTrafficGb = operation.AddedTrafficGb,
            TargetAvailableTrafficBytes = operation.AddedTrafficBytes
        };
    }

    /// <summary>
    /// Deserializes the exact tenant renewal mutation payload persisted before the original attempt.
    /// </summary>
    /// <param name="operation">Operation whose stored payload JSON is loaded.</param>
    /// <returns>The exact payload, or <c>null</c> when it is missing or corrupt.</returns>
    /// <remarks>Parsing failure keeps the order locked; malformed panel data must not be logged.</remarks>
    private static XuiV3ClientPayload RebuildTenantPayloadForOperation(XuiV3RenewalOperation operation)
    {
        if (string.IsNullOrWhiteSpace(operation.MutationPayloadJson))
            return null;

        try
        {
            return JsonConvert.DeserializeObject<XuiV3ClientPayload>(operation.MutationPayloadJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Builds a minimal client view from the stored tenant payload for fulfillment rendering.
    /// </summary>
    /// <param name="payload">Stored absolute payload that was applied to the panel.</param>
    /// <returns>A detached client mirroring the payload fields, or <c>null</c> when the payload is missing.</returns>
    /// <remarks>The mirrored client cannot authorize mutations. No live identity lookup is performed.</remarks>
    private static XuiV3Client BuildTenantMirroredClientForPayload(XuiV3ClientPayload payload)
    {
        if (payload == null)
            return null;

        return new XuiV3Client
        {
            Email = payload.Email,
            SubId = payload.SubId,
            TotalGB = payload.TotalGB,
            ExpiryTime = payload.ExpiryTime,
            Comment = payload.Comment,
            Enable = payload.Enable,
            TgId = payload.TgId,
            Uuid = payload.Uuid,
            Traffic = new XuiV3ClientTraffic { Email = payload.Email, TotalGB = payload.TotalGB, ExpiryTime = payload.ExpiryTime, Enable = payload.Enable }
        };
    }
}
