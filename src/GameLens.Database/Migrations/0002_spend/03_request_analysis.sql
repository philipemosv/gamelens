-- "Analyse this game", atomically, in one Data API call (a stored procedure, in SQL Server terms).
-- Version 2 (D-048): two more arguments, the spend caps. It is a new function next to version 1
-- (7 arguments), which the API deployed before this migration still calls; the argument counts
-- differ, so calls are never ambiguous. Version 1 is dropped by a later migration, after the deploy.
-- Outcomes: unknown-game, existing (an active job; nothing counted), daily-limit, monthly-limit,
-- daily-spend-limit, monthly-spend-limit (D-048), created.
-- Caps are NULL for the owner: counted, never refused. Spend caps are in micro-dollars and compare
-- what was already spent (the spend ledger, owner included); the analyze stage checks again.
CREATE OR REPLACE FUNCTION request_analysis(
    p_app_id        integer,
    p_request_id    uuid,
    p_requested_by  text,
    p_fallback_name text,
    p_daily_cap     integer,
    p_monthly_cap   integer,
    p_stale_after   interval,
    p_daily_spend_cap   bigint,
    p_monthly_spend_cap bigint)
RETURNS TABLE (outcome text, request_id text, status text, game_name text)
LANGUAGE plpgsql
AS $$
-- The output columns (request_id, status) share names with jobs columns: inside SQL, a name means the column.
#variable_conflict use_column
DECLARE
    v_name  text;
    v_day   text := 'day:' || to_char(now() AT TIME ZONE 'UTC', 'YYYY-MM-DD');
    v_month text := 'month:' || to_char(now() AT TIME ZONE 'UTC', 'YYYY-MM');
BEGIN
    SELECT g.name INTO v_name FROM games g WHERE g.app_id = p_app_id;
    v_name := COALESCE(v_name, p_fallback_name);
    IF v_name IS NULL THEN
        RETURN QUERY SELECT 'unknown-game'::text, NULL::text, NULL::text, NULL::text;
        RETURN;
    END IF;

    -- Safety net for a job whose messages were lost: it outlived every retry of both queues.
    UPDATE jobs j SET status = 'expired', detail = 'No progress for ' || p_stale_after::text, updated_at = now()
     WHERE j.app_id = p_app_id
       AND j.status IN ('queued', 'collecting', 'analyzing')
       AND j.updated_at < now() - p_stale_after;

    -- Inner block = savepoint: if a cap is reached, the job insert and the day count roll back together.
    BEGIN
        -- A concurrent request for the same game waits here on the unique index, then sees the winner's job.
        INSERT INTO jobs (request_id, app_id, status, requested_by)
        VALUES (p_request_id, p_app_id, 'queued', p_requested_by)
        ON CONFLICT (app_id) WHERE status IN ('queued', 'collecting', 'analyzing') DO NOTHING;
        IF NOT FOUND THEN
            -- The active job may have finished between the insert and this select: then report it as
            -- still existing (just finished) instead of returning no row; a new click starts a fresh one.
            RETURN QUERY
                SELECT 'existing'::text, j.request_id::text, j.status, v_name
                  FROM jobs j
                 WHERE j.app_id = p_app_id
                 ORDER BY j.updated_at DESC
                 LIMIT 1;
            RETURN;
        END IF;

        -- After the "existing" branch: a visitor opening a game already being analysed sees its progress.
        IF p_daily_spend_cap IS NOT NULL AND
           (SELECT COALESCE(SUM(s.micro_usd), 0) FROM spend s
             WHERE s.day = (now() AT TIME ZONE 'UTC')::date) >= p_daily_spend_cap THEN
            RAISE EXCEPTION 'daily-spend-limit' USING ERRCODE = 'P0001';
        END IF;
        IF p_monthly_spend_cap IS NOT NULL AND
           (SELECT COALESCE(SUM(s.micro_usd), 0) FROM spend s
             WHERE s.day >= date_trunc('month', now() AT TIME ZONE 'UTC')::date) >= p_monthly_spend_cap THEN
            RAISE EXCEPTION 'monthly-spend-limit' USING ERRCODE = 'P0001';
        END IF;

        INSERT INTO usage_counters AS u (period, analyses) VALUES (v_day, 1)
        ON CONFLICT (period) DO UPDATE SET analyses = u.analyses + 1
         WHERE p_daily_cap IS NULL OR u.analyses < p_daily_cap;
        IF NOT FOUND OR (p_daily_cap IS NOT NULL AND p_daily_cap < 1) THEN
            RAISE EXCEPTION 'daily-limit' USING ERRCODE = 'P0001';
        END IF;

        INSERT INTO usage_counters AS u (period, analyses) VALUES (v_month, 1)
        ON CONFLICT (period) DO UPDATE SET analyses = u.analyses + 1
         WHERE p_monthly_cap IS NULL OR u.analyses < p_monthly_cap;
        IF NOT FOUND OR (p_monthly_cap IS NOT NULL AND p_monthly_cap < 1) THEN
            RAISE EXCEPTION 'monthly-limit' USING ERRCODE = 'P0001';
        END IF;
    EXCEPTION WHEN raise_exception THEN
        RETURN QUERY SELECT SQLERRM::text, NULL::text, NULL::text, NULL::text;
        RETURN;
    END;

    RETURN QUERY SELECT 'created'::text, p_request_id::text, 'queued'::text, v_name;
END;
$$
