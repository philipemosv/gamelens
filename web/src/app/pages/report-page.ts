import { Component, DestroyRef, inject, input, signal } from '@angular/core';
import { toObservable, takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Title } from '@angular/platform-browser';
import { Router, RouterLink } from '@angular/router';

import { Report } from '../data/contract';
import { thumbnailUrl } from '../data/catalog';
import {
  ACTIVE_STATES,
  AnalysisReply,
  AnalysisStatus,
  GameDataService,
} from '../data/game-data.service';
import { ThemeColumns } from '../report/theme-columns';
import { TrendChart } from '../report/trend-chart';
import { formatDate, formatInteger, formatPercent } from '../shared/format';

/** A report older than this can be updated on request (the API refuses to redo a younger one). */
export const FRESH_DAYS = 30;

/** Polling of the status file: every 5 s, every 15 s after 2 minutes, never after 30 minutes. */
export const POLL = { fastMs: 5_000, slowMs: 15_000, slowAfterMs: 120_000, stopAfterMs: 1_800_000 };

/** Same as Requests:StaleAfter on the server (10 hours). */
export const STALE_AFTER_MS = 10 * 3_600_000;

/** While the database resumes the API answers "starting": retried for at most this long. */
export const STARTING_GIVE_UP_MS = 60_000;

type Progress = 'queued' | 'collecting' | 'analyzing' | 'starting';

type State =
  | { readonly kind: 'loading' }
  | { readonly kind: 'ready'; readonly report: Report; readonly stale: boolean }
  | { readonly kind: 'missing' }
  | { readonly kind: 'progress'; readonly step: Progress; readonly slow: boolean }
  | { readonly kind: 'failed' }
  | { readonly kind: 'refused'; readonly message: string }
  | { readonly kind: 'not-found' }
  | { readonly kind: 'error'; readonly message: string };

