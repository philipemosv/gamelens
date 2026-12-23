import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import { GameIndex, Report, parseGameIndex, parseReport } from '../data/contract';
import { GameDataService } from '../data/game-data.service';
import { ReportPage } from './report-page';

const contracts = join(process.cwd(), '..', 'contracts');
const load = (name: string): unknown => JSON.parse(readFileSync(join(contracts, name), 'utf8'));
const index: GameIndex = parseGameIndex(load('games.v1.example.json'));
const partial: Report = parseReport(load('report.v1.example.json'));
const withThemes: Report = parseReport(load('report.v1.with-themes.example.json'));

async function render(appId: string, report: Report | Error = partial) {
  const fake: Partial<GameDataService> = {
    getIndex: () => Promise.resolve(index),
    getReport: () => (report instanceof Error ? Promise.reject(report) : Promise.resolve(report)),
  };
  TestBed.configureTestingModule({
    providers: [provideRouter([]), { provide: GameDataService, useValue: fake }],
  });
  const fixture = TestBed.createComponent(ReportPage);
  fixture.componentRef.setInput('appId', appId);
  await fixture.whenStable();
  await new Promise((r) => setTimeout(r));
  await fixture.whenStable();
  return fixture.nativeElement as HTMLElement;
}

describe('ReportPage', () => {
  it('shows the totals and the partial notice while themes are not analysed', async () => {
    const el = await render('814380');

    expect(el.querySelector('h1')?.textContent).toBe('Sekiro');
    expect(el.querySelector('.hero')?.textContent).toBe('85.8%');
    expect(el.querySelector('.meta')?.textContent).toContain(
      '183 English reviews since Mar 21, 2019',
    );
    expect(el.querySelector('.notice')?.textContent).toContain('Partial report.');
  });

  it('shows three complaints and three praise themes when analysed', async () => {
    const el = await render('814380', withThemes);

    expect(el.querySelector('.notice')).toBeNull();
    expect(Array.from(el.querySelectorAll('section h3')).map((h) => h.textContent)).toEqual([
      'Difficulty spikes',
      'Camera in tight spaces',
      'PC performance',
      'Combat and parrying',
      'Level design',
      'Art direction',
    ]);
    expect(el.textContent).toContain('Main topic of about 2 in 5 analysed negative reviews (42%)');
  });

  it('renders theme text as text, never as HTML', async () => {
    const hostile: Report = {
      ...withThemes,
      praise: [{ id: 'x', title: '<img src=x onerror=alert(1)>', summary: 's', share: 0.1 }],
    };

    const el = await render('814380', hostile);

    expect(el.querySelector('img')).toBeNull();
    expect(el.textContent).toContain('<img src=x onerror=alert(1)>');
  });

  it('shows "not found" for an unknown or malformed id', async () => {
    expect((await render('999'))?.textContent).toContain('Game not found');
    TestBed.resetTestingModule();
    expect((await render('abc'))?.textContent).toContain('Game not found');
  });

  it('shows an error when the report cannot be loaded', async () => {
    const el = await render('814380', new Error('network'));

    expect(el.querySelector('[role=alert]')?.textContent).toContain('could not be loaded');
  });

  it('shows only the latest game when an older request finishes last', async () => {
    let resolveSlow!: (r: Report) => void;
    const slow = new Promise<Report>((r) => (resolveSlow = r));
    const other: Report = { ...partial, appId: 1, name: 'Other' };
    const twoGames: GameIndex = {
      schemaVersion: 1,
      games: [
        ...index.games,
        { ...index.games[0], appId: 1, name: 'Other', reportPath: 'reports/1.json' },
      ],
    };
    const fake: Partial<GameDataService> = {
      getIndex: () => Promise.resolve(twoGames),
      getReport: (path: string) => (path === 'reports/1.json' ? Promise.resolve(other) : slow),
    };
    TestBed.configureTestingModule({
      providers: [provideRouter([]), { provide: GameDataService, useValue: fake }],
    });
    const fixture = TestBed.createComponent(ReportPage);

    fixture.componentRef.setInput('appId', '814380'); // slow
    await fixture.whenStable();
    fixture.componentRef.setInput('appId', '1'); // fast, the one the user wants now
    await new Promise((r) => setTimeout(r));
    resolveSlow(partial);
    await new Promise((r) => setTimeout(r));
    await fixture.whenStable();

    expect((fixture.nativeElement as HTMLElement).querySelector('h1')?.textContent).toBe('Other');
  });
});
