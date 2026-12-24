-- New analyses per period: 'day:2026-12-23' and 'month:2026-12' (UTC). Capped by request_analysis.
CREATE TABLE IF NOT EXISTS usage_counters (
    period   text    PRIMARY KEY,
    analyses integer NOT NULL CHECK (analyses >= 0)
)
