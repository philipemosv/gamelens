import { MonthPoint } from '../data/contract';
import { formatMonth, formatPercent } from '../shared/format';

// Pure functions behind the trend chart: no DOM, no Angular, fully unit-tested.

export interface ChartPoint {
  readonly month: string;
  readonly total: number;
  readonly positive: number;
  /** Null for a month without reviews: the line breaks instead of plotting 0%. */
  readonly percent: number | null;
  readonly partial: boolean;
}

export interface Plot {
  readonly left: number;
  readonly width: number;
  readonly top: number;
  readonly height: number;
}

export type Scale = (value: number) => number;

export function toPoints(monthly: readonly MonthPoint[]): ChartPoint[] {
  return monthly.map((m) => {
    const total = m.positive + m.negative;
    return {
      month: m.month,
      total,
      positive: m.positive,
      percent: total === 0 ? null : (100 * m.positive) / total,
      partial: m.partial,
    };
  });
}

/** Center of month i's band. */
export function bandCenter(i: number, count: number, plot: Plot): number {
  return plot.left + ((i + 0.5) * plot.width) / count;
}

export function bandWidth(count: number, plot: Plot): number {
  return count === 0 ? 0 : plot.width / count;
}

/** Month index under a horizontal pixel position, clamped to the data. */
export function nearestIndex(x: number, count: number, plot: Plot): number {
  if (count === 0) return -1;
  return Math.min(count - 1, Math.max(0, Math.floor(((x - plot.left) / plot.width) * count)));
}

export function linearScale(
  [d0, d1]: readonly [number, number],
  [r0, r1]: readonly [number, number],
): Scale {
  return (v) => (d1 === d0 ? r0 : r0 + ((v - d0) / (d1 - d0)) * (r1 - r0));
}

/**
 * The percent axis always runs from 0 to 100 (D-046): the area under the line encodes the share,
 * and an area must start at zero. Zooming in made small dips look like collapses.
 */
export const PERCENT_DOMAIN: readonly [number, number] = [0, 100];

export const PERCENT_TICKS: readonly number[] = [0, 25, 50, 75, 100];

/** Smallest 1, 2 or 5 × 10^k that is at least n: a clean top for the volume axis. */
export function niceCeil(n: number): number {
  if (n <= 0) return 1;
  const magnitude = 10 ** Math.floor(Math.log10(n));
  return [1, 2, 5, 10].map((f) => f * magnitude).find((v) => v >= n)!;
}

export interface LinePaths {
  /** One path per run of consecutive months with reviews. */
  readonly solid: string[];
  /** Dashed link from the last complete month to the partial month, if both have data. */
  readonly partial: string | null;
}

export function linePaths(
  points: readonly ChartPoint[],
  x: (i: number) => number,
  y: Scale,
): LinePaths {
  const solid: string[] = [];
  let run: string[] = [];
  const flush = () => {
    if (run.length > 0) solid.push(run.join(' '));
    run = [];
  };

  points.forEach((p, i) => {
    if (p.percent === null || p.partial) {
      flush();
      return;
    }
    run.push(`${run.length === 0 ? 'M' : 'L'}${round(x(i))},${round(y(p.percent))}`);
  });
  flush();

  const last = points.length - 1;
  const previous = points[last - 1];
  const partial =
    last >= 1 && points[last].partial && points[last].percent !== null && previous?.percent != null
      ? `M${round(x(last - 1))},${round(y(previous.percent))} L${round(x(last))},${round(y(points[last].percent!))}`
      : null;

  return { solid, partial };
}

/** One filled area per run of consecutive complete months with reviews, down to the 0% line. */
export function areaPaths(
  points: readonly ChartPoint[],
  x: (i: number) => number,
  y: Scale,
): string[] {
  const areas: string[] = [];
  let run: number[] = [];
  const flush = () => {
    if (run.length > 0) {
      const top = run.map(
        (i, k) => `${k === 0 ? 'M' : 'L'}${round(x(i))},${round(y(points[i].percent!))}`,
      );
      const base = round(y(0));
      areas.push(
        `${top.join(' ')} L${round(x(run[run.length - 1]))},${base} L${round(x(run[0]))},${base} Z`,
      );
    }
    run = [];
  };
  points.forEach((p, i) => {
    if (p.percent === null || p.partial) flush();
    else run.push(i);
  });
  flush();
  return areas;
}

/** Minimum horizontal room for one year label ("2024" at 12px plus a gap). */
export const MIN_YEAR_LABEL_SPACING = 40;

/**
 * January months labelled with the year, for the shared x axis. On narrow plots only every
 * 2nd, 5th or 10th year is labelled so labels never overlap.
 */
export function yearTicks(
  points: readonly ChartPoint[],
  pxPerMonth = Infinity,
): { index: number; label: string }[] {
  const step =
    [1, 2, 5, 10].find((years) => years * 12 * pxPerMonth >= MIN_YEAR_LABEL_SPACING) ?? 10;
  const ticks = points.flatMap((p, index) =>
    p.month.endsWith('-01') && Number(p.month.slice(0, 4)) % step === 0
      ? [{ index, label: p.month.slice(0, 4) }]
      : [],
  );
  return ticks.length > 0 || points.length === 0
    ? ticks
    : [{ index: 0, label: formatMonth(points[0].month) }];
}

/** Column path with a 4px rounded top and a square base (rounded only when wide enough). */
export function columnPath(cx: number, width: number, top: number, base: number): string {
  const h = base - top;
  if (h <= 0) return '';
  const l = round(cx - width / 2);
  const r = round(cx + width / 2);
  const radius = Math.min(4, width / 2, h);
  if (width < 8 || radius < 1) return `M${l},${round(base)} V${round(top)} H${r} V${round(base)} Z`;
  return `M${l},${round(base)} V${round(top + radius)} Q${l},${round(top)} ${round(l + radius)},${round(top)} H${round(r - radius)} Q${r},${round(top)} ${r},${round(top + radius)} V${round(base)} Z`;
}

/** Text alternative for screen readers: range, extremes and the latest complete month. */
export function describe(points: readonly ChartPoint[]): string {
  const known = points.filter((p) => p.percent !== null && !p.partial) as (ChartPoint & {
    percent: number;
  })[];
  if (known.length === 0) return 'No monthly data.';
  const best = known.reduce((a, b) => (b.percent > a.percent ? b : a));
  const worst = known.reduce((a, b) => (b.percent < a.percent ? b : a));
  const latest = known[known.length - 1];
  const pct = (p: { percent: number }) => formatPercent(round1(p.percent));
  return (
    `Positive reviews per month from ${formatMonth(points[0].month)} to ${formatMonth(points[points.length - 1].month)}. ` +
    `Highest ${pct(best)} in ${formatMonth(best.month)}, lowest ${pct(worst)} in ${formatMonth(worst.month)}, ` +
    `latest complete month ${formatMonth(latest.month)} at ${pct(latest)}.`
  );
}

export const round1 = (v: number): number => Math.round(v * 10) / 10;
const round = (v: number): number => Math.round(v * 10) / 10;
