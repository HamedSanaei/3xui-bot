"""Report exact relationship exceptions without modifying historical evidence or printing keys."""

from images import require
from single_schema import pg_io


def audit_relationships(pg):
    """Check proposed logical references on every row. A missing link is not payment authority."""
    checks = {}

    def link(child, column, parent, key="id", scope="TRUE"):
        # All names and expressions below are literal, reviewed storage identifiers.
        checks[child + "." + column] = f"""
            SELECT count(*) FROM app.{child} c
            WHERE c.{column} IS NOT NULL AND NOT EXISTS (
              SELECT FROM app.{parent} p WHERE p.{key} = c.{column} AND ({scope}))"""

    link("wallet_operations", "telegram_user_id", "users", "telegram_user_id")
    link("tenant_wallet_routes", "tenant_order_id", "tenant_orders",
         scope="c.owner_telegram_user_id=p.owner_telegram_user_id")
    parties = """c.tenant_bot_id=p.tenant_bot_id AND c.order_ref=p.order_ref
                 AND c.customer_telegram_user_id=p.customer_telegram_user_id
                 AND c.owner_telegram_user_id=p.owner_telegram_user_id"""
    link("tenant_ledger_entries", "tenant_order_id", "tenant_orders",
         scope=parties + " AND c.base_cost_toman=p.base_cost_toman AND c.sale_price_toman=p.sale_price_toman")
    link("tenant_manual_payment_receipts", "tenant_order_id", "tenant_orders", scope=parties)
    link("tenant_manual_receipt_notifications", "receipt_id", "tenant_manual_payment_receipts")
    link("tenant_card_provisional_operations", "tenant_order_id", "tenant_orders", scope="p.order_ref=c.order_ref")
    link("tenant_card_provisional_reviews", "operation_key", "tenant_card_provisional_operations", "operation_key",
         "p.tenant_order_id=c.tenant_order_id")
    for table in ("tenant_order_notifications", "tenant_card_provisional_reviews", "tenant_discount_redemptions"):
        link(table, "tenant_order_id", "tenant_orders")
    same_store = "p.tenant_bot_id=c.tenant_bot_id"
    link("tenant_discount_quotes", "tenant_order_id", "tenant_orders",
         scope=same_store + " AND p.customer_telegram_user_id=c.customer_telegram_user_id")
    link("tenant_discount_quotes", "code_id", "tenant_discount_codes", scope=same_store)
    link("tenant_orders", "tenant_discount_code_id", "tenant_discount_codes", scope=same_store)
    link("tenant_discount_redemptions", "code_id", "tenant_discount_codes",
         scope="EXISTS (SELECT FROM app.tenant_orders o WHERE o.id=c.tenant_order_id AND o.tenant_bot_id=p.tenant_bot_id)")
    roles = "c.referred_telegram_user_id=p.referred_telegram_user_id AND c.referrer_telegram_user_id=p.referrer_telegram_user_id"
    for table in ("referral_payment_events", "referral_rewards"):
        link(table, "referral_relationship_id", "referral_relationships", scope=roles)
    link("referral_rewards", "referral_payment_event_id", "referral_payment_events",
         scope="p.referral_relationship_id=c.referral_relationship_id AND p.source_payment_key=c.source_payment_key")
    link("xui_renewal_operations", "tenant_order_ref", "tenant_orders", "order_ref",
         same_store + " AND p.customer_telegram_user_id=c.telegram_user_id")
    for provider in ("atlas_pay", "hoosh_pay", "unique_pay", "tetraminator", "swapino"):
        table = provider + "_payments"
        pointer = ("now_payments" if provider == "swapino" else provider) + "_payment_info_id"
        link(table, "tenant_order_id", "tenant_orders", scope="""
            c.bot_id=p.tenant_bot_id AND c.telegram_user_id=p.customer_telegram_user_id
            AND c.tenant_owner_telegram_user_id=p.owner_telegram_user_id AND c.payment_purpose='tenant_order'""")
        link("tenant_orders", pointer, table, scope="p.tenant_order_id=c.id")
    values = pg_io(pg, ";\n".join(checks.values()) + ";").splitlines()
    require(len(values) == len(checks) and all(v.isdecimal() for v in values), "Relationship audit failed")
    issues = {name: int(v) for name, v in zip(checks, values, strict=True) if int(v)}
    print(f"Audit: {len(checks)} logical joins, {len(issues)} requiring review", flush=True)
    for name, count in issues.items():
        print("REVIEW:", name, count)
    return issues
