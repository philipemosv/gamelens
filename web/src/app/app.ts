import { Component, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, NavigationEnd, Router, RouterLink, RouterOutlet } from '@angular/router';
import { filter, map } from 'rxjs';

import { Icon } from './shared/icon';

/**
 * Shell: the header floats over each page's dark top band (every page starts with one), and the
 * footer follows the page: dark on the home page, light elsewhere.
 */
@Component({
  selector: 'app-root',
  imports: [RouterOutlet, RouterLink, Icon],
  host: { '[class.dark]': 'dark() !== false' },
  template: `
    <header class="top wrap">
      <a routerLink="/" class="brand">
        <app-icon name="logo" [size]="26" [weight]="2.4" />
        GameLens
      </a>
      @if (dark() === false) {
        <a routerLink="/" class="search-link">Search games</a>
      }
    </header>
    <main>
      <router-outlet />
    </main>
    <footer class="foot">
      Public Steam data. Not affiliated with Valve. No accounts, cookies or tracking.
    </footer>
  `,
  styles: `
    :host {
      position: relative;
      display: flex;
      flex-direction: column;
      min-height: 100vh;
    }
    :host(.dark) {
      background: var(--ink);
    }
    .top {
      position: absolute;
      top: 0;
      left: 0;
      right: 0;
      z-index: 2;
      display: flex;
      align-items: center;
      justify-content: space-between;
      padding-top: 16px;
    }
    .brand {
      display: flex;
      align-items: center;
      gap: 10px;
      min-height: 44px;
      color: var(--on-dark);
      text-decoration: none;
      font: 700 1.25rem var(--font-heading);
    }
    .brand app-icon {
      color: var(--positive-on-dark);
    }
    .search-link {
      display: flex;
      align-items: center;
      min-height: 44px;
      padding: 0 16px;
      border: 1px solid rgba(255, 255, 255, 0.35);
      border-radius: 10px;
      color: var(--on-dark);
      text-decoration: none;
      font-size: 0.875rem;
      font-weight: 500;
    }
    .search-link:hover {
      background: rgba(255, 255, 255, 0.08);
      color: var(--on-dark);
    }
    .top a:focus-visible {
      outline-color: var(--positive-on-dark);
    }
    main {
      flex: 1;
      display: flex;
      flex-direction: column;
    }
    .foot {
      padding: 24px 16px;
      text-align: center;
      color: var(--text-muted);
      font-size: 0.8125rem;
      border-top: 1px solid var(--line);
    }
    :host(.dark) .foot {
      position: relative;
      color: var(--on-dark-muted);
      border-top-color: rgba(142, 168, 255, 0.25);
    }
  `,
})
export class App {
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

  /**
   * From the deepest active route's data ({ dark: true }). Null until the first navigation ends
   * (the page chunk may still be loading): styled dark, since every page starts with a dark band,
   * and without the "Search games" link, which would flash on the home page.
   */
  protected readonly dark = toSignal(
    this.router.events.pipe(
      filter((e) => e instanceof NavigationEnd),
      map(() => {
        let r = this.route.snapshot;
        while (r.firstChild) r = r.firstChild;
        return r.data['dark'] === true;
      }),
    ),
    { initialValue: null },
  );
}
