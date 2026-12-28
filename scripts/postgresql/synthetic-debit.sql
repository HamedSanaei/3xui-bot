-- Synthetic order only. Never installed as an application function or migration.
-- The lab writer has no rights to update/delete a receipt or post to another database.
BEGIN;
DO $lab$
DECLARE
    order_row workflow."OwnedPurchaseOrders"%ROWTYPE;
    receipt wallet."WalletOperations"%ROWTYPE;
    results bigint[];
    balance bigint;
    debit bigint;
    event_key text;
    stamp text;
BEGIN
    IF current_database() <> 'adminbot_lab' OR current_user <> 'order_writer' THEN
        RAISE EXCEPTION 'Not the isolated order writer';
    END IF;

    -- Serialise retries on the same order, then lock the global wallet, not a bot-local balance.
    SELECT * INTO STRICT order_row FROM workflow."OwnedPurchaseOrders" WHERE "Id" = 'pg-new' FOR UPDATE;
    SELECT array_agg("Result" ORDER BY "Position") INTO results
      FROM workflow."OwnedPurchaseItems" WHERE "OrderId" = order_row."Id";
    IF order_row."BuyerId" <> 4200000123 OR order_row."BotId" <> 'a' OR order_row."SiteWallet" <> 0
       OR order_row."SealedAtUtc" IS NULL OR order_row."StoppedAtUtc" IS NOT NULL
       OR order_row."Quantity" <> 2 OR results IS DISTINCT FROM ARRAY[1,2]::bigint[]
       OR order_row."UnitToman" <> 25000 THEN
        RAISE EXCEPTION 'Unexpected lab order evidence';
    END IF;

    -- Only item 1 has proof of creation; item 2 was rejected.
    debit := -order_row."UnitToman";
    event_key := 'purchase:' || order_row."Id" || ':debit';
    SELECT "AccountBalance" INTO STRICT balance FROM wallet."Users"
      WHERE "TelegramUserId" = order_row."BuyerId" FOR UPDATE;
    SELECT * INTO receipt FROM wallet."WalletOperations" WHERE "OperationKey" = event_key;
    IF FOUND THEN
        IF receipt."TelegramUserId" <> order_row."BuyerId" OR receipt."AmountToman" <> debit
           OR receipt."BeforeBalance" + debit <> receipt."AfterBalance"
           OR receipt."BotId" IS DISTINCT FROM order_row."BotId" OR order_row."FundedAtUtc" IS NULL THEN
            RAISE EXCEPTION 'Conflicting replay';
        END IF;
        RETURN;
    END IF;
    IF order_row."FundedAtUtc" IS NOT NULL OR balance + debit < 0 THEN
        RAISE EXCEPTION 'Cannot fund';
    END IF;

    stamp := to_char(clock_timestamp() AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI:SS.US');
    UPDATE wallet."Users" SET "AccountBalance" = balance + debit WHERE "TelegramUserId" = order_row."BuyerId";
    IF current_setting('lab.interrupt', true) = 'yes' THEN
        RAISE EXCEPTION 'Simulated interruption after balance update';
    END IF;
    INSERT INTO wallet."WalletOperations"
        ("OperationKey","TelegramUserId","AmountToman","BeforeBalance","AfterBalance","BotId",
         "CreatedAtUtc","ApprovalKind","ReconciledAtUtc")
    VALUES (event_key,order_row."BuyerId",debit,balance,balance+debit,order_row."BotId",stamp,'official',stamp);
    INSERT INTO workflow."WalletLedgerEntries"
        ("AmountToman","BalanceAfter","BalanceBefore","BotId","BotType","CreatedAtUtc","Direction",
         "OrderId","Reason","TelegramUserId","IdempotencyKey")
    VALUES (-debit,balance+debit,balance,order_row."BotId",'owned',stamp,'debit',
            order_row."Id",'account_purchase',order_row."BuyerId",event_key);
    UPDATE workflow."OwnedPurchaseOrders" SET "FundedAtUtc" = stamp WHERE "Id" = order_row."Id";
END
$lab$;
COMMIT;
