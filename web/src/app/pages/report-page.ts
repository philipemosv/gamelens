import { Component, DestroyRef, inject, input, signal } from '@angular/core';
import { toObservable, takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Title } from '@angular/platform-browser';
import { NgTemplateOutlet } from '@angular/common';
import { Router, RouterLink } from '@angular/router';

import { thumbnailUrl } from '../data/catalog';
import { Report } from '../data/contract';
import {
  ACTIVE_STATES,
  AnalysisReply,
  AnalysisStatus,
  GameDataService,
} from '../data/game-data.service';
import { ThemeColumns } from '../report/theme-columns';
import { TrendChart } from '../report/trend-chart';
import { formatDate, formatInteger, formatPercent } from '../shared/format';
import { HeroArt } from '../shared/hero-art';
import { Icon, IconName } from '../shared/icon';
import { StateCard } from '../shared/state-card';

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
  | { readonly kind: 'refused'; readonly refusal: Refusal };

export const STEPS: readonly { readonly id: Progress; readonly label: string }[] = [
  { id: 'queued', label: 'Waiting in line' },
  { id: 'collecting', label: 'Reading Steam reviews' },
  { id: 'analyzing', label: 'Finding themes with AI' },
];

/** What a refusal screen shows; the action is "Try again" or a way back to the search. */
interface Refusal {
  readonly title: string;
  readonly message: string;
  readonly icon: IconName;
  readonly tone: 'warning' | 'info' | 'negative';
  readonly action: 'retry' | 'reload' | 'search';
}

const REFUSALS = {
  notFound: {
    title: 'Game not found',
    message: 'This is not a Steam app id.',
    icon: 'search',
    tone: 'info',
    action: 'search',
  },
  unknownGame: {
    title: 'Game not found',
    message: 'This game is not in the Steam catalog.',
    icon: 'search',
    tone: 'info',
    action: 'search',
  },
  failed: {
    title: 'The analysis failed',
    message: 'Something went wrong while analyzing this game.',
    icon: 'alert',
    tone: 'negative',
    action: 'retry',
  },
  loadFailed: {
    title: 'The report could not be loaded',
    message: 'Check your connection, then try again.',
    icon: 'alert',
    tone: 'negative',
    action: 'reload',
  },
  slowStart: {
    title: 'Taking longer than usual',
    message: 'The analysis is taking longer than usual to start. Please try again in a minute.',
    icon: 'clock',
    tone: 'info',
    action: 'retry',
  },
  monthlyLimit: {
    title: 'Monthly limit reached',
    message: 'No more analyses can start this month. Existing reports are still available.',
    icon: 'clock',
    tone: 'warning',
    action: 'search',
  },
  busy: {
    title: 'Many requests right now',
    message: 'Wait a moment, then try again.',
    icon: 'busy',
    tone: 'info',
    action: 'retry',
  },
  notStarted: {
    title: 'The analysis could not start',
    message: 'Please try again later.',
    icon: 'alert',
    tone: 'negative',
    action: 'retry',
  },
} as const satisfies Record<string, Refusal>;

function dailyLimit(reply: AnalysisReply): Refusal {
  return {
    title: 'Daily limit reached',
    message: `No more analyses can start today. The limit resets at midnight UTC${inHours(reply)}.`,
    icon: 'clock',
    tone: 'warning',
    action: 'search',
  };
}

