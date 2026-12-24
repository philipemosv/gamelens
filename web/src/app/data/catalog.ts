/**
 * Search over the whole Steam catalog without a server (D-043). The importer writes one static
 * shard per 3-character word prefix (data/catalog/{version}/{key}.json); typing "eld" downloads
 * the "eld" shard and filters it here. These rules mirror GameLens.Publishing.CatalogIndex:
 * change both together.
 */

export const CATALOG_SCHEMA_VERSION = 1;
export const KEY_LENGTH = 3;
export const STOP_WORDS: ReadonlySet<string> = new Set(['the', 'and', 'for', 'with']);

export interface CatalogPointer {
  readonly version: string;
  readonly games: number;
}

export interface CatalogGame {
  readonly appId: number;
  readonly name: string;
}

/** Lower case, accents removed, every run of other characters a separator: "Pokémon: Red" → ["pokemon", "red"]. */
export function words(text: string): string[] {
  return text
    .normalize('NFD')
    .replace(/\p{Mn}/gu, '')
    .toLowerCase()
    .split(/[^a-z0-9]+/)
    .filter((w) => w !== '');
}

/**
 * The shard to download for a query: the 3-letter prefix of its longest real word. Like the
 * C# Keys, a query with no such word uses its first word ("Ys" reads shard "ys", where games
 * whose words are all short are filed). Null for an empty query.
 */
export function shardKey(query: string): string | null {
  const all = words(query);
  if (all.length === 0) return null;
  const candidates = all.filter((w) => w.length >= KEY_LENGTH && !STOP_WORDS.has(w));
  if (candidates.length === 0) return all[0].slice(0, KEY_LENGTH);
  const longest = candidates.reduce((a, b) => (b.length > a.length ? b : a));
  return longest.slice(0, KEY_LENGTH);
}

/** Every word of the query starts some word of the name: "eld rin" finds "Elden Ring". */
export function matchesQuery(name: string, query: string): boolean {
  const wanted = words(query);
  if (wanted.length === 0) return false;
  const have = words(name);
  return wanted.every((q) => have.some((w) => w.startsWith(q)));
}

/** Names that start like the query first, then shorter names: "hades" before "Hades II: Fan Art Pack". */
export function rank(name: string, query: string): number {
  const first = words(query)[0] ?? '';
  const startsWith = (words(name)[0] ?? '').startsWith(first) ? 0 : 1;
  return startsWith * 1000 + Math.min(name.length, 999);
}

export function parseCatalogPointer(value: unknown): CatalogPointer {
  const v = value as Record<string, unknown> | null;
  if (
    !v ||
    v['schemaVersion'] !== CATALOG_SCHEMA_VERSION ||
    typeof v['version'] !== 'string' ||
    !/^[0-9TZ]+$/.test(v['version']) ||
    typeof v['games'] !== 'number'
  ) {
    throw new Error('catalog/current.json: unexpected shape');
  }
  return { version: v['version'], games: v['games'] };
}

export function parseShard(value: unknown): CatalogGame[] {
  const v = value as Record<string, unknown> | null;
  if (!v || v['schemaVersion'] !== CATALOG_SCHEMA_VERSION || !Array.isArray(v['games'])) {
    throw new Error('catalog shard: unexpected shape');
  }
  return v['games'].flatMap((entry: unknown) =>
    Array.isArray(entry) &&
    Number.isInteger(entry[0]) &&
    (entry[0] as number) > 0 &&
    typeof entry[1] === 'string'
      ? [{ appId: entry[0] as number, name: entry[1] }]
      : [],
  );
}

/** Games per id shard: data/catalog/{version}/ids/{floor(appId / 10000)}.json (D-046). */
export const ID_SHARD_SIZE = 10_000;

export function idShard(appId: number): number {
  return Math.floor(appId / ID_SHARD_SIZE);
}

/** Steam's small capsule, served through our CloudFront (only allowed file patterns pass there). */
export function thumbnailUrl(appId: number): string {
  return `/store_item_assets/steam/apps/${appId}/capsule_231x87.jpg`;
}

/** Steam's wide key art without text (1920×620), the report page's background (D-046). */
export function heroUrl(appId: number): string {
  return `/store_item_assets/steam/apps/${appId}/library_hero.jpg`;
}

/** Up to two letters for a game with no capsule: "Hollow Knight" → "HK". */
export function initials(name: string): string {
  const letters = words(name)
    .filter((w) => !STOP_WORDS.has(w))
    .map((w) => w[0].toUpperCase());
  return letters.slice(0, 2).join('') || '?';
}
