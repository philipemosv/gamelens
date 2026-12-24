-- One row per analysis request. No foreign key to games: the owner may analyse a game the
-- weekly import has not seen yet.
CREATE TABLE IF NOT EXISTS jobs (
    request_id   uuid        PRIMARY KEY,
    app_id       integer     NOT NULL CHECK (app_id > 0),
    status       text        NOT NULL CHECK (status IN ('queued', 'collecting', 'analyzing', 'ready', 'failed', 'expired')),
    detail       text        NOT NULL DEFAULT '',
    requested_by text        NOT NULL CHECK (requested_by IN ('visitor', 'owner')),
    created_at   timestamptz NOT NULL DEFAULT now(),
    updated_at   timestamptz NOT NULL DEFAULT now()
)
