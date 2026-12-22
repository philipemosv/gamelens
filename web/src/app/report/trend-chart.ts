import {
  Component,
  DestroyRef,
  ElementRef,
  afterNextRender,
  computed,
  inject,
  input,
  signal,
} from '@angular/core';

import { MonthPoint } from '../data/contract';
import {
  formatCompact,
  formatDate,
  formatInteger,
  formatMonth,
  formatPercent,
} from '../shared/format';
import {
  ChartPoint,
  Plot,
  bandCenter,
  bandWidth,
  columnPath,
  describe,
  linePaths,
  linearScale,
  nearestIndex,
  niceCeil,
  percentDomain,
  percentTicks,
  round1,
  toPoints,
  yearTicks,
} from './chart-geometry';

const MARGIN = { left: 44, right: 16 };
const PERCENT_HEIGHT = 220;
const VOLUME_HEIGHT = 96;
const AXIS_HEIGHT = 24;

/**
 * "% positive per month" plus a separate volume chart sharing the month axis. Two charts, not
 * one chart with two y axes: two scales on one plot invite false comparisons.
 */
@Component({
  selector: 'app-trend-chart',
  template: `
    <div
      class="chart"
      tabindex="0"
      role="group"
      [attr.aria-label]="'Monthly trend chart. Use the left and right arrow keys to read each month.'"
      [attr.aria-describedby]="descriptionId"
      (keydown)="onKeydown($event)"
      (focus)="onFocus()"
      (blur)="active.set(-1)"
      (pointerleave)="active.set(-1)"
    >
      <p [id]="descriptionId" class="visually-hidden">{{ description() }}</p>

      <svg
        [attr.width]="width()"
        [attr.height]="percentHeight"
        aria-hidden="true"
        (pointermove)="onPointer($event)"
        (pointerdown)="onPointer($event)"
      >
        @for (tick of percentTicks(); track tick) {
          <line
            class="grid"
            [attr.x1]="plot().left"
            [attr.x2]="plot().left + plot().width"
            [attr.y1]="yPercent()(tick)"
            [attr.y2]="yPercent()(tick)"
          />
          <text
            class="tick"
            [attr.x]="plot().left - 8"
            [attr.y]="yPercent()(tick)"
            text-anchor="end"
            dominant-baseline="middle"
            [textContent]="tick + '%'"
          ></text>
        }
        @for (d of lines().solid; track $index) {
          <path class="line" [attr.d]="d" />
        }
        @if (lines().partial; as d) {
          <path class="line partial" [attr.d]="d" />
        }
        @if (partialMarker(); as m) {
          <circle class="partial-dot" [attr.cx]="m.x" [attr.cy]="m.y" r="4" />
        }
        @if (endLabel(); as e) {
          <text
            class="end-label"
            [attr.x]="e.x"
            [attr.y]="e.y - 10"
            text-anchor="end"
            [textContent]="e.text"
          ></text>
        }
        @if (activePoint(); as a) {
          <line
            class="crosshair"
            [attr.x1]="a.x"
            [attr.x2]="a.x"
            [attr.y1]="plot().top"
            [attr.y2]="plot().top + plot().height"
          />
          @if (a.y !== null) {
            <circle class="active-dot" [attr.cx]="a.x" [attr.cy]="a.y" r="4" />
          }
        }
      </svg>

      <svg
        [attr.width]="width()"
        [attr.height]="volumeHeight + axisHeight"
        aria-hidden="true"
        (pointermove)="onPointer($event)"
        (pointerdown)="onPointer($event)"
      >
        <line
          class="grid"
          [attr.x1]="plot().left"
          [attr.x2]="plot().left + plot().width"
          [attr.y1]="volumeBase"
          [attr.y2]="volumeBase"
        />
        <text
          class="tick"
          [attr.x]="plot().left - 8"
          [attr.y]="volumeTop"
          text-anchor="end"
          dominant-baseline="middle"
          [textContent]="volumeMaxLabel()"
        ></text>
        <text
          class="tick"
          [attr.x]="plot().left - 8"
          [attr.y]="volumeBase"
          text-anchor="end"
          dominant-baseline="middle"
          [textContent]="'0'"
        ></text>
        @for (bar of bars(); track bar.index) {
          <path
            class="bar"
            [class.partial]="bar.partial"
            [class.active]="bar.index === active()"
            [attr.d]="bar.d"
          />
        }
        @if (activePoint(); as a) {
          <line
            class="crosshair"
            [attr.x1]="a.x"
            [attr.x2]="a.x"
            [attr.y1]="volumeTop"
            [attr.y2]="volumeBase"
          />
        }
        @for (t of years(); track t.index) {
          <text
            class="tick"
            [attr.x]="x(t.index)"
            [attr.y]="volumeBase + 16"
            text-anchor="middle"
            [textContent]="t.label"
          ></text>
        }
      </svg>

      @if (activePoint(); as a) {
        <div class="tooltip" [style.left.px]="a.tooltipLeft" aria-hidden="true">
          @if (a.point.percent === null) {
            <strong>No reviews</strong>
          } @else {
            <strong>{{ pct(a.point.percent) }} positive</strong>
          }
          <span>{{ month(a.point.month) }}{{ a.point.partial ? ' (so far)' : '' }}</span>
          <span>{{ int(a.point.total) }} reviews</span>
        </div>
      }
      <p class="visually-hidden" aria-live="polite">{{ announcement() }}</p>
    </div>

    <p class="legend">
      Top: share of positive English reviews each month. Bottom: number of reviews.
      @if (hasPartial()) {
        The last month is still in progress (data as of {{ date(asOf()) }}) and is drawn dashed.
      }
    </p>

    <details>
      <summary>Show the data as a table</summary>
      <div class="table-wrap">
        <table>
          <thead>
            <tr>
              <th scope="col">Month</th>
              <th scope="col">Reviews</th>
              <th scope="col">Positive</th>
              <th scope="col">% positive</th>
            </tr>
          </thead>
          <tbody>
            @for (p of points(); track p.month) {
              <tr>
                <th scope="row">{{ month(p.month) }}{{ p.partial ? ' (so far)' : '' }}</th>
                <td>{{ int(p.total) }}</td>
                <td>{{ int(p.positive) }}</td>
                <td>{{ p.percent === null ? '—' : pct(p.percent) }}</td>
              </tr>
            }
          </tbody>
        </table>
      </div>
    </details>
  `,
  styles: `
    :host {
      display: block;
    }
    .chart {
      position: relative;
      border-radius: 8px;
    }
    svg {
      display: block;
      overflow: visible;
      touch-action: pan-y;
    }
    svg + svg {
      margin-top: 20px;
    }
    .grid {
      stroke: var(--grid);
      stroke-width: 1;
    }
    .tick {
      fill: var(--text-muted);
      font-size: 12px;
      font-variant-numeric: tabular-nums;
    }
    .line {
      fill: none;
      stroke: var(--accent);
      stroke-width: 2;
      stroke-linejoin: round;
      stroke-linecap: round;
    }
    .line.partial {
      stroke-dasharray: 4 4;
      opacity: 0.6;
    }
    .partial-dot {
      fill: var(--surface);
      stroke: var(--accent);
      stroke-width: 2;
    }
    .end-label {
      fill: var(--text);
      font-size: 12px;
      font-weight: 600;
      font-variant-numeric: tabular-nums;
    }
    .crosshair {
      stroke: var(--text-muted);
      stroke-width: 1;
    }
    .active-dot {
      fill: var(--accent);
      stroke: var(--surface);
      stroke-width: 2;
    }
    .bar {
      fill: var(--accent);
      opacity: 0.85;
    }
    .bar.partial {
      opacity: 0.35;
    }
    .bar.active {
      opacity: 1;
    }
    .tooltip {
      position: absolute;
      top: 0;
      transform: translateX(-50%);
      pointer-events: none;
      display: flex;
      flex-direction: column;
      gap: 2px;
      padding: 8px 12px;
      background: var(--surface);
      border: 1px solid var(--line);
      border-radius: 8px;
      box-shadow: 0 4px 16px rgb(17 24 39 / 0.08);
      font-size: 0.8125rem;
      color: var(--text-muted);
      white-space: nowrap;
    }
    .tooltip strong {
      color: var(--text);
      font-size: 0.9375rem;
    }
    .legend {
      color: var(--text-muted);
      font-size: 0.875rem;
      margin: 12px 0 8px;
    }
    details summary {
      cursor: pointer;
      color: var(--accent);
      font-size: 0.875rem;
    }
    .table-wrap {
      max-height: 320px;
      overflow: auto;
      margin-top: 8px;
      border: 1px solid var(--line);
      border-radius: 8px;
    }
    table {
      width: 100%;
      border-collapse: collapse;
      font-size: 0.875rem;
      font-variant-numeric: tabular-nums;
    }
    th,
    td {
      padding: 6px 12px;
      text-align: right;
      border-bottom: 1px solid var(--grid);
    }
    th[scope='row'],
    thead th:first-child {
      text-align: left;
      font-weight: 500;
    }
    thead th {
      position: sticky;
      top: 0;
      background: var(--surface);
    }
  `,
})
export class TrendChart {
  readonly monthly = input.required<readonly MonthPoint[]>();
  readonly asOf = input.required<string>();

