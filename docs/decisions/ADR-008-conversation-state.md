# ADR 008 — One active conversation per bot and user

**Status:** Accepted · [Telegram routing](ADR-007-telegram-architecture.md)

## Context

[Persisted state](../../Services/UserStateStore.cs) and the
[in-memory purchase session](../../Services/XuiV3PurchaseSessionStore.cs) can disagree.
Persisted selections may also outlive the plan catalog or the actor's permissions.

## Decision

Use explicit typed transitions keyed by internal BotId and TelegramUserId. Persisted state is
authoritative; caches must be disposable. A new primary flow replaces temporary input only.
Tariffs, help, release history and other side interactions leave the current step intact.

Parse addressed `/start` first on both bot types and `/refresh` on owned bots only. Preserve
referral and payment-return semantics. Clear only this conversation and its legacy session before
the menu access checks; still apply blocking and join requirements. Never reset orders, receipts,
claims or another bot's state. In legacy partial updates null preserves a value; use explicit clear
semantics. A stale selection returns to a valid step without consuming unrelated user input.

## Consequences and verification

Model invalid transitions explicitly. Check actor, target, active service, permission and live price
again before an unpaid commitment. Cover reset during checkout, a foreign bot mention, concurrent
callbacks, disabled plans, restarts and recovery of an already admitted order after reset.
