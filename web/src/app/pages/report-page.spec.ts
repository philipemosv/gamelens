import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import { Report, parseReport } from '../data/contract';
import { AnalysisReply, AnalysisStatus, GameDataService } from '../data/game-data.service';
import { POLL, ReportPage, isAbandoned } from './report-page';

const contracts = join(process.cwd(), '..', 'contracts');
const load = (name: string): unknown => JSON.parse(readFileSync(join(contracts, name), 'utf8'));
const partial: Report = parseReport(load('report.v1.example.json'));
const withThemes: Report = parseReport(load('report.v1.with-themes.example.json'));
const fresh = (r: Report): Report => ({ ...r, asOf: new Date().toISOString() });

interface Fake {
  findReport: (appId: number) => Promise<Report | null>;
  getStatus?: (appId: number) => Promise<AnalysisStatus | null>;
  requestAnalysis?: (appId: number) => Promise<AnalysisReply>;
  findName?: (appId: number) => Promise<string | null>;
}

const settle = async (fixture: { whenStable(): Promise<unknown> }) => {
  await fixture.whenStable();
  await new Promise((r) => setTimeout(r));
  await fixture.whenStable();
};

async function render(appId: string, fake: Fake) {
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      {
        provide: GameDataService,
        useValue: {
          getStatus: () => Promise.resolve(null),
          findName: () => Promise.resolve(null),
          ...fake,
        } satisfies Partial<GameDataService>,
      },
    ],
  });
  const fixture = TestBed.createComponent(ReportPage);
  fixture.componentRef.setInput('appId', appId);
  await settle(fixture);
  return fixture;
}

const el = (fixture: { nativeElement: unknown }) => fixture.nativeElement as HTMLElement;

