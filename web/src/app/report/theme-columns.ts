import { Component, input } from '@angular/core';

import { Report, Theme } from '../data/contract';
import { formatDate, formatInteger, formatShare } from '../shared/format';
import { Icon } from '../shared/icon';

/**
 * The three main topics of negative and of positive reviews. Named by the review's verdict, not
 * "Complaints" and "Praise": a review that recommends the game can be mostly a warning ("best
 * game ever, most toxic community"), and the theme says what it is about (D-045). Theme text
 * comes from an LLM: rendered with interpolation only, never innerHTML.
 *
 * Positive on the left, negative on the right (owner's choice). Cards share grid rows across the
 * two columns (subgrid), so the n-th card of each column has the same height.
 *
 * Each bar is the share within its own column's reviews, so bars of the two columns are not
 * comparable in number of players (most reviews are usually positive).
 */
@Component({
  selector: 'app-theme-columns',
  imports: [Icon],
  template: `
    @if (report().analysis === null) {
      <p class="notice" role="note">
        <app-icon name="info" [size]="20" />
        <span
          ><strong>Partial report.</strong> The topics of the reviews have not been analysed yet.
          The totals and the chart are complete up to {{ date(report().asOf) }}.</span
        >
      </p>
    }
    <div class="columns">
      @for (column of columns(); track column.id) {
        <section [attr.aria-labelledby]="column.id" [class]="column.polarity">
          <div class="head">
            <h2 [id]="column.id">
              <app-icon [name]="column.icon" [size]="22" />
              {{ column.title }}
            </h2>
            <p class="lead">{{ column.lead }}</p>
          </div>
          @if (column.themes.length > 0) {
            <ol>
              @for (theme of column.themes.slice(0, 3); track theme.id) {
                <li>
                  <article>
                    <div class="title-row">
                      <h3>{{ theme.title }}</h3>
                      <span class="big" aria-hidden="true">{{ percent(theme) }}%</span>
                    </div>
                    <p class="summary">{{ theme.summary }}</p>
                    <div class="meter" aria-hidden="true">
                      <div [style.width.%]="percent(theme)"></div>
                    </div>
                    <p class="share">{{ share(theme, column.polarity) }}</p>
                  </article>
                </li>
              }
            </ol>
          } @else {
            <p class="pending">Not analysed yet.</p>
          }
        </section>
      }
    </div>
    @if (report().analysis; as a) {
      <p class="source">
        Themes from {{ int(a.reviewsAnalyzed) }} analysed reviews written between
        {{ date(a.from) }} and {{ date(a.to) }}. Shares are estimates: an AI model labelled a random
        sample of these reviews, so each carries a few points of margin.
      </p>
    }
  `,
  styles: `
    :host {
      display: flex;
      flex-direction: column;
      gap: 16px;
    }
    .notice {
      display: flex;
      gap: 10px;
      align-items: flex-start;
      margin: 0;
      padding: 14px 16px;
      color: var(--text);
      background: var(--accent-soft);
      border: 1px solid var(--accent-line);
      border-radius: var(--radius);
    }
    .notice app-icon {
      color: var(--accent);
    }
    /* Rows: header, then up to three cards. Each section and its list span them through subgrid. */
    .columns {
      display: grid;
      grid-template-columns: repeat(2, minmax(0, 1fr));
      grid-template-rows: auto repeat(3, auto);
      column-gap: 24px;
      row-gap: 12px;
    }
    section {
      display: grid;
      grid-row: span 4;
      grid-template-rows: subgrid;
      /* Inherited from .columns when subgrid works; keeps cards apart in browsers without it. */
      row-gap: 12px;
      min-width: 0;
      --tone: var(--accent);
      --tone-soft: var(--accent-soft);
    }
    section.negative {
      --tone: var(--negative);
      --tone-soft: var(--negative-soft);
    }
    .head {
      border-top: 4px solid var(--tone);
      padding-top: 14px;
    }
    h2 {
      display: flex;
      align-items: center;
      gap: 10px;
      font-size: 1.5rem;
    }
    h2 app-icon {
      color: var(--tone);
    }
    .lead {
      margin: 6px 0 0;
      font-size: 0.875rem;
      color: var(--text-muted);
    }
    ol {
      margin: 0;
      padding: 0;
      list-style: none;
      display: grid;
      grid-row: span 3;
      grid-template-rows: subgrid;
      row-gap: 12px;
    }
    li {
      display: flex;
    }
    article {
      flex: 1;
      display: flex;
      flex-direction: column;
      gap: 10px;
      padding: 20px;
      background: var(--surface);
      border: 1px solid var(--line);
      border-radius: var(--radius-card);
      overflow-wrap: anywhere;
    }
    .title-row {
      display: flex;
      gap: 16px;
      align-items: flex-start;
      justify-content: space-between;
    }
    h3 {
      min-width: 0;
      font-size: 1.1875rem;
      line-height: 1.3;
    }
    .big {
      flex: none;
      font: 700 2rem/1 var(--font-heading);
      color: var(--tone);
    }
    p {
      margin: 0;
      color: var(--text-muted);
    }
    .summary {
      flex: 1;
      font-size: 0.9375rem;
      line-height: 1.55;
    }
    .meter {
      height: 8px;
      margin-top: 4px;
      border-radius: 4px;
      background: var(--tone-soft);
      overflow: hidden;
    }
    .meter div {
      height: 100%;
      border-radius: 4px;
      background: var(--tone);
    }
    .share {
      font-size: 0.8125rem;
    }
    .source {
      font-size: 0.8125rem;
      line-height: 1.5;
    }
    @media (max-width: 820px) {
      .columns {
        grid-template-columns: minmax(0, 1fr);
        grid-template-rows: none;
        row-gap: 32px;
      }
      section,
      ol {
        grid-row: auto;
        grid-template-rows: none;
        row-gap: 12px;
      }
    }
  `,
})
export class ThemeColumns {
  readonly report = input.required<Report>();

  protected columns = () =>
    [
      {
        id: 'positive-title',
        title: 'In positive reviews',
        lead: 'What players talk about most when they recommend the game.',
        polarity: 'positive',
        icon: 'thumb-up',
        themes: this.report().praise,
      },
      {
        id: 'negative-title',
        title: 'In negative reviews',
        lead: "What players talk about most when they don't recommend the game.",
        polarity: 'negative',
        icon: 'thumb-down',
        themes: this.report().complaints,
      },
    ] as const;

  protected percent = (theme: Theme) => Math.round(theme.share * 100);
  protected share = (theme: Theme, polarity: string) => formatShare(theme.share, polarity);
  protected date = formatDate;
  protected int = formatInteger;
}
