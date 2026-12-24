import { Component, input, signal } from '@angular/core';

import { heroUrl } from '../data/catalog';

/**
 * The game's key art behind a dark band, darkened by a scrim so white text keeps AA contrast.
 * Some games have no library_hero.jpg: then abstract shapes stand in (never a broken image).
 */
@Component({
  selector: 'app-hero-art',
  template: `
    @if (appId() !== null && !failed()) {
      <img
        [src]="url()"
        alt=""
        decoding="async"
        fetchpriority="low"
        [class.loaded]="loaded()"
        (load)="loaded.set(true)"
        (error)="failed.set(true)"
      />
    } @else {
      <svg aria-hidden="true" viewBox="0 0 1920 620" preserveAspectRatio="xMidYMid slice">
        <rect width="1920" height="620" fill="#141a3a" />
        <circle cx="1380" cy="170" r="330" fill="#1d2a6b" />
        <circle cx="1420" cy="190" r="170" fill="#2447d8" fill-opacity="0.55" />
        <path d="M760 620L1090 190L1270 430L1470 120L1920 620Z" fill="#232a5a" />
        <path d="M0 620L420 300L700 500L980 330L1330 620Z" fill="#171a38" />
      </svg>
    }
    <div class="scrim" [class.even]="even()"></div>
  `,
  styles: `
    :host {
      position: absolute;
      inset: 0;
      overflow: hidden;
      background: var(--ink);
    }
    img,
    svg {
      position: absolute;
      inset: 0;
      width: 100%;
      height: 100%;
      object-fit: cover;
      object-position: center 30%;
    }
    /* Decorative: low priority (it must not delay the report), faded in once loaded. */
    img {
      filter: blur(2px) saturate(1.1);
      transform: scale(1.03);
      opacity: 0;
      transition: opacity 0.4s ease;
    }
    img.loaded {
      opacity: 1;
    }
    .scrim {
      position: absolute;
      inset: 0;
      background: linear-gradient(
        90deg,
        rgba(11, 16, 32, 0.94) 0%,
        rgba(11, 16, 32, 0.78) 55%,
        rgba(11, 16, 32, 0.6) 100%
      );
    }
    /* Behind centred content (state pages), and on narrow screens where text spans the width. */
    .scrim.even {
      background: rgba(11, 16, 32, 0.78);
    }
    @media (max-width: 820px) {
      .scrim {
        background: rgba(11, 16, 32, 0.82);
      }
    }
  `,
})
export class HeroArt {
  readonly appId = input<number | null>(null);
  /** Evenly dark instead of dark on the left, where the report title sits. */
  readonly even = input(false);

  protected readonly failed = signal(false);
  protected readonly loaded = signal(false);
  protected url = () => heroUrl(this.appId()!);
}