  protected readonly percentHeight = PERCENT_HEIGHT;
  protected readonly volumeHeight = VOLUME_HEIGHT;
  protected readonly axisHeight = AXIS_HEIGHT;
  protected readonly volumeTop = 8;
  protected readonly volumeBase = VOLUME_HEIGHT;
  protected readonly descriptionId = `trend-desc-${Math.random().toString(36).slice(2, 8)}`;

  protected readonly width = signal(720);
  protected readonly active = signal(-1);

  protected readonly points = computed<ChartPoint[]>(() => toPoints(this.monthly()));
  protected readonly plot = computed<Plot>(() => ({
    left: MARGIN.left,
    width: Math.max(1, this.width() - MARGIN.left - MARGIN.right),
    top: 12,
    height: PERCENT_HEIGHT - 24,
  }));
  private readonly domain = computed(() => percentDomain(this.points()));
  protected readonly percentTicks = computed(() => percentTicks(this.domain()));
  /** Values below the domain (only possible for the partial month) sit on the bottom edge. */
  protected readonly yPercent = computed(() => {
    const [min, max] = this.domain();
    const scale = linearScale([min, max], [this.plot().top + this.plot().height, this.plot().top]);
    return (v: number) => scale(Math.min(max, Math.max(min, v)));
  });
  private readonly volumeMax = computed(() =>
    niceCeil(Math.max(0, ...this.points().map((p) => p.total))),
  );
  protected readonly volumeMaxLabel = computed(() => formatCompact(this.volumeMax()));
  protected readonly x = (i: number) => bandCenter(i, this.points().length, this.plot());
  protected readonly lines = computed(() => linePaths(this.points(), this.x, this.yPercent()));
  protected readonly years = computed(() =>
    yearTicks(this.points(), bandWidth(this.points().length, this.plot())),
  );
  protected readonly description = computed(() => describe(this.points()));
  protected readonly hasPartial = computed(() => this.points().some((p) => p.partial));

