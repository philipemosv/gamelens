import { ComponentFixture, TestBed } from '@angular/core/testing';

import { GameIndexEntry } from '../data/contract';
import { CatalogGame } from '../data/catalog';
import { GameDataService } from '../data/game-data.service';
import { GameSearch, Suggestion, filterGames, mergeSuggestions } from './game-search';

const games: GameIndexEntry[] = [
  {
    appId: 1145360,
    name: 'Hades',
    totalReviews: 155545,
    positivePercent: 98.4,
    reportPath: 'reports/1145360.json',
  },
  {
    appId: 367520,
    name: 'Hollow Knight',
    totalReviews: 215838,
    positivePercent: 96.9,
    reportPath: 'reports/367520.json',
  },
  {
    appId: 1627720,
    name: 'Lies of P',
    totalReviews: 38552,
    positivePercent: 93.2,
    reportPath: 'reports/1627720.json',
  },
];

describe('filterGames', () => {
  it('returns every game for an empty query', () => {
    expect(filterGames(games, '  ').length).toBe(3);
  });

  it('matches any part of the name, ignoring case and accents', () => {
    expect(filterGames(games, 'KNIGHT').map((g) => g.name)).toEqual(['Hollow Knight']);
    expect(filterGames(games, 'hadés').map((g) => g.name)).toEqual(['Hades']);
  });
});

describe('mergeSuggestions', () => {
  const catalog: CatalogGame[] = [
    { appId: 1145360, name: 'Hades' },
    { appId: 1145350, name: 'Hades II' },
    { appId: 9, name: 'Shadows of Hades' },
    { appId: 10, name: 'Hadean Lands' },
  ];

  it('lists games with a report first, then catalog matches without duplicates, best first', () => {
    const merged = mergeSuggestions(filterGames(games, 'hades'), catalog, 'hades');

    expect(merged.map((g) => [g.name, g.totalReviews])).toEqual([
      ['Hades', 155545],
      ['Hades II', null],
      ['Shadows of Hades', null],
    ]);
  });

  it('keeps at most eight suggestions', () => {
    const many = Array.from({ length: 20 }, (_, i) => ({ appId: i + 1, name: `Hades clone ${i}` }));

    expect(mergeSuggestions([], many, 'hades').length).toBe(8);
  });
});

describe('GameSearch', () => {
  let fixture: ComponentFixture<GameSearch>;
  let input: HTMLInputElement;
  let chosen: Suggestion[];
  let shards: string[];

  const options = () =>
    Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll<HTMLElement>('[role=option]'),
    );
  const key = async (k: string) => {
    input.dispatchEvent(new KeyboardEvent('keydown', { key: k, bubbles: true, cancelable: true }));
    await fixture.whenStable();
  };
  const type = async (text: string) => {
    input.value = text;
    input.dispatchEvent(new Event('input'));
    await fixture.whenStable();
  };

  beforeEach(async () => {
    shards = [];
    const fake: Partial<GameDataService> = {
      getCatalogShard: (key: string) => {
        shards.push(key);
        return Promise.resolve(
          key === 'cel'
            ? [
                { appId: 504230, name: 'Celeste' },
                { appId: 7, name: 'Celestial Command' },
              ]
            : [],
        );
      },
    };
    TestBed.configureTestingModule({ providers: [{ provide: GameDataService, useValue: fake }] });
    fixture = TestBed.createComponent(GameSearch);
    fixture.componentRef.setInput('games', games);
    chosen = [];
    fixture.componentInstance.selected.subscribe((g) => chosen.push(g));
    await fixture.whenStable();
    input = (fixture.nativeElement as HTMLElement).querySelector('input')!;
  });

  it('shows every game when the empty field gets focus', async () => {
    input.dispatchEvent(new Event('focus'));
    await fixture.whenStable();

    expect(options().map((o) => o.querySelector('.name')?.textContent)).toEqual([
      'Hades',
      'Hollow Knight',
      'Lies of P',
    ]);
    expect(input.getAttribute('aria-expanded')).toBe('true');
  });

  it('filters while typing and shows the total reviews', async () => {
    await type('ho');

    expect(options().length).toBe(1);
    expect(options()[0].textContent).toContain('215,838 reviews');
  });

  it('moves with the arrow keys and selects with Enter', async () => {
    input.dispatchEvent(new Event('focus'));
    await key('ArrowDown');
    await key('ArrowDown');

    expect(input.getAttribute('aria-activedescendant')).toBe('game-option-1');
    await key('Enter');
    expect(chosen.map((g) => g.name)).toEqual(['Hollow Knight']);
  });

  it('wraps around from the first option with ArrowUp', async () => {
    input.dispatchEvent(new Event('focus'));
    await key('ArrowUp');

    expect(input.getAttribute('aria-activedescendant')).toBe('game-option-2');
  });

  it('ignores Enter when no option is highlighted', async () => {
    input.dispatchEvent(new Event('focus'));
    await key('Enter');

    expect(chosen).toEqual([]);
  });

  it('reopens the list on click after Escape', async () => {
    input.dispatchEvent(new Event('focus'));
    await key('Escape');
    input.dispatchEvent(new MouseEvent('click'));
    await fixture.whenStable();

    expect(options().length).toBe(3);
  });

  it('announces how many games match', async () => {
    await type('zelda');
    await new Promise((r) => setTimeout(r, GameSearch.DEBOUNCE_MS + 10));
    await fixture.whenStable();

    expect((fixture.nativeElement as HTMLElement).querySelector('[aria-live]')?.textContent).toBe(
      'No game matches.',
    );
  });

  it('closes with Escape', async () => {
    input.dispatchEvent(new Event('focus'));
    await key('Escape');

    expect(options().length).toBe(0);
    expect(input.getAttribute('aria-expanded')).toBe('false');
  });

  it('says when nothing matches', async () => {
    await type('zelda');
    await new Promise((r) => setTimeout(r, GameSearch.DEBOUNCE_MS + 10));
    await fixture.whenStable();

    expect(options()[0].textContent).toContain('No game matches "zelda"');
  });

  it('searches the Steam catalog from three letters, with thumbnails and "No report yet"', async () => {
    await type('ce');
    expect(shards).toEqual([]);

    await type('cele');
    await new Promise((r) => setTimeout(r, GameSearch.DEBOUNCE_MS + 10));
    await fixture.whenStable();

    expect(shards).toEqual(['cel']);
    expect(options().map((o) => o.querySelector('.name')?.textContent)).toEqual([
      'Celeste',
      'Celestial Command',
    ]);
    expect(options()[0].textContent).toContain('No report yet');
    const img = options()[0].querySelector('img')!;
    expect(img.getAttribute('src')).toBe('/store_item_assets/steam/apps/504230/capsule_231x87.jpg');
    expect(img.getAttribute('alt')).toBe('');
  });

  it('shows the initials of a game whose capsule Steam does not have', async () => {
    await type('cele');
    await new Promise((r) => setTimeout(r, GameSearch.DEBOUNCE_MS + 10));
    await fixture.whenStable();

    options()[0].querySelector('img')!.dispatchEvent(new Event('error'));
    await fixture.whenStable();

    expect(options()[0].querySelector('img')).toBeNull();
    expect(options()[0].querySelector('.initials')?.textContent).toBe('C');
  });

  it('downloads only the shard of the last query when typing fast', async () => {
    await type('cel');
    await type('celes');
    await type('zel');
    await new Promise((r) => setTimeout(r, GameSearch.DEBOUNCE_MS + 10));

    expect(shards).toEqual(['zel']);
  });
});
