-- Partial unique index (a filtered index in SQL Server): at most one active job per game.
-- Ten visitors opening the same new game create one job; the database enforces it, not the code.
CREATE UNIQUE INDEX IF NOT EXISTS jobs_one_active_per_game ON jobs (app_id)
    WHERE status IN ('queued', 'collecting', 'analyzing')
