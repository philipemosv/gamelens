import { Component, input } from '@angular/core';

import { HeroArt } from './hero-art';

/**
 * Layout of every page that is not a report: a dark band (the game's art when known) and a white
 * card overlapping it. The card's content is projected.
 */
@Component({
  selector: 'app-state-card',
  imports: [HeroArt],
  template: `
    <div class="band"><app-hero-art [appId]="appId()" [even]="true" /></div>
    <div class="card-wrap">
      <div class="card">
        <ng-content />
      </div>
    </div>
  `,
  styles: `
    :host {
      display: block;
      flex: 1;
      background: var(--page);
    }
    .band {
      position: relative;
      height: 240px;
    }
    .card-wrap {
      position: relative;
      max-width: 560px;
      margin: -100px auto 48px;
      padding: 0 16px 48px;
    }
    .card {
      display: flex;
      flex-direction: column;
      gap: 18px;
      padding: 28px 24px;
      text-align: center;
      background: var(--surface);
      border: 1px solid var(--line);
      border-radius: 24px;
      box-shadow: var(--shadow-card);
    }
  `,
})
export class StateCard {
  readonly appId = input<number | null>(null);
}
