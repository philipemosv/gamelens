import { Component, DestroyRef, computed, inject, input, output, signal } from '@angular/core';

import { CatalogGame, matchesQuery, rank, shardKey, thumbnailUrl } from '../data/catalog';
import { GameIndexEntry } from '../data/contract';
import { GameDataService } from '../data/game-data.service';
import { formatInteger } from '../shared/format';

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
  template: `
    <div class="combo">
      <label for="game-search" class="visually-hidden">Game name</label>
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
              <img
                class="thumb"
                [src]="thumbnail(game.appId)"
                alt=""
                width="92"
                height="35"
                loading="lazy"
                decoding="async"
                (error)="hideThumbnail($event)"
              />
              <span class="name">{{ game.name }}</span>
              <span class="count">{{ reviews(game) }}</span>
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
    input {
      width: 100%;
      padding: 16px 20px;
      font: inherit;
      font-size: 1.125rem;
      color: var(--text);
      background: var(--surface);
      border: 1px solid var(--line);
      border-radius: var(--radius);
      box-shadow: 0 1px 2px rgb(17 24 39 / 0.04);
    }
    input:focus {
      outline: none;
      border-color: var(--accent);
      box-shadow: 0 0 0 3px var(--accent-soft);
    }
    ul {
      position: absolute;
      z-index: 10;
      top: calc(100% + 6px);
      left: 0;
      right: 0;
      margin: 0;
      padding: 6px;
      list-style: none;
      background: var(--surface);
      border: 1px solid var(--line);
      border-radius: var(--radius);
      box-shadow: 0 8px 24px rgb(17 24 39 / 0.08);
    }
    li {
      display: flex;
      align-items: center;
      gap: 12px;
      padding: 8px 10px;
      border-radius: 8px;
      cursor: pointer;
    }
    .thumb {
      flex: none;
      width: 92px;
      height: 35px;
      border-radius: 4px;
      object-fit: cover;
      /* Placeholder while loading, and where Steam has no capsule. */
      background: var(--grid);
    }
    li.active {
      background: var(--accent-soft);
    }
    .name {
      flex: 1;
      min-width: 0;
      font-weight: 500;
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
    }
    .count {
      flex: none;
      color: var(--text-muted);
      font-size: 0.9375rem;
      font-variant-numeric: tabular-nums;
    }
    .empty {
      color: var(--text-muted);
      cursor: default;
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

  /** Keeps the grey placeholder box where Steam has no capsule. */
  protected hideThumbnail(event: Event): void {
    (event.target as HTMLImageElement).style.visibility = 'hidden';
  }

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
