# ADR 007 — Telegram routing and access

**Status:** Accepted · [Conversation state](ADR-008-conversation-state.md)

## Context

Multiple owned bots and independent tenant storefronts handle the same Telegram users. Old inline
buttons survive releases, and a valid callback format does not establish permission to act.

## Decision

Keep one receiver per token and fence endpoint transitions. Preserve the narrowly authorized
emergency admin path. Ordinary updates enter a durable inbox deduplicated by bot and update ID,
then a bounded, fair scheduler with FIFO per bot and user. Scope rate controls accordingly;
do not drop payment evidence, recovery work or unrelated users' updates.

Compose small middleware for context, navigation, access, routing and diagnostics. Share use
cases across bots with explicit policies and presenters. Keep legacy `x3:`, `TN:` and `APPDL:`
contracts readable. Distinguish repeatable navigation from one-use actions. Revalidate sender,
bot, store, permissions, target and relevant state when consuming an action. Never place credentials
or full account links in callback data.

## Consequences and verification

Keep Persian-first `.resx` resources and markup in the adapter. Test stale and forged actions, restart,
same user in two bots and slow-lane isolation. Acknowledging a callback or hiding a button must
not change business authority. Recovery after a webhook conflict must not spawn a second poller.
