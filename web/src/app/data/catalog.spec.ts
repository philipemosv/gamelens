import {
  idShard,
  initials,
  matchesQuery,
  parseCatalogPointer,
  parseShard,
  rank,
  shardKey,
  words,
} from './catalog';

describe('catalog search rules (mirror of CatalogIndex in C#)', () => {
  it('splits names into plain lower-case words', () => {
    expect(words('Pokémon: Red')).toEqual(['pokemon', 'red']);
    expect(words('東方')).toEqual([]);
  });

  it('picks the shard of the longest real word', () => {
    expect(shardKey('the wit')).toBe('wit');
    expect(shardKey('eld ring')).toBe('rin');
    expect(shardKey('  ')).toBeNull();
  });

  it('uses the first word when no word is long enough, like the C# keys ("Ys", "Go")', () => {
    expect(shardKey('Ys')).toBe('ys');
    expect(shardKey('go')).toBe('go');
    expect(shardKey('the')).toBe('the');
  });

  it('matches when every typed word starts a word of the name', () => {
    expect(matchesQuery('Elden Ring', 'eld rin')).toBe(true);
    expect(matchesQuery('Lies of P', 'lies of p')).toBe(true);
    expect(matchesQuery('Elden Ring', 'ring elden x')).toBe(false);
  });

  it('ranks names starting like the query, then shorter names', () => {
    expect(rank('Hades', 'hades')).toBeLessThan(rank('Hades II', 'hades'));
    expect(rank('Hades II', 'hades')).toBeLessThan(rank('Shadows of Hades', 'hades'));
  });

  it('keeps only well-formed shard entries', () => {
    expect(
      parseShard({ schemaVersion: 1, games: [[1, 'A'], [0, 'zero'], ['2', 'B'], [3]] }),
    ).toEqual([{ appId: 1, name: 'A' }]);
    expect(() => parseShard({ schemaVersion: 2, games: [] })).toThrow();
  });

  it('accepts only a plain version folder name in the pointer', () => {
    expect(
      parseCatalogPointer({ schemaVersion: 1, version: '20261228T060000Z', games: 2 }).version,
    ).toBe('20261228T060000Z');
    expect(() => parseCatalogPointer({ schemaVersion: 1, version: '../x', games: 2 })).toThrow();
  });

  it('makes initials from up to two words, skipping stop words', () => {
    expect(initials('The Outer Wilds Tour')).toBe('OW');
    expect(initials('Celeste')).toBe('C');
    expect(initials('東方')).toBe('?');
  });

  it('puts each game in the id shard of its app id divided by 10,000', () => {
    expect([idShard(570), idShard(9_999), idShard(10_000), idShard(1_285_190)]).toEqual([
      0, 0, 1, 128,
    ]);
  });
});
