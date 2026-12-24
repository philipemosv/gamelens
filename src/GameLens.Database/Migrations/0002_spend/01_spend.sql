-- Spend ledger (D-048): one row per recorded part of an analysis, priced in micro-dollars
-- (US$ 1 = 1,000,000; bigint travels exactly through the Data API, numeric comes back as text).
-- entry_id is chosen by the caller before writing, so a retried write never counts twice, while a
-- paid call that really happened again (a redelivered message) is a new row. Raw tokens are kept,
-- so the cost can be recomputed if prices change. No foreign key to jobs: spend is never dropped.
CREATE TABLE IF NOT EXISTS spend (
    entry_id            uuid        PRIMARY KEY,
    request_id          uuid        NOT NULL,
    day                 date        NOT NULL DEFAULT (now() AT TIME ZONE 'UTC')::date,
    chat_cache_hit      bigint      NOT NULL CHECK (chat_cache_hit >= 0),
    chat_cache_miss     bigint      NOT NULL CHECK (chat_cache_miss >= 0),
    chat_output         bigint      NOT NULL CHECK (chat_output >= 0),
    embedding_estimated bigint      NOT NULL CHECK (embedding_estimated >= 0),
    micro_usd           bigint      NOT NULL CHECK (micro_usd >= 0),
    created_at          timestamptz NOT NULL DEFAULT now()
)
