/**
 * The public data contract (schemaVersion 1), produced by GameLens.Publisher.
 *
 * TypeScript interfaces disappear at runtime, so they validate nothing. Every file the app
 * loads goes through parseReport/parseGameIndex, which check the shape for real and fail with
 * a clear message instead of rendering garbage.
 */

export const SUPPORTED_SCHEMA_VERSION = 1;

export interface GameIndex {
  readonly schemaVersion: number;
  readonly games: readonly GameIndexEntry[];
}

export interface GameIndexEntry {
  readonly appId: number;
  readonly name: string;
  readonly totalReviews: number;
  readonly positivePercent: number;
  /** Relative to the data root. */
  readonly reportPath: string;
}

export interface Report {
  readonly schemaVersion: number;
  readonly appId: number;
  readonly name: string;
  /** Data cutoff (ISO 8601). Never derived from the browser clock. */
  readonly asOf: string;
  readonly language: string;
  readonly reviewsSince: string;
  readonly releaseDate: string;
  readonly totals: ReportTotals;
  /** Null until themes are computed: the report is partial. */
  readonly analysis: ThemeAnalysis | null;
  readonly complaints: readonly Theme[];
  readonly praise: readonly Theme[];
  readonly monthly: readonly MonthPoint[];
}

export interface ReportTotals {
  readonly reviews: number;
  readonly positive: number;
  readonly negative: number;
  readonly positivePercent: number;
}

export interface ThemeAnalysis {
  readonly reviewsAnalyzed: number;
  readonly from: string;
  readonly to: string;
}

export interface Theme {
  readonly id: string;
  readonly title: string;
  readonly summary: string;
  /** 0..1, estimated from an AI-labelled random sample of the analysed reviews of this polarity (D-036). */
  readonly share: number;
}

export interface MonthPoint {
  readonly month: string;
  readonly positive: number;
  readonly negative: number;
  /** Current, still-growing month. */
  readonly partial: boolean;
}

export class ContractError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'ContractError';
  }
}

type Json = Record<string, unknown>;

export function parseGameIndex(value: unknown): GameIndex {
  const root = object(value, 'games.json');
  version(root, 'games.json');
  return {
    schemaVersion: SUPPORTED_SCHEMA_VERSION,
    games: array(root['games'], 'games.json games').map((g, i) => {
      const at = `games.json games[${i}]`;
      const entry = object(g, at);
      return {
        appId: integer(entry['appId'], `${at}.appId`),
        name: text(entry['name'], `${at}.name`),
        totalReviews: integer(entry['totalReviews'], `${at}.totalReviews`),
        positivePercent: percent(entry['positivePercent'], `${at}.positivePercent`),
        reportPath: relativePath(entry['reportPath'], `${at}.reportPath`),
      };
    }),
  };
}

export function parseReport(value: unknown): Report {
  const root = object(value, 'report');
  version(root, 'report');
  const totals = object(root['totals'], 'report.totals');
  return {
    schemaVersion: SUPPORTED_SCHEMA_VERSION,
    appId: integer(root['appId'], 'report.appId'),
    name: text(root['name'], 'report.name'),
    asOf: isoDateTime(root['asOf'], 'report.asOf'),
    language: text(root['language'], 'report.language'),
    reviewsSince: isoDate(root['reviewsSince'], 'report.reviewsSince'),
    releaseDate: isoDate(root['releaseDate'], 'report.releaseDate'),
    totals: {
      reviews: integer(totals['reviews'], 'report.totals.reviews'),
      positive: integer(totals['positive'], 'report.totals.positive'),
      negative: integer(totals['negative'], 'report.totals.negative'),
      positivePercent: percent(totals['positivePercent'], 'report.totals.positivePercent'),
    },
    analysis: root['analysis'] === null ? null : analysis(root['analysis']),
    complaints: array(root['complaints'], 'report.complaints').map((t, i) =>
      theme(t, `report.complaints[${i}]`),
    ),
    praise: array(root['praise'], 'report.praise').map((t, i) => theme(t, `report.praise[${i}]`)),
    monthly: array(root['monthly'], 'report.monthly').map((m, i) =>
      monthPoint(m, `report.monthly[${i}]`),
    ),
  };
}

