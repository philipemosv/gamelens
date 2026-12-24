-- The Steam catalog (IStoreService/GetAppList, games only), imported weekly. The authority for
-- "does this app exist" and for its name: a visitor sends only an app id.
CREATE TABLE IF NOT EXISTS games (
    app_id        integer     PRIMARY KEY CHECK (app_id > 0),
    name          text        NOT NULL CHECK (char_length(name) BETWEEN 1 AND 100),
    last_modified timestamptz NOT NULL,
    imported_at   timestamptz NOT NULL DEFAULT now()
)
