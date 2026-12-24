-- Paid embeddings, shared by every analysis. key = SHA-256 of model settings + review text, so a
-- vector is never stored twice and never overwritten. 512 = Cohere Embed v4 as configured; a model
-- with other dimensions needs a migration. No HNSW index yet: nothing searches by similarity (D-043).
CREATE TABLE IF NOT EXISTS embeddings (
    key        text        PRIMARY KEY CHECK (char_length(key) = 64),
    embedding  vector(512) NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now()
)