describe('ReportPage', () => {
  afterEach(() => vi.useRealTimers());

  it('shows the totals and the partial notice while themes are not analysed', async () => {
    const page = el(await render('814380', { findReport: () => Promise.resolve(fresh(partial)) }));

    expect(page.querySelector('h1')?.textContent).toBe('Sekiro');
    expect(page.querySelector('.figure .big')?.textContent).toBe('85.8%');
    expect(Array.from(page.querySelectorAll('dd')).map((d) => d.textContent)).toEqual([
      '183',
      'Mar 21, 2019',
      expect.any(String),
    ]);
    expect(page.querySelector('.notice')?.textContent).toContain('Partial report.');
    expect(page.textContent).not.toContain('Update it');
  });

  it('shows three themes of negative and of positive reviews when analysed', async () => {
    const page = el(
      await render('814380', { findReport: () => Promise.resolve(fresh(withThemes)) }),
    );

    expect(page.querySelector('.notice')).toBeNull();
    expect(
      Array.from(page.querySelectorAll('app-theme-columns h2')).map((h) => h.textContent?.trim()),
    ).toEqual(['In negative reviews', 'In positive reviews']);
    expect(Array.from(page.querySelectorAll('section h3')).map((h) => h.textContent)).toEqual([
      'Difficulty spikes',
      'Camera in tight spaces',
      'PC performance',
      'Combat and parrying',
      'Level design',
      'Art direction',
    ]);
    expect(page.textContent).toContain('Main topic of about 2 in 5 negative reviews (42%)');
  });

  it('renders theme text as text, never as HTML', async () => {
    const hostile: Report = {
      ...fresh(withThemes),
      praise: [{ id: 'x', title: '<img src=x onerror=alert(1)>', summary: 's', share: 0.1 }],
    };

    const page = el(await render('814380', { findReport: () => Promise.resolve(hostile) }));

    expect(page.querySelector('app-theme-columns img')).toBeNull();
    expect(page.textContent).toContain('<img src=x onerror=alert(1)>');
  });

  it('offers to update a report older than 30 days', async () => {
    const page = el(await render('814380', { findReport: () => Promise.resolve(partial) }));

    expect(page.querySelector('.stale')?.textContent).toContain('older than 30 days');
  });

  it('shows "not found" for a malformed id', async () => {
    const page = el(
      await render('abc', { findReport: () => Promise.reject(new Error('not called')) }),
    );

    expect(page.textContent).toContain('Game not found');
  });

  it('shows an error when the report cannot be loaded', async () => {
    const page = el(
      await render('814380', { findReport: () => Promise.reject(new Error('network')) }),
    );

    expect(page.querySelector('h2')?.textContent).toBe('The report could not be loaded');
    expect(page.querySelector('[role=alert]')?.textContent).toContain('Check your connection');
  });

  it('tries a failed load again by reloading, never by starting an analysis', async () => {
    let calls = 0;
    const requestAnalysis = vi.fn();
    const fixture = await render('814380', {
      findReport: () =>
        ++calls === 1 ? Promise.reject(new Error('network')) : Promise.resolve(fresh(partial)),
      requestAnalysis,
    });

    el(fixture).querySelector<HTMLButtonElement>('button')!.click();
    await settle(fixture);

    expect(requestAnalysis).not.toHaveBeenCalled();
    expect(el(fixture).querySelector('h1')?.textContent).toBe('Sekiro');
  });

  it('ignores a name lookup that finishes after the visitor moved to another game', async () => {
    let resolveName!: (n: string) => void;
    const fixture = await render('504230', {
      findReport: (id) =>
        Promise.resolve(id === 1 ? { ...fresh(partial), appId: 1, name: 'Other' } : null),
      findName: () => new Promise((r) => (resolveName = r)),
    });

    fixture.componentRef.setInput('appId', '1');
    await settle(fixture);
    resolveName('Celeste');
    await settle(fixture);

    expect(el(fixture).querySelector('h1')?.textContent).toBe('Other');
  });

  it('offers an analysis for a game without a report, and never starts one by itself', async () => {
    const requestAnalysis = vi.fn();
    const page = el(
      await render('504230', { findReport: () => Promise.resolve(null), requestAnalysis }),
    );

    expect(page.querySelector('button')?.textContent).toContain('Analyze this game');
    expect(page.querySelector('img.capsule')?.getAttribute('src')).toBe(
      '/store_item_assets/steam/apps/504230/capsule_231x87.jpg',
    );
    expect(requestAnalysis).not.toHaveBeenCalled();
  });

  it('names a game opened from a direct link from the catalog, else by its id', async () => {
    const named = el(
      await render('504230', {
        findReport: () => Promise.resolve(null),
        findName: () => Promise.resolve('Celeste'),
      }),
    );
    expect(named.querySelector('h1')?.textContent).toBe('Celeste');

    TestBed.resetTestingModule();
    const unknown = el(await render('504230', { findReport: () => Promise.resolve(null) }));
    expect(unknown.querySelector('h1')?.textContent).toBe('Steam app 504230');
  });

  it('after the click, follows the status file until the report is ready', async () => {
    let status: AnalysisStatus | null = null;
    let report: Report | null = null;
    const fixture = await render('504230', {
      findReport: () => Promise.resolve(report),
      getStatus: () => Promise.resolve(status),
      requestAnalysis: () =>
        Promise.resolve({ httpStatus: 202, state: 'queued', retryAfterSeconds: null }),
    });
    vi.useFakeTimers();

    el(fixture).querySelector<HTMLButtonElement>('button')!.click();
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    expect(el(fixture).querySelector('[aria-current=step]')?.textContent).toContain(
      'Waiting in line',
    );

    status = { state: 'analyzing', updatedAt: '' };
    await vi.advanceTimersByTimeAsync(POLL.fastMs);
    fixture.detectChanges();
    expect(el(fixture).querySelector('[aria-current=step]')?.textContent).toContain(
      'Finding themes with AI',
    );

    status = { state: 'ready', updatedAt: '' };
    report = fresh(withThemes);
    await vi.advanceTimersByTimeAsync(POLL.fastMs);
    fixture.detectChanges();
    expect(el(fixture).querySelector('h1')?.textContent).toBe('Sekiro');
  });

  it('retries while the database is starting', async () => {
    const replies: AnalysisReply[] = [
      { httpStatus: 503, state: 'starting', retryAfterSeconds: 5 },
      { httpStatus: 202, state: 'queued', retryAfterSeconds: null },
    ];
    const requestAnalysis = vi.fn(() => Promise.resolve(replies.shift()!));
    const fixture = await render('504230', {
      findReport: () => Promise.resolve(null),
      requestAnalysis,
    });
    vi.useFakeTimers();

    el(fixture).querySelector<HTMLButtonElement>('button')!.click();
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    expect(el(fixture).textContent).toContain('Starting up');

    await vi.advanceTimersByTimeAsync(5_000);
    fixture.detectChanges();
    expect(requestAnalysis).toHaveBeenCalledTimes(2);
    expect(el(fixture).querySelector('[aria-current=step]')?.textContent).toContain(
      'Waiting in line',
    );
  });

  it('explains the daily limit', async () => {
    const fixture = await render('504230', {
      findReport: () => Promise.resolve(null),
      requestAnalysis: () =>
        Promise.resolve({ httpStatus: 429, state: 'daily-limit', retryAfterSeconds: 7_000 }),
    });

    el(fixture).querySelector<HTMLButtonElement>('button')!.click();
    await settle(fixture);

    expect(el(fixture).querySelector('[role=alert]')?.textContent).toContain(
      'resets at midnight UTC (in about 2 hours)',
    );
  });

  it('resumes following an analysis already in progress', async () => {
    const page = el(
      await render('504230', {
        findReport: () => Promise.resolve(null),
        getStatus: () => Promise.resolve({ state: 'collecting', updatedAt: '' }),
      }),
    );

    expect(page.querySelector('[aria-current=step]')?.textContent).toContain(
      'Reading Steam reviews',
    );
  });

  it('treats an "in progress" status not updated for over 10 hours as abandoned', () => {
    const now = Date.parse('2026-12-23T20:00:00Z');

    expect(isAbandoned({ state: 'collecting', updatedAt: '2026-12-23T09:00:00Z' }, now)).toBe(true);
    expect(isAbandoned({ state: 'collecting', updatedAt: '2026-12-23T11:00:00Z' }, now)).toBe(
      false,
    );
    expect(isAbandoned({ state: 'failed', updatedAt: '2026-12-01T00:00:00Z' }, now)).toBe(false);
  });

  it('offers to try again when the analysis in progress was abandoned', async () => {
    const page = el(
      await render('504230', {
        findReport: () => Promise.resolve(null),
        getStatus: () => Promise.resolve({ state: 'queued', updatedAt: '2020-01-01T00:00:00Z' }),
      }),
    );

    expect(page.querySelector('button')?.textContent).toContain('Try again');
  });

  it('offers to try again after a failed analysis', async () => {
    const page = el(
      await render('504230', {
        findReport: () => Promise.resolve(null),
        getStatus: () => Promise.resolve({ state: 'failed', updatedAt: '' }),
      }),
    );

    expect(page.querySelector('button')?.textContent).toContain('Try again');
  });

  it('shows only the latest game when an older request finishes last', async () => {
    let resolveSlow!: (r: Report) => void;
    const slow = new Promise<Report>((r) => (resolveSlow = r));
    const other: Report = { ...fresh(partial), appId: 1, name: 'Other' };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        {
          provide: GameDataService,
          useValue: {
            findReport: (id: number) => (id === 1 ? Promise.resolve(other) : slow),
            findName: () => Promise.resolve(null),
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(ReportPage);

    fixture.componentRef.setInput('appId', '814380'); // slow
    await fixture.whenStable();
    fixture.componentRef.setInput('appId', '1'); // fast, the one the user wants now
    await new Promise((r) => setTimeout(r));
    resolveSlow(fresh(partial));
    await new Promise((r) => setTimeout(r));
    await fixture.whenStable();

    expect(el(fixture).querySelector('h1')?.textContent).toBe('Other');
  });
});
