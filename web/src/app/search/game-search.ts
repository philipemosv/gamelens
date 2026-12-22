import { Component, computed, input, output, signal } from '@angular/core';

import { GameIndexEntry } from '../data/contract';
import { formatInteger } from '../shared/format';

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
 * ARIA combobox: a text field plus a listbox of suggestions. Filtering is client-side because
 * the whole index is a few hundred bytes; at catalog scale it would query a search endpoint.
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
              <span class="name">{{ game.name }}</span>
              <span class="count">{{ reviews(game) }} reviews</span>
            </li>
          } @empty {
            <li class="empty" role="option" aria-disabled="true">
              No game matches "{{ query() }}"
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
      justify-content: space-between;
      gap: 16px;
      padding: 10px 14px;
      border-radius: 8px;
      cursor: pointer;
    }
    li.active {
      background: var(--accent-soft);
    }
    .name {
      font-weight: 500;
    }
    .count {
      color: var(--text-muted);
      font-variant-numeric: tabular-nums;
    }
    .empty {
      color: var(--text-muted);
      cursor: default;
    }
  `,
})
export class GameSearch {
  readonly games = input.required<readonly GameIndexEntry[]>();
  readonly selected = output<GameIndexEntry>();

  protected readonly query = signal('');
  protected readonly open = signal(false);
  protected readonly active = signal(-1);
  protected readonly matches = computed(() => filterGames(this.games(), this.query()));

  protected readonly status = computed(() => {
    const count = this.matches().length;
    return count === 0
      ? 'No game matches.'
      : `${count} ${count === 1 ? 'game' : 'games'} available.`;
  });

  protected reviews = (game: GameIndexEntry) => formatInteger(game.totalReviews);

  protected onInput(event: Event): void {
    this.query.set((event.target as HTMLInputElement).value);
    this.open.set(true);
    this.active.set(this.matches().length > 0 ? 0 : -1);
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

  protected choose(game: GameIndexEntry): void {
    this.query.set(game.name);
    this.open.set(false);
    this.selected.emit(game);
  }
}
