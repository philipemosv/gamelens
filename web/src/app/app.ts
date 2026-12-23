import { Component } from '@angular/core';
import { RouterLink, RouterOutlet } from '@angular/router';

@Component({
  selector: 'app-root',
  imports: [RouterOutlet, RouterLink],
  template: `
    <header class="top">
      <a routerLink="/" class="brand">GameLens</a>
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
      display: flex;
      flex-direction: column;
      min-height: 100vh;
    }
    .top {
      padding: 20px 24px;
    }
    .brand {
      font-family: var(--font-heading);
      font-weight: 700;
      font-size: 1.125rem;
      color: var(--text);
      text-decoration: none;
    }
    main {
      flex: 1;
      width: 100%;
      max-width: 960px;
      margin: 0 auto;
      padding: 0 24px 48px;
    }
    .foot {
      padding: 24px;
      text-align: center;
      color: var(--text-muted);
      font-size: 0.875rem;
      border-top: 1px solid var(--line);
    }
  `,
})
export class App {}
