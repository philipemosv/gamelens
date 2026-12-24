-- Version 1 of request_analysis (7 arguments, no spend caps) stayed during the deploy of D-048,
-- so the API deployed before migration 0002 kept working. Every caller now uses version 2.
DROP FUNCTION IF EXISTS request_analysis(integer, uuid, text, text, integer, integer, interval)
