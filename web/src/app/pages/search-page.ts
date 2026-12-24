import { Component, inject, signal } from '@angular/core';
import { Router } from '@angular/router';

import { GameIndexEntry } from '../data/contract';
import { GameDataService } from '../data/game-data.service';
import { GameSearch, Suggestion } from '../search/game-search';

@Component({
  selector: 'app-search-page',
  imports: [GameSearch],
  template: `
    <svg
      class="decor"
      aria-hidden="true"
      viewBox="0 0 1440 900"
      preserveAspectRatio="xMidYMid slice"
    >
      <g fill="none" stroke="#2447d8" stroke-opacity="0.35">
        <circle cx="1220" cy="140" r="120" />
        <circle cx="1220" cy="140" r="220" />
        <circle cx="1220" cy="140" r="340" />
        <circle cx="180" cy="760" r="160" />
        <circle cx="180" cy="760" r="280" />
      </g>
      <path
        d="M0 700L120 660 240 690 360 610 480 640 600 590 720 650 840 560 960 600 1080 520 1200 570 1320 480 1440 510"
        fill="none"
        stroke="#8ea8ff"
        stroke-opacity="0.25"
        stroke-width="2"
      />
    </svg>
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
    :host {
      position: relative;
      flex: 1;
      display: flex;
      flex-direction: column;
      color: var(--on-dark);
      overflow: hidden;
    }
    .decor {
      position: absolute;
      inset: 0;
      width: 100%;
      height: 100%;
    }
    .hero {
      position: relative;
      width: 100%;
      max-width: 720px;
      margin: 0 auto;
      padding: 160px 16px 48px;
      text-align: center;
    }
    h1 {
      font-size: 4rem;
      line-height: 1.08;
      letter-spacing: -0.02em;
    }
    p {
      max-width: 560px;
      margin: 20px auto 32px;
      font-size: 1.125rem;
      line-height: 1.55;
      color: var(--on-dark-muted);
    }
    app-game-search {
      display: block;
      text-align: left;
    }
    .error {
      color: var(--on-dark);
    }
    @media (max-width: 600px) {
      .hero {
        padding-top: 120px;
      }
      h1 {
        font-size: 2.5rem;
      }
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
