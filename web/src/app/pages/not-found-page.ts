import { Component } from '@angular/core';
import { RouterLink } from '@angular/router';

@Component({
  selector: 'app-not-found-page',
  imports: [RouterLink],
  template: `
    <section>
      <h1>Page not found</h1>
      <p>That game or page doesn't exist. <a routerLink="/">Search for a game</a>.</p>
    </section>
  `,
  styles: `
    section {
      margin-top: 12vh;
      text-align: center;
    }
    p {
      color: var(--text-muted);
    }
  `,
})
export class NotFoundPage {}
