import { readFileSync, readdirSync } from 'node:fs';
import { join } from 'node:path';

import { ContractError, parseGameIndex, parseReport } from './contract';

// The same example files the C# golden tests use (contracts/ at the repo root), plus every file
// actually published to public/data. If C# and TypeScript disagree on the contract, this fails.
const repoRoot = join(process.cwd(), '..');
const readJson = (...parts: string[]): unknown => JSON.parse(readFileSync(join(...parts), 'utf8'));

describe('contract v1', () => {
  it('parses the partial report example', () => {
    const report = parseReport(readJson(repoRoot, 'contracts', 'report.v1.example.json'));

    expect(report.name).toBe('Sekiro');
    expect(report.analysis).toBeNull();
    expect(report.monthly.map((m) => m.partial)).toEqual([false, false, false, true]);
    expect(report.totals.positivePercent).toBe(85.8);
  });

  it('parses the example with themes', () => {
    const report = parseReport(
      readJson(repoRoot, 'contracts', 'report.v1.with-themes.example.json'),
    );

    expect(report.analysis?.reviewsAnalyzed).toBe(120);
    expect(report.complaints.map((t) => t.id)).toEqual([
      'difficulty-spikes',
      'camera',
      'pc-performance',
    ]);
    expect(report.praise[0].share).toBe(0.58);
  });

  it('parses the index example', () => {
    const index = parseGameIndex(readJson(repoRoot, 'contracts', 'games.v1.example.json'));

    expect(index.games[0]).toEqual({
      appId: 814380,
      name: 'Sekiro',
      totalReviews: 183,
      positivePercent: 85.8,
      reportPath: 'reports/814380.json',
    });
  });

  it('parses every published file and every report the index points to', () => {
    const dataRoot = join(process.cwd(), 'public', 'data');
    const index = parseGameIndex(readJson(dataRoot, 'games.json'));

    expect(index.games.length).toBeGreaterThan(0);
    for (const game of index.games) {
      const report = parseReport(readJson(dataRoot, game.reportPath));
      expect(report.appId).toBe(game.appId);
      expect(report.totals.reviews).toBe(game.totalReviews);
    }
    expect(readdirSync(join(dataRoot, 'reports')).length).toBe(index.games.length);
  });

  it('rejects an unknown schema version with a clear message', () => {
    const report = {
      ...(readJson(repoRoot, 'contracts', 'report.v1.example.json') as object),
      schemaVersion: 2,
    };

    expect(() => parseReport(report)).toThrow(/unsupported schemaVersion 2/);
  });

  it('rejects a wrong shape instead of rendering garbage', () => {
    const report = readJson(repoRoot, 'contracts', 'report.v1.example.json') as Record<
      string,
      unknown
    >;

    expect(() => parseReport({ ...report, totals: { reviews: '183' } })).toThrow(ContractError);
    expect(() =>
      parseReport({ ...report, monthly: [{ month: '2019-13', positive: 1, negative: 0 }] }),
    ).toThrow(/2019-04/);
  });

  it('rejects a theme share outside 0..1', () => {
    const report = readJson(repoRoot, 'contracts', 'report.v1.with-themes.example.json') as Record<
      string,
      unknown
    >;
    const praise = [{ id: 'x', title: 'X', summary: 'Y', share: 58 }];

    expect(() => parseReport({ ...report, praise })).toThrow(/between 0 and 1/);
  });

  it('rejects report paths that leave the data root', () => {
    const index = {
      schemaVersion: 1,
      games: [
        { appId: 1, name: 'X', totalReviews: 0, positivePercent: 0, reportPath: '../secrets.json' },
      ],
    };

    expect(() => parseGameIndex(index)).toThrow(/relative/);
  });
});
