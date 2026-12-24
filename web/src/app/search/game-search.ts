import { Component, DestroyRef, computed, inject, input, output, signal } from '@angular/core';

import { CatalogGame, initials, matchesQuery, rank, shardKey, thumbnailUrl } from '../data/catalog';
import { GameIndexEntry } from '../data/contract';
import { GameDataService } from '../data/game-data.service';
import { formatInteger } from '../shared/format';
import { Icon } from '../shared/icon';

/** One line of the list: a game with a report (reviews known) or any Steam game (reviews null). */
export interface Suggestion {
  readonly appId: number;
  readonly name: string;
  readonly totalReviews: number | null;
}

export const MAX_SUGGESTIONS = 8;

/** Games with a report first (as filtered), then catalog games not already listed, best match first. */
export function mergeSuggestions(
  reported: readonly GameIndexEntry[],
  catalog: readonly CatalogGame[],
  query: string,
): Suggestion[] {
  const seen = new Set(reported.map((g) => g.appId));
  const fromCatalog = catalog
    .filter((g) => !seen.has(g.appId) && matchesQuery(g.name, query))
    .sort((a, b) => rank(a.name, query) - rank(b.name, query) || a.appId - b.appId);
  return [
    ...reported.map((g) => ({ appId: g.appId, name: g.name, totalReviews: g.totalReviews })),
    ...fromCatalog.map((g) => ({ appId: g.appId, name: g.name, totalReviews: null })),
  ].slice(0, MAX_SUGGESTIONS);
}

/** Case- and accent-insensitive match on any part of the name ("lies" finds "Lies of P"). */
export function filterGames(games: readonly GameIndexEntry[], query: string): GameIndexEntry[] {
  const normalize = (s: string) =>
    s
      .normalize('NFD')
      .replace(/\p{Diacritic}/gu, '')
      .toLowerCase()
      .trim();
  const q = normalize(query);
  return q === '' ? [...games] : games.filter((g) => normalize(g.name).includes(q));
}

/**
 * ARIA combobox: a text field plus a listbox of suggestions. Games with a report come from the
 * index; from 3 letters on, the whole Steam catalog is searched through a static shard (no
 * server, no database: D-043). Thumbnails are Steam capsules served by our own CloudFront.
 */
@Component({
  selector: 'app-game-search',
  imports: [Icon],
  template: `
    <div class="combo">
      <label for="game-search" class="visually-hidden">Game name</label>
      <div class="field">
        <app-icon name="search" />
        <input
          id="game-search"
          type="text"
          role="combobox"
          autocomplete="off"
          spellcheck="false"
          placeholder="Type a game, e.g. Hades"
          aria-autocomplete="list"
          aria-controls="game-suggestions"
          [attr.aria-expanded]="open()"
          [attr.aria-activedescendant]="open() && active() >= 0 ? 'game-option-' + active() : null"
          [value]="query()"
          (input)="onInput($event)"
          (focus)="open.set(true)"
          (click)="open.set(true)"
          (blur)="open.set(false)"
          (keydown)="onKeydown($event)"
        />
      </div>
      @if (open()) {
        <ul id="game-suggestions" role="listbox" aria-label="Suggestions">
          @for (game of matches(); track game.appId; let i = $index) {
            <li
              role="option"
              [id]="'game-option-' + i"
              [attr.aria-selected]="i === active()"
              [class.active]="i === active()"
              (mousedown)="$event.preventDefault()"
              (click)="choose(game)"
              (mousemove)="active.set(i)"
            >
              @if (missing().has(game.appId)) {
                <span class="thumb initials" aria-hidden="true">{{ initialsOf(game.name) }}</span>
              } @else {
                <img
                  class="thumb"
                  [src]="thumbnail(game.appId)"
                  alt=""
                  width="92"
                  height="35"
                  loading="lazy"
                  decoding="async"
                  (error)="markMissing(game.appId)"
                />
              }
              <span class="text">
                <span class="name">{{ game.name }}</span>
                <span class="count" [class.reported]="game.totalReviews !== null">
                  @if (game.totalReviews !== null) {
                    <app-icon name="logo" [size]="14" />
                  }
                  {{ reviews(game) }}
                </span>
              </span>
            </li>
          } @empty {
            <li class="empty" role="option" aria-disabled="true">
              @if (searching()) {
                Searching all Steam games…
              } @else {
                No game matches "{{ query() }}"
              }
            </li>
          }
        </ul>
      }
      <p class="visually-hidden" aria-live="polite">{{ open() ? status() : '' }}</p>
    </div>
  `,
  styles: `
    .combo {
      position: relative;
    }
    .field {
      display: flex;
      align-items: center;
      gap: 12px;
      padding: 0 18px;
      background: var(--surface);
      border-radius: var(--radius-card);
      color: var(--accent);
    }
    .field:focus-within {
      box-shadow: 0 0 0 4px var(--positive-on-dark);
    }
    input {
      flex: 1;
      min-width: 0;
      height: 64px;
      border: 0;
      outline: 0;
      background: none;
      font: 400 1.1875rem var(--font-body);
      color: var(--text);
    }
    input::placeholder {
      color: var(--text-muted);
    }
    ul {
      position: absolute;
      z-index: 10;
      top: calc(100% + 8px);
      left: 0;
      right: 0;
      margin: 0;
      padding: 6px;
      list-style: none;
      background: var(--surface);
      border-radius: var(--radius-card);
      box-shadow: 0 24px 60px rgba(0, 0, 0, 0.35);
    }
    li {
      display: flex;
      align-items: center;
      gap: 12px;
      min-height: 52px;
      padding: 6px 10px;
      border-radius: 10px;
      color: var(--text);
      cursor: pointer;
    }
    li:hover {
      outline: 1px solid var(--accent-line);
    }
    li.active {
      background: var(--accent-soft);
      outline: 2px solid var(--accent);
    }
    .thumb {
      flex: none;
      width: 92px;
      height: 35px;
      border-radius: 4px;
      object-fit: cover;
      /* Placeholder while loading. */
      background: var(--grid);
    }
    .initials {
      display: flex;
      align-items: center;
      justify-content: center;
      background: linear-gradient(135deg, #1d2550, #2447d8);
      color: #fff;
      font: 700 0.8125rem var(--font-heading);
      letter-spacing: 0.04em;
    }
    .text {
      flex: 1;
      min-width: 0;
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 12px;
    }
    .name {
      min-width: 0;
      font-weight: 500;
      overflow-wrap: anywhere;
    }
    .count {
      flex: none;
      display: inline-flex;
      align-items: center;
      gap: 6px;
      color: var(--text-muted);
      font-size: 0.8125rem;
      font-variant-numeric: tabular-nums;
    }
    .count.reported {
      color: var(--accent);
      font-weight: 600;
    }
    .empty {
      color: var(--text-muted);
      cursor: default;
    }
    @media (max-width: 600px) {
      .text {
        flex-direction: column;
        align-items: flex-start;
        gap: 2px;
      }
    }
  `,
})
export class GameSearch {
  /** Pause after the last keystroke before a shard is downloaded. */
  static readonly DEBOUNCE_MS = 150;

