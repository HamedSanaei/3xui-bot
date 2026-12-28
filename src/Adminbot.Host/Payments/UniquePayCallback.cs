using Adminbot.Application.Payments;
using Adminbot.Domain;
using Adminbot.Domain.Payments;
using Microsoft.EntityFrameworkCore;

/// <summary>Routes both browser return and provider notification through the same read-only inquiry by saved payment id.</summary>
/// <param name="_userDbContextFactory">Factory for short-lived users.db contexts; local payment ids are global within this store.</param>
/// <param name="_uniquePayReconciliation">Authoritative inquiry coordinator shared with polling.</param>
/// <param name="_logger">Structured diagnostic sink. Never log bodies, signatures, addresses or credentials.</param>
/// <remarks>The hash is only a lookup hint. No supplied amount, purpose, status or callback body authorizes a credit or a new invoice.</remarks>
internal sealed class UniquePayCallback(
    UserDbContextFactory _userDbContextFactory,
    UniquePayReconciliationHostedService _uniquePayReconciliation,
    ILogger _logger) : IPaymentCallback<UniquePayTrigger>
{
    /// <summary>Serializes concurrent signals for the same UniquePay invoice across request scopes; durable receipts protect restarts.</summary>
    private static readonly AsyncKeyedGate UniquePayTriggerLock = new();

    /// <summary>Routes both browser return and provider notification through the same read-only inquiry by saved payment id.</summary>
    /// <param name="signal">Untrusted UniquePay evidence from the shared gateway routes. Do not log raw fields.</param>
    /// <param name="cancellationToken">Request lifetime for reads and handoff. A disconnect does not reverse persisted effects.</param>
    /// <returns>Public response disposition and provider-compatible acknowledgment, not a delivery or wallet instruction.</returns>
    /// <remarks>The hash is only a lookup hint. No supplied amount, purpose, status or callback body authorizes a credit or a new invoice.</remarks>
    /// <exception cref="OperationCanceledException">The caller cancelled a cancellable read or gate acquisition.</exception>
    /// <example><code>var reply = await handler.HandleAsync(signal, cancellationToken);</code></example>
    public async Task<CallbackReply> HandleAsync(UniquePayTrigger signal, CancellationToken cancellationToken)
    {
        var hashId = signal.HashId;
        var source = signal.ProviderCallback ? "provider-callback" : "return-trigger";
        if (string.IsNullOrWhiteSpace(hashId))
            return new(CallbackDisposition.Invalid, new { status = false, message = "hashId is required" });

        using var callbackLease = await UniquePayTriggerLock.EnterAsync(hashId, cancellationToken);
        try
        {
            await using var context = _userDbContextFactory.CreateDbContext();
            var payment = await context.UniquePayPaymentInfos
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.HashId == hashId, cancellationToken);
            if (payment == null)
                return new(CallbackDisposition.Unknown, new { status = false, message = "payment not found" });

            var settlement = await _uniquePayReconciliation.ReconcileProviderTriggerAsync(
                payment.Id,
                source,
                cancellationToken);
            return new(CallbackDisposition.Received, new
            {
                status = true,
                hashId = payment.HashId,
                settled = settlement.Status is NowPaymentsSettlementStatus.Applied or NowPaymentsSettlementStatus.AlreadyAdded,
                result = settlement.Status.ToString()
            });
        }
        catch (Exception ex) when (ex is UniquePayApiException or HttpRequestException or InvalidOperationException)
        {
            _logger.LogWarning("UniquePay HTTP trigger inquiry failed. Source={Source} ErrorType={ErrorType}",
                source, ex.GetType().Name);
            return new(CallbackDisposition.Unavailable, new { status = false, message = "provider inquiry unavailable" });
        }
    }
}
