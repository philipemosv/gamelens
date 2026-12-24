import { Component, inject, signal } from '@angular/core';
import { Router } from '@angular/router';

import { GameIndexEntry } from '../data/contract';
import { GameDataService } from '../data/game-data.service';
import { GameSearch, Suggestion } from '../search/game-search';

@Component({
  selector: 'app-search-page',
  imports: [GameSearch],
  template: `
    <section class="hero">
      <h1>What do players think?</h1>
      <p>
        Search any Steam game to see what players talk about in its positive and negative reviews.
      </p>
      @if (games(); as list) {
        <app-game-search [games]="list" (selected)="open($event)" />
      } @else if (error()) {
        <p class="error" role="alert">{{ error() }}</p>
      } @else {
        <p class="loading" aria-live="polite">Loading games…</p>
      }
    </section>
  `,
  styles: `
    .hero {
      max-width: 640px;
      margin: 12vh auto 0;
      text-align: center;
    }
    h1 {
      font-size: clamp(2rem, 5vw, 3rem);
      margin-bottom: 12px;
    }
    p {
      color: var(--text-muted);
      margin: 0 0 32px;
      font-size: 1.0625rem;
    }
    app-game-search {
      display: block;
      text-align: left;
    }
    .error {
      color: var(--text);
    }
  `,
})
export class SearchPage {
  private readonly router = inject(Router);
  protected readonly games = signal<readonly GameIndexEntry[] | null>(null);
  protected readonly error = signal<string | null>(null);

  constructor() {
    inject(GameDataService)
      .getIndex()
      .then((index) => this.games.set(index.games))
      .catch(() => this.error.set('The game list could not be loaded. Please reload the page.'));
  }

  /** The name travels in the navigation state: a game without a report has no file to read it from. */
  protected open(game: Suggestion): void {
    void this.router.navigate(['/games', game.appId], { state: { name: game.name } });
  }
}