  readonly games = input.required<readonly GameIndexEntry[]>();
  readonly selected = output<Suggestion>();

  private readonly data = inject(GameDataService);
  protected readonly query = signal('');
  protected readonly open = signal(false);
  protected readonly active = signal(-1);
  /** Catalog games of the shard for the current query (unfiltered). */
  private readonly catalog = signal<readonly CatalogGame[]>([]);
  protected readonly searching = signal(false);
  private lookup = 0;
  private timer: ReturnType<typeof setTimeout> | undefined;

  protected readonly matches = computed(() =>
    mergeSuggestions(filterGames(this.games(), this.query()), this.catalog(), this.query()),
  );

  protected readonly status = computed(() => {
    const count = this.matches().length;
    if (count === 0) return this.searching() ? 'Searching.' : 'No game matches.';
    return `${count} ${count === 1 ? 'game' : 'games'} available.`;
  });

  constructor() {
    inject(DestroyRef).onDestroy(() => clearTimeout(this.timer));
  }

  protected reviews = (game: Suggestion) =>
    game.totalReviews === null ? 'No report yet' : `${formatInteger(game.totalReviews)} reviews`;

  protected thumbnail = thumbnailUrl;

  /** Games whose capsule failed to load: they show initials instead. */
  protected readonly missing = signal<ReadonlySet<number>>(new Set());

  protected markMissing(appId: number): void {
    this.missing.update((s) => new Set(s).add(appId));
  }

  protected initialsOf = initials;

  protected onInput(event: Event): void {
    this.query.set((event.target as HTMLInputElement).value);
    this.open.set(true);
    this.active.set(this.matches().length > 0 ? 0 : -1);
    this.searchCatalog(this.query());
  }

  private searchCatalog(query: string): void {
    clearTimeout(this.timer);
    const id = ++this.lookup;
    const key = shardKey(query);
    if (key === null) {
      this.catalog.set([]);
      this.searching.set(false);
      return;
    }
    this.searching.set(true);
    this.timer = setTimeout(() => {
      this.data
        .getCatalogShard(key)
        .catch(() => [] as CatalogGame[])
        .then((games) => {
          // Typing fast: only the latest lookup may update the list.
          if (id !== this.lookup) return;
          this.catalog.set(games);
          this.searching.set(false);
          if (this.active() < 0 && this.matches().length > 0) this.active.set(0);
        });
    }, GameSearch.DEBOUNCE_MS);
  }

  protected onKeydown(event: KeyboardEvent): void {
    const count = this.matches().length;
    switch (event.key) {
      case 'ArrowDown':
        event.preventDefault();
        this.open.set(true);
        if (count > 0) this.active.set((this.active() + 1) % count);
        break;
      case 'ArrowUp':
        event.preventDefault();
        this.open.set(true);
        if (count > 0) this.active.set(this.active() <= 0 ? count - 1 : this.active() - 1);
        break;
      case 'Enter': {
        // Only an option the user can see highlighted (and a screen reader announced) is chosen.
        const game = this.matches()[this.active()];
        if (this.open() && game) {
          event.preventDefault();
          this.choose(game);
        }
        break;
      }
      case 'Escape':
        this.open.set(false);
        this.active.set(-1);
        break;
    }
  }

  protected choose(game: Suggestion): void {
    this.query.set(game.name);
    this.open.set(false);
    this.selected.emit(game);
  }
}
