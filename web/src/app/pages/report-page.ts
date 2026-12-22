import { Component, inject, input, signal } from '@angular/core';
import { toObservable, takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';

import { Report } from '../data/contract';
import { GameDataService } from '../data/game-data.service';
import { ThemeColumns } from '../report/theme-columns';
import { TrendChart } from '../report/trend-chart';
import { formatDate, formatInteger, formatPercent } from '../shared/format';

type State =
  | { readonly kind: 'loading' }
  | { readonly kind: 'ready'; readonly report: Report }
  | { readonly kind: 'not-found' }
  | { readonly kind: 'error'; readonly message: string };

@Component({
  selector: 'app-report-page',
  imports: [RouterLink, ThemeColumns, TrendChart],
  template: `
    @switch (state().kind) {
      @case ('loading') {
        <p class="status" aria-live="polite">Loading report…</p>
      }
      @case ('not-found') {
        <section class="status">
          <h1>Game not found</h1>
          <p>
            We don't have a report for this game. <a routerLink="/">Search for another game</a>.
          </p>
        </section>
      }
      @case ('error') {
        <section class="status" role="alert">
          <h1>Report unavailable</h1>
          <p>{{ errorMessage() }} <a routerLink="/">Back to search</a>.</p>
        </section>
      }
      @case ('ready') {
        @if (report(); as r) {
          <header class="summary">
            <h1>{{ r.name }}</h1>
            <p class="figure">
              <span class="hero">{{ pct(r.totals.positivePercent) }}</span> positive
            </p>
            <p class="meta">
              {{ int(r.totals.reviews) }} English reviews since {{ date(r.reviewsSince) }}
              @if (r.reviewsSince < r.releaseDate) {
                (including early access; released {{ date(r.releaseDate) }})
              }
              · data as of {{ date(r.asOf) }}
            </p>
          </header>

          <app-theme-columns [report]="r" />

          <section class="trend" aria-labelledby="trend-title">
            <h2 id="trend-title">Positive reviews over time</h2>
            <app-trend-chart [monthly]="r.monthly" [asOf]="r.asOf" />
          </section>
        }
      }
    }
  `,
  styles: `
    .status {
      margin-top: 12vh;
      text-align: center;
      color: var(--text-muted);
    }
    .status h1 {
      color: var(--text);
      margin-bottom: 8px;
    }
    .summary {
      margin: 24px 0 28px;
    }
    h1 {
      font-size: clamp(2rem, 5vw, 2.75rem);
    }
    .figure {
      margin: 12px 0 4px;
      font-size: 1.125rem;
      color: var(--text-muted);
    }
    .hero {
      font-size: 3rem;
      font-weight: 600;
      color: var(--text);
      letter-spacing: -0.02em;
    }
    .meta {
      margin: 0;
      color: var(--text-muted);
    }
    .trend {
      margin-top: 32px;
      padding: 20px;
      background: var(--surface);
      border: 1px solid var(--line);
      border-radius: var(--radius);
    }
    .trend h2 {
      font-size: 1.25rem;
      margin-bottom: 16px;
    }
  `,
})
export class ReportPage {
  /** Route parameter, bound by withComponentInputBinding. */
  readonly appId = input.required<string>();

  private readonly data = inject(GameDataService);
  private readonly title = inject(Title);
  protected readonly state = signal<State>({ kind: 'loading' });
  private requestId = 0;

  protected report = () => {
    const s = this.state();
    return s.kind === 'ready' ? s.report : null;
  };
  protected errorMessage = () => {
    const s = this.state();
    return s.kind === 'error' ? s.message : '';
  };
  protected pct = formatPercent;
  protected int = formatInteger;
  protected date = formatDate;

  constructor() {
    toObservable(this.appId)
      .pipe(takeUntilDestroyed())
      .subscribe((appId) => void this.load(appId));
  }

  private async load(rawAppId: string): Promise<void> {
    // Navigating quickly between games: only the latest request may update the page.
    const id = ++this.requestId;
    const isCurrent = () => id === this.requestId;
    this.state.set({ kind: 'loading' });
    this.title.setTitle('GameLens');

    if (!/^\d{1,10}$/.test(rawAppId)) {
      this.state.set({ kind: 'not-found' });
      this.title.setTitle('Not found · GameLens');
      return;
    }

    try {
      const index = await this.data.getIndex();
      const entry = index.games.find((g) => g.appId === Number(rawAppId));
      if (!entry) {
        if (isCurrent()) {
          this.state.set({ kind: 'not-found' });
          this.title.setTitle('Not found · GameLens');
        }
        return;
      }
      const report = await this.data.getReport(entry.reportPath);
      if (!isCurrent()) return;
      this.title.setTitle(`${report.name} · GameLens`);
      this.state.set({ kind: 'ready', report });
    } catch {
      if (isCurrent())
        this.state.set({
          kind: 'error',
          message: 'The report could not be loaded. Please try again later.',
        });
    }
  }
}