  protected readonly bars = computed(() => {
    const y = linearScale([0, this.volumeMax()], [this.volumeBase, this.volumeTop]);
    const barWidth = Math.max(1, Math.min(24, bandWidth(this.points().length, this.plot()) - 2));
    return this.points()
      .map((p, index) => ({
        index,
        partial: p.partial,
        d: columnPath(this.x(index), barWidth, y(p.total), this.volumeBase),
      }))
      .filter((bar) => bar.d !== '');
  });

  protected readonly partialMarker = computed(() => {
    const pts = this.points();
    const last = pts[pts.length - 1];
    return last?.partial && last.percent !== null
      ? { x: this.x(pts.length - 1), y: this.yPercent()(last.percent) }
      : null;
  });

  /** Direct label on the latest complete month: the one value worth printing on the chart. */
  protected readonly endLabel = computed(() => {
    const pts = this.points();
    for (let i = pts.length - 1; i >= 0; i--) {
      const p = pts[i];
      if (!p.partial && p.percent !== null)
        return {
          x: this.x(i),
          y: this.yPercent()(p.percent),
          text: formatPercent(round1(p.percent)),
        };
    }
    return null;
  });

  protected readonly activePoint = computed(() => {
    const i = this.active();
    const point = this.points()[i];
    if (!point) return null;
    const x = this.x(i);
    const half = 70;
    return {
      point,
      x,
      y: point.percent === null ? null : this.yPercent()(point.percent),
      tooltipLeft: Math.min(Math.max(x, half), this.width() - half),
    };
  });

  protected readonly announcement = computed(() => {
    const a = this.activePoint();
    if (!a) return '';
    const value = a.point.percent === null ? 'no reviews' : `${this.pct(a.point.percent)} positive`;
    return `${formatMonth(a.point.month)}${a.point.partial ? ' so far' : ''}: ${value}, ${formatInteger(a.point.total)} reviews.`;
  });

  protected readonly pct = (v: number) => formatPercent(round1(v));
  protected readonly int = formatInteger;
  protected readonly month = formatMonth;
  protected readonly date = formatDate;

  constructor() {
    const host = inject(ElementRef<HTMLElement>).nativeElement as HTMLElement;
    const destroyRef = inject(DestroyRef);
    afterNextRender(() => {
      if (typeof ResizeObserver === 'undefined') return;
      const observer = new ResizeObserver(([entry]) =>
        this.width.set(Math.round(entry.contentRect.width)),
      );
      observer.observe(host);
      destroyRef.onDestroy(() => observer.disconnect());
    });
  }

  protected onPointer(event: PointerEvent): void {
    const svg = event.currentTarget as SVGSVGElement;
    const x = event.clientX - svg.getBoundingClientRect().left;
    this.active.set(nearestIndex(x, this.points().length, this.plot()));
  }

  protected onFocus(): void {
    if (this.active() < 0) this.active.set(this.points().length - 1);
  }

  protected onKeydown(event: KeyboardEvent): void {
    const count = this.points().length;
    const moves: Record<string, number> = {
      ArrowLeft: this.active() - 1,
      ArrowRight: this.active() + 1,
      Home: 0,
      End: count - 1,
    };
    if (event.key in moves && count > 0) {
      event.preventDefault();
      this.active.set(Math.min(count - 1, Math.max(0, moves[event.key])));
    }
  }
}