@Component({
  selector: 'app-report-page',
  imports: [NgTemplateOutlet, RouterLink, ThemeColumns, TrendChart, Icon, HeroArt, StateCard],
  template: `
    @switch (state().kind) {
      @case ('loading') {
        <app-state-card [appId]="artId()">
          <p class="lead" aria-live="polite">Loading report…</p>
        </app-state-card>
      }
      @case ('missing') {
        <app-state-card [appId]="id">
          <ng-container *ngTemplateOutlet="game" />
          <p class="lead">
            No report yet. An analysis reads its Steam reviews and takes a few minutes.
          </p>
          <button type="button" class="button" (click)="request()">Analyze this game</button>
        </app-state-card>
      }
      @case ('progress') {
        <app-state-card [appId]="id">
          <ng-container *ngTemplateOutlet="game" />
          <div aria-live="polite" class="progress">
            @if (step() === 'starting') {
              <h2>Starting up…</h2>
              <p class="lead">This takes a few seconds.</p>
            } @else {
              <ol class="steps">
                @for (s of steps; track s.id; let i = $index) {
                  <li
                    [class.done]="i < stepIndex()"
                    [class.current]="i === stepIndex()"
                    [attr.aria-current]="i === stepIndex() ? 'step' : null"
                  >
                    <span class="dot" aria-hidden="true">
                      @if (i < stepIndex()) {
                        <app-icon name="check" [size]="16" [weight]="2.6" />
                      } @else {
                        {{ i + 1 }}
                      }
                    </span>
                    <span class="label">{{ s.label }}</span>
                    <span class="when">{{
                      i < stepIndex() ? 'Done' : i === stepIndex() ? 'In progress' : 'Next'
                    }}</span>
                  </li>
                }
              </ol>
              <p class="lead small">This page updates by itself.</p>
              @if (slow()) {
                <p class="hint">Still running. You can leave and come back later.</p>
              }
            }
          </div>
        </app-state-card>
      }
      @case ('refused') {
        @if (refusal(); as r) {
          <app-state-card [appId]="artId()">
            @if (id) {
              <ng-container *ngTemplateOutlet="game" />
            }
            <span class="tile" [class]="r.tone"><app-icon [name]="r.icon" [size]="28" /></span>
            <div class="refusal" role="alert">
              @if (id) {
                <h2>{{ r.title }}</h2>
              } @else {
                <h1>{{ r.title }}</h1>
              }
              <p class="lead">{{ r.message }}</p>
            </div>
            @switch (r.action) {
              @case ('retry') {
                <button type="button" class="button" (click)="request()">Try again</button>
              }
              @case ('reload') {
                <button type="button" class="button" (click)="reload()">Try again</button>
              }
              @default {
                <a routerLink="/" class="button secondary">Search another game</a>
              }
            }
          </app-state-card>
        }
      }
      @case ('ready') {
        @if (report(); as r) {
          <header class="hero">
            <app-hero-art [appId]="r.appId" />
            <div class="wrap hero-grid">
              <div class="identity">
                <h1>{{ r.name }}</h1>
                <dl>
                  <div>
                    <dt>English reviews</dt>
                    <dd>{{ int(r.totals.reviews) }}</dd>
                  </div>
                  <div>
                    <dt>Since</dt>
                    <dd>{{ date(r.reviewsSince) }}</dd>
                  </div>
                  <div>
                    <dt>Data as of</dt>
                    <dd>{{ date(r.asOf) }}</dd>
                  </div>
                </dl>
                @if (r.reviewsSince < r.releaseDate) {
                  <p class="early">Includes early access; released {{ date(r.releaseDate) }}.</p>
                }
              </div>
              <div class="score">
                <p class="figure">
                  <span class="big">{{ pct(r.totals.positivePercent) }}</span>
                  <span>positive</span>
                </p>
                <div class="split" aria-hidden="true">
                  <div class="pos" [style.width.%]="r.totals.positivePercent"></div>
                  <div class="neg"></div>
                </div>
                <div class="split-legend">
                  <span class="pos"><app-icon name="thumb-up" [size]="16" />Recommended</span>
                  <span class="neg"
                    >Not recommended {{ pct(100 - r.totals.positivePercent) }}
                    <app-icon name="thumb-down" [size]="16"
                  /></span>
                </div>
              </div>
            </div>
          </header>

          <div class="wrap body">
            @if (stale()) {
              <div class="stale" role="note">
                <app-icon name="clock" [size]="22" />
                <span
                  ><strong>This report is older than {{ freshDays }} days.</strong> Its data is from
                  {{ date(r.asOf) }}.</span
                >
                <button type="button" class="button small" (click)="request()">Update it</button>
              </div>
            }
            <app-theme-columns [report]="r" />
            <section class="trend" aria-labelledby="trend-title">
              <h2 id="trend-title">Positive reviews over time</h2>
              <app-trend-chart [monthly]="r.monthly" [asOf]="r.asOf" />
            </section>
          </div>
        }
      }
    }

    <ng-template #game>
      <div class="game">
        @if (!capsuleMissing()) {
          <img
            class="capsule"
            [src]="thumbnail()"
            alt=""
            width="231"
            height="87"
            (error)="capsuleMissing.set(true)"
          />
        }
        <h1>{{ displayName() }}</h1>
      </div>
    </ng-template>
  `,
  styles: `
    :host {
      flex: 1;
      display: flex;
      flex-direction: column;
      background: var(--page);
    }
    h2 {
      font-size: 1.5rem;
    }
    .lead {
      margin: 0;
      font-size: 1.0625rem;
      line-height: 1.55;
      color: var(--text-muted);
    }
    .lead.small {
      font-size: 0.9375rem;
    }
    .game {
      display: flex;
      flex-direction: column;
      align-items: center;
      gap: 14px;
    }
    .game h1 {
      font-size: 2.25rem;
      line-height: 1.15;
      overflow-wrap: anywhere;
    }
    .capsule {
      max-width: 100%;
      height: auto;
      border-radius: 8px;
      background: var(--grid);
    }
    .button {
      align-self: center;
    }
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
    .tile.warning {
      background: var(--warning-bg);
      color: var(--warning-ink);
    }
    .tile.negative {
      background: var(--negative-soft);
      color: var(--negative);
    }
    .refusal {
      display: flex;
      flex-direction: column;
      gap: 10px;
    }
    .refusal h1 {
      font-size: 1.5rem;
    }
    .progress {
      display: flex;
      flex-direction: column;
      gap: 14px;
    }
    .steps {
      display: flex;
      flex-direction: column;
      gap: 8px;
      margin: 0;
      padding: 0;
      list-style: none;
      text-align: left;
    }
    .steps li {
      display: flex;
      align-items: center;
      gap: 14px;
      min-height: 56px;
      padding: 0 12px;
      border-radius: 12px;
      color: var(--text);
    }
    .steps li.current {
      background: var(--accent-soft);
      font-weight: 600;
    }
    .dot {
      flex: none;
      display: flex;
      align-items: center;
      justify-content: center;
      width: 32px;
      height: 32px;
      border-radius: 50%;
      border: 2px solid var(--accent-line);
      color: var(--text-muted);
      font: 600 0.9375rem var(--font-body);
    }
    .done .dot {
      background: var(--accent);
      border-color: var(--accent);
      color: #fff;
    }
    .current .dot {
      border-color: var(--accent);
      color: var(--accent);
    }
    .label {
      flex: 1;
    }
    .when {
      font-size: 0.8125rem;
      font-weight: 400;
      color: var(--text-muted);
    }
    .hint {
      margin: 0;
      padding: 12px 16px;
      border-radius: 12px;
      background: var(--page);
      color: var(--text);
      font-size: 0.9375rem;
    }

    /* Report */
    .hero {
      position: relative;
      color: var(--on-dark);
      overflow: hidden;
    }
    .hero-grid {
      position: relative;
      display: grid;
      grid-template-columns: minmax(0, 1fr) minmax(0, 460px);
      gap: 40px;
      align-items: end;
      padding-top: 148px;
      padding-bottom: 40px;
    }
    .identity {
      display: flex;
      flex-direction: column;
      gap: 16px;
      min-width: 0;
    }
    .identity h1 {
      font-size: 4.5rem;
      line-height: 1.05;
      letter-spacing: -0.02em;
      overflow-wrap: anywhere;
    }
    dl {
      margin: 0;
      display: flex;
      flex-wrap: wrap;
      gap: 12px 32px;
    }
    dt {
      font-size: 0.8125rem;
      color: var(--on-dark-muted);
    }
    dd {
      margin: 2px 0 0;
      font: 700 1.375rem var(--font-heading);
    }
    .early {
      margin: 0;
      font-size: 0.875rem;
      color: var(--on-dark-muted);
    }
    .score {
      display: flex;
      flex-direction: column;
      gap: 14px;
      padding: 24px;
      background: rgba(11, 16, 32, 0.82);
      border: 1px solid rgba(255, 255, 255, 0.16);
      border-radius: 20px;
    }
    .figure {
      display: flex;
      align-items: baseline;
      gap: 12px;
      margin: 0;
      font-size: 1.125rem;
      color: var(--on-dark-muted);
    }
    .figure .big {
      font: 700 4.75rem/1 var(--font-heading);
      letter-spacing: -0.03em;
      color: var(--on-dark);
    }
    .split {
      display: flex;
      gap: 3px;
      height: 12px;
    }
    .split .pos {
      background: var(--positive-on-dark);
      border-radius: 6px 2px 2px 6px;
    }
    .split .neg {
      flex: 1;
      background: var(--negative-on-dark);
      border-radius: 2px 6px 6px 2px;
    }
    .split-legend {
      display: flex;
      justify-content: space-between;
      gap: 12px;
      font-size: 0.8125rem;
    }
    .split-legend span {
      display: flex;
      align-items: center;
      gap: 6px;
    }
    .split-legend .pos {
      color: #b8c7ff;
    }
    .split-legend .neg {
      color: #ffc28f;
    }
    .body {
      display: flex;
      flex-direction: column;
      gap: 32px;
      padding-top: 32px;
      padding-bottom: 48px;
    }
    .stale {
      display: flex;
      align-items: center;
      gap: 12px;
      padding: 12px 16px;
      background: var(--warning-bg);
      border: 1px solid var(--warning-line);
      border-radius: var(--radius-card);
      color: #4a3300;
      font-size: 0.9375rem;
    }
    .stale app-icon {
      color: var(--warning-ink);
    }
    .stale span {
      flex: 1;
    }
    .button.small {
      min-height: 44px;
      padding: 0 20px;
      font-size: 0.9375rem;
    }
    .trend {
      display: flex;
      flex-direction: column;
      gap: 16px;
      padding: 24px 20px;
      background: var(--surface);
      border: 1px solid var(--line);
      border-radius: 20px;
    }
    .trend h2 {
      font-size: 1.375rem;
    }
    @media (max-width: 820px) {
      .hero-grid {
        grid-template-columns: minmax(0, 1fr);
        gap: 20px;
        padding-top: 100px;
      }
      .identity h1 {
        font-size: 2.75rem;
      }
      .figure .big {
        font-size: 3.5rem;
      }
      .stale {
        flex-wrap: wrap;
      }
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
  protected id = 0;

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
    return s.kind === 'refused' ? s.refusal : null;
  };
  protected thumbnail = () => thumbnailUrl(this.id);
  protected readonly capsuleMissing = signal(false);
  /** The game's art behind the band, once the id is known to be valid. */
  protected artId = () => (this.id > 0 ? this.id : null);
  protected displayName = () => this.name() || `Steam app ${this.id}`;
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

  protected reload(): void {
    void this.load(String(this.id));
  }

  private async load(rawAppId: string): Promise<void> {
    // Navigating quickly between games: only the latest request may update the page.
    const run = this.begin();
    this.state.set({ kind: 'loading' });
    this.title.setTitle('GameLens');

    if (!/^\d{1,10}$/.test(rawAppId) || Number(rawAppId) < 1 || Number(rawAppId) > 2_147_483_647) {
      this.id = 0;
      this.refuse(REFUSALS.notFound);
      this.title.setTitle('Not found · GameLens');
      return;
    }
    this.id = Number(rawAppId);
    this.capsuleMissing.set(false);
    try {
      const report = await this.data.findReport(this.id);
      if (!run()) return;
      if (report) {
        this.show(report);
        return;
      }
      if (this.name() === '') {
        // A direct link: the name comes from the catalog's id index (never the database).
        void this.data.findName(this.id).then((name) => {
          if (run() && name && this.name() === '') {
            this.name.set(name);
            if (this.state().kind !== 'ready') this.title.setTitle(`${name} · GameLens`);
          }
        });
      }
      const status = await this.data.getStatus(this.id);
      if (!run()) return;
      this.title.setTitle(`${this.displayName()} · GameLens`);
      if (status && isAbandoned(status)) {
        this.refuse(REFUSALS.failed);
      } else if (status && (ACTIVE_STATES.has(status.state) || status.state === 'ready')) {
        this.poll(
          run,
          Date.now(),
          status.state === 'ready' ? 'analyzing' : (status.state as Progress),
        );
      } else {
        if (status?.state === 'failed') this.refuse(REFUSALS.failed);
        else this.state.set({ kind: 'missing' });
      }
    } catch {
      if (run()) this.refuse(REFUSALS.loadFailed);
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
        this.refuse(REFUSALS.slowStart);
        return;
      case 'daily-limit':
        this.refuse(dailyLimit(reply));
        return;
      case 'monthly-limit':
        this.refuse(REFUSALS.monthlyLimit);
        return;
      case 'busy':
        this.refuse(REFUSALS.busy);
        return;
      case 'failed':
        this.refuse(REFUSALS.failed);
        return;
      case 'unknown-game':
        this.refuse(REFUSALS.unknownGame);
        return;
      default:
        this.refuse(REFUSALS.notStarted);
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
          else this.refuse(REFUSALS.loadFailed);
          return;
        }
        if (status?.state === 'failed' || (status && isAbandoned(status))) {
          this.refuse(REFUSALS.failed);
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

  private refuse(refusal: Refusal): void {
    this.state.set({ kind: 'refused', refusal });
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