export const STEPS: readonly { readonly id: Progress; readonly label: string }[] = [
  { id: 'queued', label: 'Waiting in line' },
  { id: 'collecting', label: 'Reading Steam reviews' },
  { id: 'analyzing', label: 'Finding themes with AI' },
];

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
          <p>This is not a Steam app id. <a routerLink="/">Search for a game</a>.</p>
        </section>
      }
      @case ('missing') {
        <section class="status">
          <img
            class="capsule"
            [src]="thumbnail()"
            alt=""
            width="231"
            height="87"
            (error)="hide($event)"
          />
          <h1>{{ name() }}</h1>
          <p>No report yet. An analysis reads its Steam reviews and takes a few minutes.</p>
          <button type="button" class="primary" (click)="request()">Analyze this game</button>
        </section>
      }
      @case ('progress') {
        <section class="status" aria-live="polite">
          <img
            class="capsule"
            [src]="thumbnail()"
            alt=""
            width="231"
            height="87"
            (error)="hide($event)"
          />
          <h1>{{ name() }}</h1>
          @if (step() === 'starting') {
            <p>Starting up… this takes a few seconds.</p>
          } @else {
            <p>Analysis in progress. This page updates by itself.</p>
            <ol class="steps">
              @for (s of steps; track s.id; let i = $index) {
                <li
                  [class.done]="i < stepIndex()"
                  [class.current]="i === stepIndex()"
                  [attr.aria-current]="i === stepIndex() ? 'step' : null"
                >
                  {{ s.label }}
                </li>
              }
            </ol>
            @if (slow()) {
              <p class="hint">
                Still running. You can leave and come back later: the report will be here.
              </p>
            }
          }
        </section>
      }
      @case ('failed') {
        <section class="status" role="alert">
          <h1>{{ name() }}</h1>
          <p>The last analysis could not be completed.</p>
          <button type="button" class="primary" (click)="request()">Try again</button>
        </section>
      }
      @case ('refused') {
        <section class="status" role="alert">
          <h1>{{ name() }}</h1>
          <p>{{ refusal() }} <a routerLink="/">Back to search</a>.</p>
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
            @if (stale()) {
              <p class="meta">
                This report is more than {{ freshDays }} days old.
                <button type="button" class="link" (click)="request()">Update it</button>
              </p>
            }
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
    .capsule {
      display: block;
      margin: 0 auto 16px;
      width: 231px;
      height: 87px;
      border-radius: 8px;
      background: var(--grid);
    }
    .primary {
      margin-top: 8px;
      padding: 12px 22px;
      font: inherit;
      font-weight: 600;
      color: #fff;
      background: var(--accent);
      border: 0;
      border-radius: var(--radius);
      cursor: pointer;
    }
    .link {
      padding: 0;
      font: inherit;
      color: var(--accent);
      background: none;
      border: 0;
      text-decoration: underline;
      cursor: pointer;
    }
    .steps {
      display: inline-flex;
      flex-direction: column;
      gap: 6px;
      margin: 8px auto 0;
      padding: 0;
      list-style: none;
      text-align: left;
    }
    .steps li::before {
      content: '○';
      display: inline-block;
      width: 1.5em;
    }
    .steps li.done::before {
      content: '✓';
    }
    .steps li.current {
      color: var(--text);
      font-weight: 600;
    }
    .steps li.current::before {
      content: '●';
      color: var(--accent);
    }
    .hint {
      margin-top: 16px;
      font-size: 0.9375rem;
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
  /** From the search (navigation state): a game without a report has no file to read its name from. */
  protected readonly name = signal('');
  protected readonly steps = STEPS;
  protected readonly freshDays = FRESH_DAYS;
  private requestId = 0;
  private timer: ReturnType<typeof setTimeout> | undefined;
  private id = 0;

  protected report = () => {
    const s = this.state();
    return s.kind === 'ready' ? s.report : null;
  };
  protected stale = () => {
    const s = this.state();
    return s.kind === 'ready' && s.stale;
  };
  protected step = () => {
    const s = this.state();
    return s.kind === 'progress' ? s.step : null;
  };
  protected stepIndex = () => STEPS.findIndex((s) => s.id === this.step());
  protected slow = () => {
    const s = this.state();
    return s.kind === 'progress' && s.slow;
  };
  protected refusal = () => {
    const s = this.state();
    return s.kind === 'refused' ? s.message : '';
  };
  protected errorMessage = () => {
    const s = this.state();
    return s.kind === 'error' ? s.message : '';
  };
  protected thumbnail = () => thumbnailUrl(this.id);
  protected pct = formatPercent;
  protected int = formatInteger;
  protected date = formatDate;

  constructor() {
    const navigation = inject(Router).currentNavigation()?.extras.state?.['name'];
    const fromHistory =
      typeof history === 'undefined'
        ? undefined
        : (history.state as Record<string, unknown> | null)?.['name'];
    const name = navigation ?? fromHistory;
    if (typeof name === 'string' && name.length <= 100) this.name.set(name);

    inject(DestroyRef).onDestroy(() => this.stopTimer());
    toObservable(this.appId)
      .pipe(takeUntilDestroyed())
      .subscribe((appId) => void this.load(appId));
  }

  protected hide(event: Event): void {
    (event.target as HTMLImageElement).style.visibility = 'hidden';
  }

  private async load(rawAppId: string): Promise<void> {
    // Navigating quickly between games: only the latest request may update the page.
    const run = this.begin();
    this.state.set({ kind: 'loading' });
    this.title.setTitle('GameLens');

    if (!/^\d{1,10}$/.test(rawAppId) || Number(rawAppId) < 1 || Number(rawAppId) > 2_147_483_647) {
      this.state.set({ kind: 'not-found' });
      this.title.setTitle('Not found · GameLens');
      return;
    }
    this.id = Number(rawAppId);
    if (this.name() === '') this.name.set(`Steam app ${this.id}`);

    try {
      const report = await this.data.findReport(this.id);
      if (!run()) return;
      if (report) {
        this.show(report);
        return;
      }
      const status = await this.data.getStatus(this.id);
      if (!run()) return;
      this.title.setTitle(`${this.name()} · GameLens`);
      if (status && isAbandoned(status)) {
        this.state.set({ kind: 'failed' });
      } else if (status && (ACTIVE_STATES.has(status.state) || status.state === 'ready')) {
        this.poll(
          run,
          Date.now(),
          status.state === 'ready' ? 'analyzing' : (status.state as Progress),
        );
      } else {
        this.state.set({ kind: status?.state === 'failed' ? 'failed' : 'missing' });
      }
    } catch {
      if (run())
        this.state.set({
          kind: 'error',
          message: 'The report could not be loaded. Please try again later.',
        });
    }
  }

  /** "Analyze this game", "Try again", "Update it": an explicit click, never on page load (bots and link previews would spend the daily limit). */
  protected async request(startedAt = Date.now()): Promise<void> {
    const run = this.begin();
    this.state.set({ kind: 'progress', step: 'starting', slow: false });
    const reply = await this.data.requestAnalysis(this.id);
    if (!run()) return;
    this.handle(reply, run, startedAt);
  }

  private handle(reply: AnalysisReply, run: () => boolean, startedAt: number): void {
    switch (reply.state) {
      case 'ready':
        void this.load(String(this.id));
        return;
      case 'queued':
      case 'collecting':
      case 'analyzing':
        this.poll(run, Date.now(), reply.state);
        return;
      case 'starting':
        if (Date.now() - startedAt < STARTING_GIVE_UP_MS) {
          this.timer = setTimeout(
            () => void this.request(startedAt),
            (reply.retryAfterSeconds ?? 5) * 1000,
          );
          return;
        }
        this.refuse('It is taking longer than usual to start. Please try again in a minute.');
        return;
      case 'daily-limit':
        this.refuse(
          `Today's limit of new analyses is reached. It resets at midnight UTC${inHours(reply)}.`,
        );
        return;
      case 'monthly-limit':
        this.refuse("This month's limit of new analyses is reached. It resets on the 1st (UTC).");
        return;
      case 'busy':
        this.refuse('Many requests right now. Please try again in a few seconds.');
        return;
      case 'failed':
        this.state.set({ kind: 'failed' });
        return;
      case 'unknown-game':
        this.refuse('Steam does not list this app as a game.');
        return;
      default:
        this.refuse('The analysis could not be started. Please try again later.');
    }
  }

  private poll(run: () => boolean, since: number, step: Progress, missingReports = 0): void {
    const elapsed = Date.now() - since;
    this.state.set({ kind: 'progress', step, slow: elapsed >= POLL.slowAfterMs });
    if (elapsed >= POLL.stopAfterMs) return;
    const delay = elapsed >= POLL.slowAfterMs ? POLL.slowMs : POLL.fastMs;
    this.timer = setTimeout(async () => {
      try {
        const status = await this.data.getStatus(this.id);
        if (!run()) return;
        if (status?.state === 'ready') {
          const report = await this.data.findReport(this.id);
          if (!run()) return;
          // A 404 may stay cached at the edge for a few seconds after the report appears.
          if (report) this.show(report);
          else if (missingReports < 6) this.poll(run, since, 'analyzing', missingReports + 1);
          else
            this.state.set({
              kind: 'error',
              message: 'The report is ready but could not be loaded. Please reload the page.',
            });
          return;
        }
        if (status?.state === 'failed' || (status && isAbandoned(status))) {
          this.state.set({ kind: 'failed' });
          return;
        }
        this.poll(
          run,
          since,
          status && ACTIVE_STATES.has(status.state) ? (status.state as Progress) : step,
          missingReports,
        );
      } catch {
        if (run()) this.poll(run, since, step, missingReports);
      }
    }, delay);
  }

  private show(report: Report): void {
    this.stopTimer();
    this.name.set(report.name);
    this.title.setTitle(`${report.name} · GameLens`);
    const ageDays = (Date.now() - Date.parse(report.asOf)) / 86_400_000;
    this.state.set({ kind: 'ready', report, stale: ageDays > FRESH_DAYS });
  }

  private refuse(message: string): void {
    this.state.set({ kind: 'refused', message });
  }

  /** Starts a new run: stops the previous one's timer, and returns "is this run still current?". */
  private begin(): () => boolean {
    this.stopTimer();
    const id = ++this.requestId;
    return () => id === this.requestId;
  }

  private stopTimer(): void {
    clearTimeout(this.timer);
    this.timer = undefined;
  }
}

/**
 * An "in progress" status not updated for longer than the server's stale limit: its job was lost
 * (the server expires it on the next request), so the page offers "Try again" instead of
 * waiting forever.
 */
export function isAbandoned(status: AnalysisStatus, now = Date.now()): boolean {
  const updated = Date.parse(status.updatedAt);
  return (
    ACTIVE_STATES.has(status.state) && !Number.isNaN(updated) && now - updated > STALE_AFTER_MS
  );
}

function inHours(reply: AnalysisReply): string {
  const s = reply.retryAfterSeconds;
  if (s === null) return '';
  const hours = Math.ceil(s / 3600);
  return ` (in about ${hours} ${hours === 1 ? 'hour' : 'hours'})`;
}
