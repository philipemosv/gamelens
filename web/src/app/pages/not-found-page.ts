import { Component } from '@angular/core';
import { RouterLink } from '@angular/router';

import { Icon } from '../shared/icon';
import { StateCard } from '../shared/state-card';

@Component({
  selector: 'app-not-found-page',
  imports: [RouterLink, Icon, StateCard],
  template: `
    <app-state-card>
      <span class="tile"><app-icon name="search" [size]="28" /></span>
      <h1>Page not found</h1>
      <p>That game or page doesn't exist.</p>
      <a routerLink="/" class="button secondary">Search for a game</a>
    </app-state-card>
  `,
  styles: `
    .tile {
      align-self: center;
      display: flex;
      align-items: center;
      justify-content: center;
      width: 56px;
      height: 56px;
      border-radius: 16px;
      background: var(--accent-soft);
      color: var(--accent);
    }
    h1 {
      font-size: 2.25rem;
    }
    p {
      margin: 0;
      color: var(--text-muted);
    }
    .button {
      align-self: center;
    }
  `,
})
export class NotFoundPage {}