function analysis(value: unknown): ThemeAnalysis {
  const a = object(value, 'report.analysis');
  return {
    reviewsAnalyzed: integer(a['reviewsAnalyzed'], 'report.analysis.reviewsAnalyzed'),
    from: isoDate(a['from'], 'report.analysis.from'),
    to: isoDate(a['to'], 'report.analysis.to'),
  };
}

function theme(value: unknown, at: string): Theme {
  const t = object(value, at);
  const share = number(t['share'], `${at}.share`);
  if (share < 0 || share > 1) {
    throw new ContractError(`${at}.share must be between 0 and 1, got ${share}.`);
  }
  return {
    id: text(t['id'], `${at}.id`),
    title: text(t['title'], `${at}.title`),
    summary: text(t['summary'], `${at}.summary`),
    share,
  };
}

function monthPoint(value: unknown, at: string): MonthPoint {
  const m = object(value, at);
  const month = text(m['month'], `${at}.month`);
  if (!/^\d{4}-(0[1-9]|1[0-2])$/.test(month)) {
    throw new ContractError(`${at}.month must look like 2019-04, got "${month}".`);
  }
  const partial = m['partial'];
  if (partial !== undefined && typeof partial !== 'boolean') {
    throw new ContractError(`${at}.partial must be a boolean when present.`);
  }
  return {
    month,
    positive: integer(m['positive'], `${at}.positive`),
    negative: integer(m['negative'], `${at}.negative`),
    partial: partial === true,
  };
}

function version(root: Json, at: string): void {
  const v = root['schemaVersion'];
  if (v !== SUPPORTED_SCHEMA_VERSION) {
    throw new ContractError(
      `${at}: unsupported schemaVersion ${String(v)} (this app reads ${SUPPORTED_SCHEMA_VERSION}).`,
    );
  }
}

function object(value: unknown, at: string): Json {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) {
    throw new ContractError(`${at} must be an object.`);
  }
  return value as Json;
}

function array(value: unknown, at: string): unknown[] {
  if (!Array.isArray(value)) {
    throw new ContractError(`${at} must be an array.`);
  }
  return value;
}

function text(value: unknown, at: string): string {
  if (typeof value !== 'string' || value.length === 0) {
    throw new ContractError(`${at} must be a non-empty string.`);
  }
  return value;
}

function number(value: unknown, at: string): number {
  if (typeof value !== 'number' || !Number.isFinite(value)) {
    throw new ContractError(`${at} must be a number.`);
  }
  return value;
}

function integer(value: unknown, at: string): number {
  const n = number(value, at);
  if (!Number.isInteger(n) || n < 0) {
    throw new ContractError(`${at} must be a non-negative integer.`);
  }
  return n;
}

function percent(value: unknown, at: string): number {
  const n = number(value, at);
  if (n < 0 || n > 100) {
    throw new ContractError(`${at} must be between 0 and 100.`);
  }
  return n;
}

function isoDate(value: unknown, at: string): string {
  const s = text(value, at);
  if (!/^\d{4}-\d{2}-\d{2}$/.test(s)) {
    throw new ContractError(`${at} must be a date like 2019-03-21.`);
  }
  return s;
}

function isoDateTime(value: unknown, at: string): string {
  const s = text(value, at);
  if (Number.isNaN(Date.parse(s))) {
    throw new ContractError(`${at} must be an ISO 8601 date-time.`);
  }
  return s;
}

function relativePath(value: unknown, at: string): string {
  const s = text(value, at);
  // Only plain relative paths under the data root: no scheme, no "..", no leading slash.
  if (!/^[a-z0-9/_.-]+\.json$/i.test(s) || s.includes('..') || s.startsWith('/')) {
    throw new ContractError(`${at} must be a relative .json path under the data root.`);
  }
  return s;
}
