import { MonthPoint } from '../data/contract';
import {
  Plot,
  bandCenter,
  columnPath,
  describe as describeChart,
  linePaths,
  linearScale,
  nearestIndex,
  niceCeil,
  percentDomain,
  percentTicks,
  toPoints,
  yearTicks,
} from './chart-geometry';

const month = (m: string, positive: number, negative: number, partial = false): MonthPoint => ({
  month: m,
  positive,
  negative,
  partial,
});
const plot: Plot = { left: 0, width: 100, top: 0, height: 100 };

describe('chart geometry', () => {
  it('computes the percentage, and null for a month without reviews', () => {
    const points = toPoints([month('2019-03', 90, 10), month('2019-04', 0, 0)]);

    expect(points.map((p) => p.percent)).toEqual([90, null]);
  });

  it('breaks the line at a month without reviews instead of dropping to 0%', () => {
    const points = toPoints([
      month('2019-01', 9, 1),
      month('2019-02', 8, 2),
      month('2019-03', 0, 0),
      month('2019-04', 7, 3),
    ]);
    const y = linearScale([0, 100], [100, 0]);

    const { solid } = linePaths(points, (i) => i * 10, y);

    expect(solid).toEqual(['M0,10 L10,20', 'M30,30']);
  });

  it('draws the partial month only as a separate dashed link', () => {
    const points = toPoints([month('2026-11', 9, 1), month('2026-12', 1, 1, true)]);

    const { solid, partial } = linePaths(points, (i) => i * 10, linearScale([0, 100], [100, 0]));

    expect(solid).toEqual(['M0,10']);
    expect(partial).toBe('M0,10 L10,50');
  });

  it('has no partial link when the month before it has no reviews', () => {
    const points = toPoints([month('2026-11', 0, 0), month('2026-12', 1, 1, true)]);

    expect(linePaths(points, (i) => i, linearScale([0, 100], [100, 0])).partial).toBeNull();
  });

  it('starts the percent axis at the tens below the lowest month and ends at 100', () => {
    expect(percentDomain(toPoints([month('a', 93, 7), month('b', 81, 19)]))).toEqual([70, 100]);
    expect(percentDomain(toPoints([month('a', 1, 99)]))).toEqual([0, 100]);
    expect(percentDomain([])).toEqual([0, 100]);
  });

  it('uses clean tick steps', () => {
    expect(percentTicks([70, 100])).toEqual([70, 75, 80, 85, 90, 95, 100]);
    expect(percentTicks([0, 100])).toEqual([0, 20, 40, 60, 80, 100]);
  });

  it('rounds the volume axis up to 1, 2 or 5 × 10^k', () => {
    expect([niceCeil(4726), niceCeil(1300), niceCeil(20000), niceCeil(0)]).toEqual([
      5000, 2000, 20000, 1,
    ]);
  });

  it('maps a pointer position to the nearest month and clamps it', () => {
    expect(nearestIndex(55, 10, plot)).toBe(5);
    expect(nearestIndex(-20, 10, plot)).toBe(0);
    expect(nearestIndex(500, 10, plot)).toBe(9);
    expect(bandCenter(0, 10, plot)).toBe(5);
  });

  it('ignores the partial month when choosing the percent axis', () => {
    expect(percentDomain(toPoints([month('a', 95, 5), month('b', 0, 1, true)]))).toEqual([90, 100]);
  });

  it('labels fewer years when the plot is narrow, so labels never overlap', () => {
    const points = toPoints(
      Array.from({ length: 120 }, (_, i) =>
        month(`${2016 + Math.floor(i / 12)}-${String((i % 12) + 1).padStart(2, '0')}`, 1, 0),
      ),
    );

    expect(yearTicks(points, 10).map((t) => t.label)).toHaveLength(10);
    expect(yearTicks(points, 1.8).map((t) => t.label)).toEqual([
      '2016',
      '2018',
      '2020',
      '2022',
      '2024',
    ]);
  });

  it('labels each January with its year', () => {
    const points = toPoints([
      month('2019-11', 1, 0),
      month('2019-12', 1, 0),
      month('2020-01', 1, 0),
    ]);

    expect(yearTicks(points)).toEqual([{ index: 2, label: '2020' }]);
  });

  it('rounds the top of wide columns and keeps narrow ones square', () => {
    expect(columnPath(10, 10, 20, 100)).toContain('Q');
    expect(columnPath(10, 4, 20, 100)).not.toContain('Q');
    expect(columnPath(10, 10, 100, 100)).toBe('');
  });

  it('describes the chart for screen readers, ignoring the partial month', () => {
    const points = toPoints([
      month('2019-03', 90, 10),
      month('2019-04', 80, 20),
      month('2019-05', 1, 9, true),
    ]);

    expect(describeChart(points)).toBe(
      'Positive reviews per month from Mar 2019 to May 2019. Highest 90% in Mar 2019, lowest 80% in Apr 2019, latest complete month Apr 2019 at 80%.',
    );
  });
});
