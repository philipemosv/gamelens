-- Day and month totals are sums over a day range.
CREATE INDEX IF NOT EXISTS spend_day ON spend (day)
